using System.Diagnostics;

namespace XtremeAgentDeck.Tests;

/// <summary>Scratch git repositories for tests, under the temp folder: never a real one.</summary>
internal static class GitScratch
{
    /// <summary>A new repository on main with one commit.</summary>
    public static string NewRepository(string name = "shop")
    {
        var root = Path.Combine(Path.GetTempPath(), "agent-deck-tests", Guid.NewGuid().ToString("N")[..8]);
        var repo = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        Git(repo, "init", "--quiet", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repo, "readme.md"), "shop\n");
        Git(repo, "add", "readme.md");
        Commit(repo, "first");
        return repo;
    }

    /// <summary>Commits everything in the folder.</summary>
    public static void Commit(string folder, string message)
    {
        Git(folder, "add", "-A");
        Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", message);
    }

    public static string Git(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(folder);
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
        }

        return output;
    }
}
