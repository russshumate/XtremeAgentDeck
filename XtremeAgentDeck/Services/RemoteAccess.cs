using System.Runtime.CompilerServices;
using System.Threading.Channels;
using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Services;

/// <summary>The Remote section of the settings: whether paired devices may connect to this host, and from where.</summary>
/// <param name="Enabled">True when paired devices may connect. Off until you turn it on.</param>
/// <param name="LocalNetwork">True to let devices on the local network connect; false for this computer only.</param>
/// <param name="Port">The port to listen on.</param>
public sealed record RemoteSettings(bool Enabled = false, bool LocalNetwork = false, int Port = RemoteSettings.DefaultPort)
{
    public const string Section = "remote";

    public const int DefaultPort = 47615;
}

/// <summary>What the Devices screen shows, as one value renewed on every change.</summary>
public sealed record RemoteView(
    bool IsAvailable,
    bool Enabled,
    bool LocalNetwork,
    string StatusText,
    string HostFingerprint,
    PairingView? Pairing,
    ImmutableList<DeviceRow> Devices,
    ImmutableList<ActivityRow> Activity)
{
    public bool HasActivity => !Activity.IsEmpty;

    public bool HasNoActivity => Activity.IsEmpty;

    public bool IsPairing => Pairing is not null;

    public bool IsNotPairing => Pairing is null;

    public bool HasDevices => !Devices.IsEmpty;

    public bool HasNoDevices => Devices.IsEmpty;
}

/// <summary>The pairing code on screen.</summary>
public sealed record PairingView(string Link, string Code, string Addresses, string ExpiresText);

/// <summary>One line of the audit log, as the Devices screen shows it.</summary>
public sealed partial record ActivityRow(string Time, string Line, bool Succeeded)
{
    public static ActivityRow From(AuditEntry entry) => new(entry.TimeText, entry.Line, entry.Succeeded);
}

/// <summary>A paired device in the list.</summary>
public sealed partial record DeviceRow(string Id, string Name, string Detail, string Fingerprint)
{
    public string RevokeName => $"Remove {Name}";

    public static DeviceRow From(PairedDevice device, bool isConnected) => new(
        device.Id,
        device.Name,
        string.Join("  ·  ", new[] { device.Platform, isConnected ? "Connected now" : device.LastSeenText, device.PairedText }.Where(s => s.Length > 0)),
        $"Key {device.Fingerprint}");
}

/// <summary>
/// The host's door for its companions: the server, its key, the paired devices and the pairing window. Closed until you
/// turn it on in Settings; it then listens only on this computer, or on the local network if you choose so.
/// </summary>
public sealed class RemoteAccess
{
    private readonly HostRuntime _runtime;
    private readonly ISettingsStore _settings;
    private readonly ISecretStore _secrets;
    private readonly TimeProvider _time;
    private readonly List<Channel<bool>> _watchers = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private HostServer? _server;
    private RemoteSettings _current = new();
    private string _error = "";
    private ImmutableList<ActivityRow> _activity = [];

    public RemoteAccess(HostRuntime runtime, ISettingsStore settings, ISecretStore secrets, TimeProvider time)
    {
        _runtime = runtime;
        _settings = settings;
        _secrets = secrets;
        _time = time;
    }

    /// <summary>How many lines of the audit log the Devices screen shows.</summary>
    public const int ActivityShown = 40;

    /// <summary>True on the host; a companion has no door of its own.</summary>
    public bool IsAvailable => _runtime.IsHost;

    /// <summary>The server, once started up.</summary>
    public HostServer? Server => _server;

    /// <summary>Loads the key and the paired devices, and opens the door if it was left open.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        if (!IsAvailable || _server is not null)
        {
            return;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_server is not null)
            {
                return;
            }

