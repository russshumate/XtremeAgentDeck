using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>A device paired with the host.</summary>
/// <param name="Id">A short id, from its public key.</param>
/// <param name="Name">What the device calls itself, such as "Ana's phone".</param>
/// <param name="Platform">What it runs: Windows, Android, a browser.</param>
/// <param name="PublicKey">Its public key, as text.</param>
/// <param name="PairedAt">When it was paired.</param>
/// <param name="LastSeen">When it last connected, if it has since pairing.</param>
public sealed record PairedDevice(string Id, string Name, string Platform, string PublicKey, DateTimeOffset PairedAt, DateTimeOffset? LastSeen = null)
{
    [JsonIgnore]
    public byte[] PublicKeyBytes => Convert.FromBase64String(PublicKey);

    /// <summary>Who the device is, for the engine and the audit log.</summary>
    public DeviceRef Ref => new(Id, Name)
    {
        Access = Access,
        Shares = Access == DeviceAccess.ReadOnly && ScopeName.Length > 0 ? new Board.BoardScope(ScopeName, ScopeRepositories, ScopeKeyPrefixes) : null,
    };

    /// <summary>What the device may do.</summary>
    public DeviceAccess Access { get; init; } = DeviceAccess.FullControl;

    /// <summary>For a read-only device, the scope its owner shared; blank for every session.</summary>
    public string ScopeName { get; init; } = "";

    public ImmutableList<string> ScopeRepositories { get; init; } = [];

    public ImmutableList<string> ScopeKeyPrefixes { get; init; } = [];

    /// <summary>What the device may do, as one line: "Full control", "Read-only: Storefront".</summary>
    public string AccessText => Access == DeviceAccess.ReadOnly
        ? ScopeName.Length > 0 ? $"Read-only: {ScopeName}" : "Read-only: every session"
        : "Full control";

    /// <summary>Four groups of characters to compare with the device's own screen.</summary>
    [JsonIgnore]
    public string Fingerprint => DeviceKeys.FingerprintOf(PublicKeyBytes);

    [JsonIgnore]
    public string PairedText => $"Paired {PairedAt.ToLocalTime():MMM d, HH:mm}";

    [JsonIgnore]
    public string LastSeenText => LastSeen is { } seen ? $"Last seen {seen.ToLocalTime():MMM d, HH:mm}" : "Not seen since pairing";
}

/// <summary>Keeps the paired devices between runs.</summary>
public interface IDeviceStore
{
    ValueTask<ImmutableList<PairedDevice>> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(ImmutableList<PairedDevice> devices, CancellationToken ct);
}

/// <summary>Paired devices in memory only: tests and demos.</summary>
public sealed class InMemoryDeviceStore : IDeviceStore
{
    private ImmutableList<PairedDevice> _devices = [];

    public ValueTask<ImmutableList<PairedDevice>> LoadAsync(CancellationToken ct) => ValueTask.FromResult(_devices);

    public ValueTask SaveAsync(ImmutableList<PairedDevice> devices, CancellationToken ct)
    {
        _devices = devices;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Paired devices in a JSON file in the app's data folder. Holds public keys only, nothing secret.</summary>
public sealed class JsonFileDeviceStore(string path) : IDeviceStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Path { get; } = path;

    public async ValueTask<ImmutableList<PairedDevice>> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return [];
            }

            await using var stream = File.OpenRead(Path);
            return (await JsonSerializer.DeserializeAsync<List<PairedDevice>>(stream, Options, ct))?.ToImmutableList() ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public async ValueTask SaveAsync(ImmutableList<PairedDevice> devices, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, devices, Options, ct);
            }

            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>The devices paired with the host. Thread-safe; every change is saved.</summary>
public sealed class DeviceRegistry
{
    private readonly IDeviceStore _store;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private ImmutableList<PairedDevice> _devices = [];

    private DeviceRegistry(IDeviceStore store, TimeProvider time)
    {
        _store = store;
        _time = time;
    }

    /// <summary>The registry, with the devices the store holds.</summary>
    public static async Task<DeviceRegistry> LoadAsync(IDeviceStore store, TimeProvider time, CancellationToken ct)
    {
        var registry = new DeviceRegistry(store, time);
        registry._devices = await store.LoadAsync(ct);
        return registry;
    }

    /// <summary>Every paired device, most recently paired first.</summary>
    public ImmutableList<PairedDevice> Devices
    {
        get
        {
            lock (_gate)
            {
                return _devices.OrderByDescending(d => d.PairedAt).ToImmutableList();
            }
        }
    }

    /// <summary>Raised after any change to the list.</summary>
    public event EventHandler? Changed;

    /// <summary>The paired device with this public key, if there is one.</summary>
    public PairedDevice? Find(byte[] publicKey)
    {
        var text = Convert.ToBase64String(publicKey);
        lock (_gate)
        {
            return _devices.FirstOrDefault(d => d.PublicKey == text);
        }
    }

    /// <summary>The paired device with this id, if there is one.</summary>
    public PairedDevice? FindById(string id)
    {
        lock (_gate)
        {
            return _devices.FirstOrDefault(d => d.Id == id);
        }
    }

    /// <summary>Pairs a device (again, if its key was paired before: it keeps one entry).</summary>
    public async Task<PairedDevice> AddAsync(byte[] publicKey, string name, string platform, CancellationToken ct,
        DeviceAccess access = DeviceAccess.FullControl, Board.BoardScope? shares = null)
    {
        var now = _time.GetUtcNow();
        var device = new PairedDevice(DeviceKeys.IdOf(publicKey), Clean(name, "Unnamed device"), Clean(platform, ""), Convert.ToBase64String(publicKey), now, now)
        {
            Access = access,
            ScopeName = access == DeviceAccess.ReadOnly && shares is { IsAll: false } ? shares.Name : "",
            ScopeRepositories = access == DeviceAccess.ReadOnly && shares is { IsAll: false } ? shares.Repositories : [],
            ScopeKeyPrefixes = access == DeviceAccess.ReadOnly && shares is { IsAll: false } ? shares.KeyPrefixes : [],
        };
        lock (_gate)
        {
            _devices = _devices.RemoveAll(d => d.Id == device.Id).Add(device);
        }

        await SaveAsync(ct);
        return device;
    }

    /// <summary>Notes that a device just connected.</summary>
    public async Task TouchAsync(string id, CancellationToken ct)
    {
        lock (_gate)
        {
            var index = _devices.FindIndex(d => d.Id == id);
            if (index < 0)
            {
                return;
            }

            _devices = _devices.SetItem(index, _devices[index] with { LastSeen = _time.GetUtcNow() });
        }

        await SaveAsync(ct);
    }

    /// <summary>Forgets a device. Returns false when it wasn't paired.</summary>
    public async Task<bool> RemoveAsync(string id, CancellationToken ct)
    {
        lock (_gate)
        {
            var before = _devices.Count;
            _devices = _devices.RemoveAll(d => d.Id == id);
            if (_devices.Count == before)
            {
                return false;
            }
        }

        await SaveAsync(ct);
        return true;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        ImmutableList<PairedDevice> devices;
        lock (_gate)
        {
            devices = _devices;
        }

        await _store.SaveAsync(devices, ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Clean(string text, string fallback)
    {
        var line = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return line.Length == 0 ? fallback : line.Length > 60 ? line[..60] : line;
    }
}
