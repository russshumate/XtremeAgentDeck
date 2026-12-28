using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Tests;

/// <summary>A phone companion keeps its device key between runs.</summary>
public class AppFileSecretStoreTests
{
    [Test]
    public async Task A_key_written_once_is_read_back_by_the_next_run_and_can_be_removed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"secrets-{Guid.NewGuid():N}.json");
        try
        {
            var key = DeviceKeys.Create();
            await new AppFileSecretStore(path).WriteAsync("link:device-key", key.ExportPrivate(), CancellationToken.None);

            var again = new AppFileSecretStore(path);
            var stored = await again.ReadAsync("link:device-key", CancellationToken.None);
            DeviceKeys.Import(stored!).PublicKey.Should().Equal(key.PublicKey);

            await again.DeleteAsync("link:device-key", CancellationToken.None);
            (await again.ReadAsync("link:device-key", CancellationToken.None)).Should().BeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
