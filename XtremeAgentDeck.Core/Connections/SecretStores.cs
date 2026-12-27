using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace XtremeAgentDeck.Core.Connections;

/// <summary>
/// The operating system's secure store for sign-ins and tokens: Windows Credential Manager, the macOS
/// Keychain, or the Secret Service (libsecret) on Linux. Secrets live only here, on the host; never in a
/// settings file, the repository or a message to a companion.
/// </summary>
public interface ISecretStore
{
    /// <summary>True when this machine has a secure store the app can use.</summary>
    bool IsAvailable { get; }

    /// <summary>Reads a secret; null when there is none.</summary>
    ValueTask<string?> ReadAsync(string name, CancellationToken ct);

    /// <summary>Stores a secret, replacing any earlier one of the same name.</summary>
    ValueTask WriteAsync(string name, string secret, CancellationToken ct);

    /// <summary>Removes a secret. Removing one that is not there is not an error.</summary>
    ValueTask DeleteAsync(string name, CancellationToken ct);
}

/// <summary>Picks the secure store for the machine the app runs on.</summary>
public static class SecretStores
{
    /// <summary>The service name the app's secrets are filed under.</summary>
    public const string Service = "XtremeAgentDeck";

    public static ISecretStore ForThisMachine() =>
        OperatingSystem.IsWindows() ? new WindowsCredentialStore()
        : OperatingSystem.IsMacOS() ? new MacKeychainStore()
        : OperatingSystem.IsLinux() ? new SecretServiceStore()
        : new UnavailableSecretStore();
}

/// <summary>Secrets in memory only: for tests, samples and demos.</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = [];

    public bool IsAvailable => true;

    public ValueTask<string?> ReadAsync(string name, CancellationToken ct)
    {
        lock (_secrets)
        {
            return ValueTask.FromResult(_secrets.TryGetValue(name, out var s) ? s : null);
        }
    }

    public ValueTask WriteAsync(string name, string secret, CancellationToken ct)
    {
        lock (_secrets)
        {
            _secrets[name] = secret;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DeleteAsync(string name, CancellationToken ct)
    {
        lock (_secrets)
        {
            _secrets.Remove(name);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>A machine with no secure store: nothing can be connected.</summary>
public sealed class UnavailableSecretStore : ISecretStore
{
    public bool IsAvailable => false;

    public ValueTask<string?> ReadAsync(string name, CancellationToken ct) => ValueTask.FromResult<string?>(null);

    public ValueTask WriteAsync(string name, string secret, CancellationToken ct) =>
        throw new PlatformNotSupportedException("This device has no secure store for sign-ins.");

    public ValueTask DeleteAsync(string name, CancellationToken ct) => ValueTask.CompletedTask;
}

/// <summary>Windows Credential Manager: generic credentials named "XtremeAgentDeck:&lt;name&gt;", kept for this user on this machine.</summary>
public sealed class WindowsCredentialStore : ISecretStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public bool IsAvailable => OperatingSystem.IsWindows();

    public static string TargetFor(string name) => $"{SecretStores.Service}:{name}";

    public ValueTask<string?> ReadAsync(string name, CancellationToken ct)
    {
        if (!CredRead(TargetFor(name), CredTypeGeneric, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            return error == ErrorNotFound ? ValueTask.FromResult<string?>(null) : throw new Win32Exception(error);
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return ValueTask.FromResult<string?>("");
            }

            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return ValueTask.FromResult<string?>(Encoding.Unicode.GetString(bytes));
        }
        finally
        {
            CredFree(pointer);
        }
    }

    public ValueTask WriteAsync(string name, string secret, CancellationToken ct)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = TargetFor(name),
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            // Wipe the copy of the secret before giving the memory back.
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
            Array.Clear(bytes);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DeleteAsync(string name, CancellationToken ct)
    {
        if (!CredDelete(TargetFor(name), CredTypeGeneric, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
            {
                throw new Win32Exception(error);
            }
        }

        return ValueTask.CompletedTask;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll", SetLastError = false)]
    private static extern void CredFree(IntPtr buffer);
}

/// <summary>
/// The macOS Keychain, through the system's <c>security</c> tool: generic passwords for the service
/// "XtremeAgentDeck". Writes go through <c>security -i</c> on standard input, so the secret never
/// appears on a command line other processes can see.
/// </summary>
public sealed class MacKeychainStore : ISecretStore
{
    public bool IsAvailable => OperatingSystem.IsMacOS() && File.Exists("/usr/bin/security");

    public async ValueTask<string?> ReadAsync(string name, CancellationToken ct)
    {
        var result = await SecretProcess.RunAsync("/usr/bin/security",
            ["find-generic-password", "-s", SecretStores.Service, "-a", name, "-w"], input: null, ct);
        // 44: the item could not be found.
        return result.ExitCode == 0 ? result.Output.TrimEnd('\n') : null;
    }

    public async ValueTask WriteAsync(string name, string secret, CancellationToken ct)
    {
        var command = $"add-generic-password -U -s {Quote(SecretStores.Service)} -a {Quote(name)} -w {Quote(secret)}\n";
        var result = await SecretProcess.RunAsync("/usr/bin/security", ["-i"], command, ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("The Keychain did not store the token.");
        }
    }

    public async ValueTask DeleteAsync(string name, CancellationToken ct) =>
        await SecretProcess.RunAsync("/usr/bin/security",
            ["delete-generic-password", "-s", SecretStores.Service, "-a", name], input: null, ct);

    /// <summary>Quotes a word for <c>security -i</c>, which splits its input like a shell.</summary>
    public static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

/// <summary>
/// The Secret Service on Linux (GNOME Keyring, KWallet), through libsecret's <c>secret-tool</c>. The secret
/// is passed on standard input, never on the command line.
/// </summary>
public sealed class SecretServiceStore : ISecretStore
{
    public bool IsAvailable => OperatingSystem.IsLinux() && SecretProcess.FindOnPath("secret-tool") is not null;

    public async ValueTask<string?> ReadAsync(string name, CancellationToken ct)
    {
        var result = await SecretProcess.RunAsync("secret-tool",
            ["lookup", "service", SecretStores.Service, "account", name], input: null, ct);
        return result.ExitCode == 0 && result.Output.Length > 0 ? result.Output : null;
    }

    public async ValueTask WriteAsync(string name, string secret, CancellationToken ct)
    {
        var result = await SecretProcess.RunAsync("secret-tool",
            ["store", $"--label={SecretStores.Service}: {name}", "service", SecretStores.Service, "account", name], secret, ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("The Secret Service did not store the token. Is a keyring running?");
        }
    }

    public async ValueTask DeleteAsync(string name, CancellationToken ct) =>
        await SecretProcess.RunAsync("secret-tool", ["clear", "service", SecretStores.Service, "account", name], input: null, ct);
}

internal static class SecretProcess
{
    public static async Task<(int ExitCode, string Output)> RunAsync(string file, IEnumerable<string> args, string? input, CancellationToken ct)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {file}.");
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input.AsMemory(), ct);
        }

        process.StandardInput.Close();
        var output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, output);
    }

    public static string? FindOnPath(string command) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, command))
            .FirstOrDefault(File.Exists);
}
