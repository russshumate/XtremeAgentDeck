using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>
/// Runs a program as if it were typed into a terminal, without showing one, and reads what it writes.
/// <c>claude --desktop</c> refuses to run when its output goes to a pipe, so the program gets a terminal of its own:
/// on Windows a hidden pseudo console, and elsewhere the <c>script</c> command, which gives it a pseudo terminal.
/// </summary>
public sealed partial class TerminalProcessRunner : IProcessRunner
{
    /// <summary>The exit code given back when the program is still running after the time allowed.</summary>
    public const int StillRunning = int.MinValue;

    public Task<(int ExitCode, string Output)?> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct) =>
        OperatingSystem.IsWindows() ? PseudoConsole.RunAsync(start, timeout, ct) : RunUnderScriptAsync(start, timeout, ct);

    /// <summary>
    /// The command that runs the program under <c>script</c>, or the program itself where there is no <c>script</c>
    /// (it then runs with its output in a pipe, and says why it can't when it needs a terminal).
    /// </summary>
    public static ProcessStartInfo UnderScript(ProcessStartInfo start, string? script)
    {
        if (script is null)
        {
            return start;
        }

        var wrapped = new ProcessStartInfo(script) { WorkingDirectory = start.WorkingDirectory };
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
        {
            // BSD script: script -q <file> <command> [args...]; it ends with the command's exit code.
            wrapped.ArgumentList.Add("-q");
            wrapped.ArgumentList.Add("/dev/null");
            wrapped.ArgumentList.Add(start.FileName);
            foreach (var arg in start.ArgumentList)
            {
                wrapped.ArgumentList.Add(arg);
            }
        }
        else
        {
            // util-linux script takes the command as one line for the shell, and -e hands back its exit code.
            wrapped.ArgumentList.Add("-q");
            wrapped.ArgumentList.Add("-e");
            wrapped.ArgumentList.Add("-c");
            wrapped.ArgumentList.Add(string.Join(' ', new[] { start.FileName }.Concat(start.ArgumentList).Select(ShellQuote)));
            wrapped.ArgumentList.Add("/dev/null");
        }

        return wrapped;
    }

    /// <summary>Quotes one word for a POSIX shell.</summary>
    public static string ShellQuote(string word) => "'" + word.Replace("'", "'\\''") + "'";

    /// <summary>What a program wrote to a terminal, as plain text: colours, cursor moves and titles taken out.</summary>
    public static string PlainText(string terminalOutput) =>
        TerminalCodes().Replace(terminalOutput, "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    // Control sequences (ESC [ ... final), operating system commands (ESC ] ... BEL or ESC \), and two-character escapes.
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)?|\x1B[P^_][^\x1B]*(?:\x1B\\)?|\x1B[@-Z\\-_=>78]|[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]")]
    private static partial Regex TerminalCodes();

    private static async Task<(int ExitCode, string Output)?> RunUnderScriptAsync(ProcessStartInfo original, TimeSpan timeout, CancellationToken ct)
    {
        var start = UnderScript(original, ClaudeCodeLauncher.FindOnPath("script"));
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = new StringBuilder();
            process.OutputDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
            process.ErrorDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lock (output) { return (StillRunning, PlainText(output.ToString())); }
            }

            // Give the last lines a moment to arrive; a program it started can hold the pipes open after it ends.
            await Task.Delay(200, CancellationToken.None);
            process.StandardInput.Close();
            lock (output) { return (process.ExitCode, PlainText(output.ToString())); }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A Windows pseudo console: a real console with no window, whose screen comes back through a pipe.</summary>
    [SupportedOSPlatform("windows")]
    private static class PseudoConsole
    {
        public static async Task<(int ExitCode, string Output)?> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct)
        {
            var program = start.FileName;
            var args = string.Concat(start.ArgumentList.Select(a => " " + ClaudeCodeLauncher.WindowsQuote(a))) + (start.Arguments.Length > 0 ? " " + start.Arguments : "");
            var commandLine = program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
                ? $"cmd.exe /d /s /c \"{ClaudeCodeLauncher.WindowsQuote(program)}{args}\""
                : ClaudeCodeLauncher.WindowsQuote(program) + args;

            if (!CreatePipe(out var consoleIn, out var inputWrite, IntPtr.Zero, 0))
            {
                return null;
            }

            if (!CreatePipe(out var outputRead, out var consoleOut, IntPtr.Zero, 0))
            {
                consoleIn.Dispose();
                inputWrite.Dispose();
                return null;
            }

            IntPtr console;
            try
            {
                if (CreatePseudoConsole(new Coord { X = 200, Y = 50 }, consoleIn, consoleOut, 0, out console) != 0)
                {
                    return null;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Windows before 10 (1809) has no pseudo console.
                return null;
            }
            finally
            {
                // The pseudo console holds its own copies of these ends now.
                consoleIn.Dispose();
                consoleOut.Dispose();
            }

            var screen = new StringBuilder();
            var reader = Task.Run(() =>
            {
                using var stream = new FileStream(outputRead, FileAccess.Read, 1);
                var buffer = new byte[4096];
                var decoder = Encoding.UTF8.GetDecoder();
                var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
                try
                {
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        var count = decoder.GetChars(buffer, 0, read, chars, 0);
                        lock (screen) { screen.Append(chars, 0, count); }
                    }
                }
                catch (IOException)
                {
                    // The pseudo console closed its end.
                }
            }, CancellationToken.None);

            var attributes = IntPtr.Zero;
            ProcessInformation info = default;
            try
            {
                var size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                attributes = Marshal.AllocHGlobal(size);
                if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)
                    || !UpdateProcThreadAttribute(attributes, 0, (IntPtr)ProcThreadAttributePseudoConsole, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                {
                    return null;
                }

                var startup = new StartupInfoEx { lpAttributeList = attributes };
                startup.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();

                // Without this flag the program would be handed this app's own standard handles where it has them
                // (a pipe under a test runner, for one) rather than the pseudo console's.
                startup.StartupInfo.dwFlags = StartfUseStdHandles;

                var folder = string.IsNullOrEmpty(start.WorkingDirectory) ? null : start.WorkingDirectory;
                if (!CreateProcess(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false,
                        ExtendedStartupInfoPresent | CreateUnicodeEnvironment, IntPtr.Zero, folder, ref startup, out info))
                {
                    return null;
                }

                using var process = new ProcessWaitHandle(info.hProcess);
                var exited = await WaitAsync(process, timeout, ct);
                if (!exited)
                {
                    // Still going after the time allowed: closing the console below ends it, and says so to the caller.
                    lock (screen) { return (StillRunning, PlainText(screen.ToString())); }
                }

                GetExitCodeProcess(info.hProcess, out var exitCode);

                // Closing the console flushes what is left on its screen to the pipe, and ends the reader.
                var close = Task.Run(() => ClosePseudoConsole(console), CancellationToken.None);
                console = IntPtr.Zero;
                await Task.WhenAny(Task.WhenAll(close, reader), Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None));
                lock (screen) { return ((int)exitCode, PlainText(screen.ToString())); }
            }
            finally
            {
                if (console != IntPtr.Zero)
                {
                    _ = Task.Run(() => ClosePseudoConsole(console), CancellationToken.None);
                }

                inputWrite.Dispose();
                if (info.hThread != IntPtr.Zero)
                {
                    CloseHandle(info.hThread);
                }

                if (attributes != IntPtr.Zero)
                {
                    DeleteProcThreadAttributeList(attributes);
                    Marshal.FreeHGlobal(attributes);
                }
            }
        }

        private static Task<bool> WaitAsync(WaitHandle handle, TimeSpan timeout, CancellationToken ct)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ThreadPool.RegisterWaitForSingleObject(handle, (_, timedOut) => done.TrySetResult(!timedOut), null, timeout, true);
            var cancel = ct.Register(() => done.TrySetCanceled(ct));
            return done.Task.ContinueWith(t =>
            {
                registration.Unregister(null);
                cancel.Dispose();
                return t;
            }, TaskScheduler.Default).Unwrap();
        }

        private sealed class ProcessWaitHandle : WaitHandle
        {
            public ProcessWaitHandle(IntPtr process) => SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: true);
        }

        private const int ProcThreadAttributePseudoConsole = 0x00020016;
        private const uint ExtendedStartupInfoPresent = 0x00080000;
        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const int StartfUseStdHandles = 0x00000100;

        [StructLayout(LayoutKind.Sequential)]
        private struct Coord
        {
            public short X;
            public short Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx
        {
            public StartupInfo StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle readPipe, out SafeFileHandle writePipe, IntPtr attributes, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void ClosePseudoConsole(IntPtr console);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcess(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
            bool inheritHandles, uint creationFlags, IntPtr environment, string? currentDirectory, ref StartupInfoEx startupInfo, out ProcessInformation info);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
