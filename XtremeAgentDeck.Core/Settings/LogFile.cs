using System.Text;

namespace XtremeAgentDeck.Core.Settings;

/// <summary>
/// A plain log file for finding out what went wrong in a program without a window. When it is full it becomes the old
/// one and a new one starts, so it never grows past twice its size.
/// </summary>
public sealed class LogFile(string path, TimeProvider time, long maxBytes = 1_000_000)
{
    private readonly object _gate = new();

    /// <summary>The file before this one.</summary>
    public string OldPath { get; } = Path.ChangeExtension(path, ".old" + Path.GetExtension(path));

    /// <summary>Adds a line with the time. Never throws: a log that can't be written must not stop the program.</summary>
    public void Add(string line)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                if (new FileInfo(path) is { Exists: true } file && file.Length >= maxBytes)
                {
                    File.Move(path, OldPath, overwrite: true);
                }

                File.AppendAllText(path, $"{time.GetLocalNow():yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