            await LoadMaskingAsync(ct);
            var keys = await LoadKeysAsync(ct);
            IDeviceStore store = _runtime.IsSample ? new InMemoryDeviceStore() : new JsonFileDeviceStore(AppData.PathOf("devices.json"));
            var devices = await DeviceRegistry.LoadAsync(store, _time, ct);
            var pairing = new PairingWindow(_time);
            _server = new HostServer(_runtime.Engine!, keys, devices, pairing, _runtime.IsSample ? "Demo desktop" : HostName());
            devices.Changed += (_, _) => Notify();
            pairing.Changed += (_, _) => Notify();
            _server.ConnectionsChanged += (_, _) => Notify();
            var audit = _runtime.Engine!.Audit;
            _activity = [.. (await audit.RecentAsync(ActivityShown, ct)).Select(ActivityRow.From)];
            audit.Appended += (_, entry) =>
            {
                _activity = [.. _activity.Insert(0, ActivityRow.From(entry)).Take(ActivityShown)];
                Notify();
            };
            _current = await _settings.LoadAsync(RemoteSettings.Section, new RemoteSettings(), ct);
            ApplyLocked();
        }
        finally
        {
            _gate.Release();
        }

        Notify();
    }

    /// <summary>Turns the door on or off, and chooses who may knock.</summary>
    public async Task SetAsync(bool enabled, bool localNetwork, CancellationToken ct)
    {
        await InitializeAsync(ct);
        await _gate.WaitAsync(ct);
        try
        {
            var next = _current with { Enabled = enabled, LocalNetwork = localNetwork };
            if (next == _current)
            {
                return;
            }

            if (_server!.IsListening)
            {
                await _server.StopAsync();
            }

            _current = next;
            await _settings.SaveAsync(RemoteSettings.Section, _current, ct);
            ApplyLocked();
        }
        finally
        {
            _gate.Release();
        }

        Notify();
    }

    /// <summary>Shows a new pairing code. The door opens for this computer if it was closed, so the code can be used.</summary>
    public async Task OpenPairingAsync(CancellationToken ct)
    {
        await InitializeAsync(ct);
        if (!_current.Enabled)
        {
            await SetAsync(true, _current.LocalNetwork, ct);
        }

        _server?.Pairing.Open();
    }

    /// <summary>The words and patterns hidden from companions, on top of the built-in secret shapes.</summary>
    public async Task<MaskingSettings> LoadMaskingAsync(CancellationToken ct)
    {
        var masking = await _settings.LoadAsync(MaskingSettings.Section, new MaskingSettings(), ct);
        if (_runtime.Engine is { } engine)
        {
            engine.Masker = new SecretMasker(masking);
        }

        return masking;
    }

    /// <summary>Saves the words and patterns to hide, and uses them from the next message on.</summary>
    public async Task SaveMaskingAsync(MaskingSettings masking, CancellationToken ct)
    {
        await _settings.SaveAsync(MaskingSettings.Section, masking, ct);
        if (_runtime.Engine is { } engine)
        {
            engine.Masker = new SecretMasker(masking);
        }
    }

    /// <summary>Removes a paired device and cuts it off at once.</summary>
    public async Task RevokeAsync(string deviceId, CancellationToken ct)
    {
        if (_server is not null)
        {
            await _server.RevokeAsync(deviceId, ct);
        }
    }

    /// <summary>Takes the pairing code off the screen; it stops working.</summary>
    public void ClosePairing() => _server?.Pairing.Close();

    /// <summary>The view now, then again on every change, and every second while a code is on screen (for its countdown).</summary>
    public async IAsyncEnumerable<RemoteView> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await InitializeAsync(ct);
        var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        lock (_watchers)
        {
            _watchers.Add(changes);
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var view = View();
                yield return view;
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (view.IsPairing)
                {
                    tick.CancelAfter(TimeSpan.FromSeconds(1));
                }

                try
                {
                    await changes.Reader.ReadAsync(tick.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                }
            }
        }
        finally
        {
            lock (_watchers)
            {
                _watchers.Remove(changes);
            }
        }
    }

    /// <summary>What the Devices screen shows now.</summary>
    public RemoteView View()
    {
        if (_server is null)
        {
            return new RemoteView(IsAvailable, false, false, IsAvailable ? "Starting…" : "Only the host has devices.", "", null, [], []);
        }

        var connected = _server.ConnectedDeviceIds.ToHashSet();
        var devices = _server.Devices.Devices.Select(d => DeviceRow.From(d, connected.Contains(d.Id))).ToImmutableList();
        var status = _error.Length > 0 ? _error
            : !_current.Enabled ? "Off: no device can connect."
            : _server.IsListening
                ? (_current.LocalNetwork ? $"On for this computer and the local network, at {string.Join(", ", _server.Addresses())}" : $"On for this computer only, at {string.Join(", ", _server.Addresses())}")
                : "Off";

        PairingView? pairing = null;
        if (_server.Invite(_server.Addresses()) is { } invite)
        {
            var left = _server.Pairing.Expires - _time.GetUtcNow();
            pairing = new PairingView(
                invite.ToLink(),
                invite.Code,
                string.Join(", ", invite.Addresses),
                $"Works for one device, for {Math.Max(0, (int)left.TotalMinutes)}:{Math.Max(0, left.Seconds):00} more");
        }

        return new RemoteView(true, _current.Enabled, _current.LocalNetwork, status, DeviceKeys.FingerprintOf(_server.PublicKey), pairing, devices, _activity);
    }

    private void ApplyLocked()
    {
        _error = "";
        if (!_current.Enabled)
        {
            _server!.Pairing.Close();
            return;
        }

        try
        {
            _server!.Start(_current.LocalNetwork ? ListenScope.LocalNetwork : ListenScope.ThisComputer, _current.Port);
        }
        catch (System.Net.Sockets.SocketException e)
        {
            _error = $"Couldn't listen on port {_current.Port}: {e.Message}";
        }
    }

    private void Notify()
    {
        lock (_watchers)
        {
            foreach (var watcher in _watchers)
            {
                watcher.Writer.TryWrite(true);
            }
        }
    }

    private async Task<DeviceKeys> LoadKeysAsync(CancellationToken ct)
    {
        var name = AppData.SecretName("link:host-key");
        if (_secrets.IsAvailable && await _secrets.ReadAsync(name, ct) is { Length: > 0 } stored)
        {
            try
            {
                return DeviceKeys.Import(stored);
            }
            catch (FormatException)
            {
            }
        }

        var keys = DeviceKeys.Create();
        if (_secrets.IsAvailable)
        {
            await _secrets.WriteAsync(name, keys.ExportPrivate(), ct);
        }

        return keys;
    }

    private static string HostName()
    {
        try
        {
            return Environment.MachineName;
        }
        catch (InvalidOperationException)
        {
            return "Host";
        }
    }
}
