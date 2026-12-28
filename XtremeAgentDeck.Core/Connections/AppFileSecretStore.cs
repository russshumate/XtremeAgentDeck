using System.Text.Json;

namespace XtremeAgentDeck.Core.Connections;

/// <summary>
/// Secrets in a file in the app's own private storage, for phones: Android and iOS keep every app's storage to itself.
/// Used for the companion's device key until the deck uses the Android Keystore and the iOS Keychain directly. The host
/// never uses it: desktops have a secure store.
/// </summary>
public sealed class AppFileSecretStore(string path) : ISecretStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsAvailable => true;

    public async ValueTask<string?> ReadAsync(string name, CancellationToken ct)
    {
        var all = await LoadAsync(ct);
        return all.TryGetValue(name, out var secret) ? secret : null;
    }

    public async ValueTask WriteAsync(string name, string secret, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = await LoadAsync(ct);
            all[name] = secret;
            await SaveAsync(all, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DeleteAsync(string name, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = await LoadAsync(ct);
            if (all.Remove(name))
            {
                await SaveAsync(all, ct);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<Dictionary<string, string>> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(stream, cancellationToken: ct) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private async ValueTask SaveAsync(Dictionary<string, string> all, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, all, cancellationToken: ct);
        }

        File.Move(temp, path, overwrite: true);
    }
}
