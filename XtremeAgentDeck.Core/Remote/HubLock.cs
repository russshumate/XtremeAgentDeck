using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// One host per user and data folder: two would overwrite each other's hook file, and agents would call the wrong one.
/// Whoever holds the lock is the host. The system lets go of it when the program ends, however it ends.
/// </summary>
public sealed class HubLock : IDisposable
{
    private readonly FileStream _file;

    private HubLock(FileStream file) => _file = file;

    /// <summary>The lock file for the real sessions, or for the made-up ones.</summary>
    public static string PathFor(bool isSample) => AppData.PathOf(isSample ? "sample-hub.lock" : "hub.lock");

    /// <summary>Takes the lock; null when another program holds it. Throws when the folder can't be written to.</summary>
    public static HubLock? TryTake(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            return new HubLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException e) when (e is not (DirectoryNotFoundException or PathTooLongException))
        {
            return null;
        }
    }

    // The file stays: deleting it could take it from under a program that is just opening it.
    public void Dispose() => _file.Dispose();
}
