using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Services;

/// <summary>The Companion section of the settings: the host this device is paired with, and what it calls itself.</summary>
public sealed record CompanionSettings(PairedHost? Host = null, string DeviceName = "")
{
    public const string Section = "companion";
}

/// <summary>
/// A companion's pairing with its host: pairing with an invite, connecting again on start, and forgetting the host.
/// The device's private key stays in this device's secure store.
/// </summary>
public sealed class CompanionConnection(HostRuntime runtime, ISettingsStore settings, ISecretStore secrets)
{
    private ConnectedHostLink? _link;

    /// <summary>True when this app is a companion.</summary>
    public bool IsAvailable => !runtime.IsHost;

    /// <summary>The host this device is paired with, if it is.</summary>
    public PairedHost? Host { get; private set; }

    /// <summary>What this device calls itself.</summary>
    public string DeviceName { get; private set; } = DefaultDeviceName();

    /// <summary>True when the host lets this device only look: a teammate's read-only view.</summary>
    public bool IsReadOnly => _link?.IsReadOnly ?? Host?.ReadOnly ?? false;

    /// <summary>Where the link stands.</summary>
    public LinkStatus Status => _link?.Status ?? new LinkStatus(LinkState.Offline, "Not paired with a host");

    /// <summary>Raised when the link's status changes, or the host does.</summary>
    public event EventHandler? Changed;

    /// <summary>Reads the pairing and, when there is one, connects.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        var saved = await settings.LoadAsync(CompanionSettings.Section, new CompanionSettings(), ct);
        if (saved.DeviceName.Length > 0)
        {
            DeviceName = saved.DeviceName;
        }

        if (saved.Host is { } host)
        {
            await UseAsync(host, ct);
        }
    }

    /// <summary>Uses the Hub on this machine, which needs no pairing. What this device was paired with stays saved.</summary>
    public Task UseLocalHubAsync(string infoPath) => SwitchToAsync(new LocalHubLink(infoPath));

    /// <summary>Pairs with the host in an invite link, or at an address with a typed code.</summary>
    public async Task<CommandResult> PairAsync(string inviteOrAddress, string code, string deviceName, CancellationToken ct)
    {
        var invite = PairingInvite.Parse(inviteOrAddress);
        if (invite is null)
        {
            var address = (inviteOrAddress ?? "").Trim();
            if (address.Length == 0)
            {
                return CommandResult.Failed("Paste the link from the host's screen, or type its address and code.");
            }

            if (PairingCode.Normalize(code ?? "").Length < 8)
            {
                return CommandResult.Failed("Type the eight-character code from the host's screen.");
            }

            invite = new PairingInvite([address.Contains(':') ? address : $"{address}:{RemoteSettings.DefaultPort}"], "", code!);
        }

        DeviceName = string.IsNullOrWhiteSpace(deviceName) ? DefaultDeviceName() : deviceName.Trim();
        var keys = await LoadKeysAsync(ct);
        try
        {
            var host = await CompanionPairing.PairAsync(invite, new CompanionIdentity(keys, DeviceName, Platform()), Connect, ct);
            await settings.SaveAsync(CompanionSettings.Section, new CompanionSettings(host, DeviceName), ct);
            await UseAsync(host, ct);
            return CommandResult.Ok($"Paired with {host.HostName}. Check that its screen shows key {host.Fingerprint}.");
        }
        catch (Exception e) when (e is HandshakeException or IOException or System.Net.WebSockets.WebSocketException or System.Security.Cryptography.CryptographicException)
        {
            return CommandResult.Failed(e.Message);
        }
    }

    /// <summary>Forgets the host: the board empties until the device pairs again.</summary>
    public async Task ForgetAsync(CancellationToken ct)
    {
        await settings.SaveAsync(CompanionSettings.Section, new CompanionSettings(null, DeviceName), ct);
        Host = null;
        await SwitchToAsync(null);
    }

    private async Task UseAsync(PairedHost host, CancellationToken ct)
    {
        var keys = await LoadKeysAsync(ct);
        Host = host;
        await SwitchToAsync(new RemoteHostLink(host, new CompanionIdentity(keys, DeviceName, Platform()), Connect));
    }

    private async Task SwitchToAsync(ConnectedHostLink? link)
    {
        var old = _link;
        _link = link;
        if (link is not null)
        {
            link.StatusChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        }

        runtime.Deferred?.Set(link);
        if (old is not null)
        {
            await old.DisposeAsync();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<IFrameChannel> Connect(Uri address, CancellationToken ct) => await WebSocketFrameChannel.ConnectAsync(address, ct);

    private DeviceKeys? _keys;

    private async Task<DeviceKeys> LoadKeysAsync(CancellationToken ct)
    {
        if (_keys is not null)
        {
            return _keys;
        }

        var name = AppData.SecretName("link:device-key");
        if (secrets.IsAvailable && await secrets.ReadAsync(name, ct) is { Length: > 0 } stored)
        {
            try
            {
                return _keys = DeviceKeys.Import(stored);
            }
            catch (FormatException)
            {
            }
        }

        _keys = DeviceKeys.Create();
        if (secrets.IsAvailable)
        {
            await secrets.WriteAsync(name, _keys.ExportPrivate(), ct);
        }

        return _keys;
    }

    private static string Platform() =>
        OperatingSystem.IsBrowser() ? "Browser"
        : OperatingSystem.IsAndroid() ? "Android"
        : OperatingSystem.IsIOS() ? "iOS"
        : OperatingSystem.IsWindows() ? "Windows"
        : OperatingSystem.IsMacOS() ? "macOS"
        : OperatingSystem.IsLinux() ? "Linux"
        : "Device";

    private static string DefaultDeviceName()
    {
        if (OperatingSystem.IsBrowser())
        {
            return "Browser";
        }

        try
        {
            return Environment.MachineName is { Length: > 0 } name && name != "localhost" ? name : Platform();
        }
        catch (InvalidOperationException)
        {
            return Platform();
        }
    }
}
