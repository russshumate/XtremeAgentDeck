using System.Diagnostics;

namespace XtremeAgentDeck.Core.Sessions.Git;

/// <summary>What one git command printed, and how it ended.</summary>
public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Runs the git on the PATH.</summary>
public static class GitRunner
{
    /// <summary>
    /// Runs git in a folder with the arguments passed as they are (no shell). Returns null when git
    /// is missing or takes longer than the timeout.
    /// </summary>
    public static GitResult? Run(string folder, IEnumerable<string> args, TimeSpan? timeout = null)
    {
        try
        {
            var info = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            info.ArgumentList.Add("-C");
            info.ArgumentList.Add(folder);
            foreach (var a in args)
            {
                info.ArgumentList.Add(a);
            }

            // Never take git's optional locks (index refreshes) just to look.
            info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            // A fetch that would ask for a password fails instead of waiting for an answer no one gives.
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";

            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)(timeout ?? TimeSpan.FromSeconds(5)).TotalMilliseconds))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return null;
            }

            return new GitResult(process.ExitCode, output.Result, error.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
