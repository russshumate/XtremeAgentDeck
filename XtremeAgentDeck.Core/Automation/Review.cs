using System.Collections.Immutable;
using System.Text.Json.Serialization;
using XtremeAgentDeck.Core.Sessions.Git;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>One file a session changed, with its lines added and removed and the change itself.</summary>
public sealed record ChangedFile(string Path, int Added, int Removed, string Patch)
{
    /// <summary>True when the change was cut to fit a phone's screen.</summary>
    public bool Truncated { get; init; }

    /// <summary>"+12 −3", for the file's row.</summary>
    [JsonIgnore]
    public string CountText => $"+{Added} \u2212{Removed}";

    [JsonIgnore]
    public string Heading => $"{Path}  {CountText}";
}

/// <summary>What a finished session changed, and where its pull request stands: what you review in the app.</summary>
public sealed record ReviewData(ImmutableList<ChangedFile> Files, string Against)
{
    public PullRequestInfo? PullRequest { get; init; }

    /// <summary>Why it can't be merged from here, when it can't; blank when it can.</summary>
    public string MergeBlocked { get; init; } = "";

    /// <summary>True when there were more files than shown.</summary>
    public bool MoreFiles { get; init; }

    [JsonIgnore]
    public int Added => Files.Sum(f => f.Added);

    [JsonIgnore]
    public int Removed => Files.Sum(f => f.Removed);

    /// <summary>"+40 −12 in 5 files, against main".</summary>
    [JsonIgnore]
    public string SummaryText => Files.IsEmpty
        ? $"No changes against {Against}."
        : $"+{Added} \u2212{Removed} in {Files.Count}{(MoreFiles ? "+" : "")} file{(Files.Count == 1 ? "" : "s")}, against {Against}";

    [JsonIgnore]
    public bool HasPullRequest => PullRequest is not null;

    /// <summary>"PR #26 · checks passed · approved".</summary>
    [JsonIgnore]
    public string PullRequestText => PullRequest is null ? "No pull request yet." : new WorkProgress { PullRequest = PullRequest }.Text;

    [JsonIgnore]
    public Uri? PullRequestLink => PullRequest is { Url.Length: > 0 } pr && Uri.TryCreate(pr.Url, UriKind.Absolute, out var uri) ? uri : null;

    [JsonIgnore]
    public ImmutableList<PullRequestComment> Comments => PullRequest?.Comments ?? [];

    [JsonIgnore]
    public bool HasComments => !Comments.IsEmpty;

    [JsonIgnore]
    public bool CanMerge => MergeBlocked.Length == 0;

    /// <summary>Why a pull request can't be merged from the app; blank when it can.</summary>
    public static string WhyNotMerge(PullRequestInfo? pr) => pr switch
    {
        null => "There is no pull request to merge yet. Send it back and ask the agent to open one.",
        { State: PullRequestState.Merged } => "It is merged already.",
        { State: PullRequestState.Closed } => "Its pull request was closed without merging.",
        { State: PullRequestState.Draft } => "Its pull request is still a draft.",
        { Checks: ChecksState.Failed } => "Its checks failed. Send it back with what to fix.",
        { Checks: ChecksState.Running } => "Its checks are still running.",
        { Review: ReviewState.ChangesRequested } => "A reviewer asked for changes.",
        _ => "",
    };
}

/// <summary>Reads what a session's branch changed, from git: every file against where the branch started, uncommitted changes included.</summary>
public static class GitDiff
{
    /// <summary>The most files shown.</summary>
    public const int MaxFiles = 40;

    /// <summary>The most lines of one file's change shown.</summary>
    public const int MaxLines = 400;

    /// <summary>What the folder's work changed; null when it isn't a git folder.</summary>
    public static ReviewData? Read(string folder)
    {
        if (!Directory.Exists(folder) || BaseOf(folder) is not { } @base)
        {
            return null;
        }

        if (GitRunner.Run(folder, ["diff", "--numstat", @base.Commit]) is not { Succeeded: true } numstat)
        {
            return null;
        }

        var rows = numstat.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('\t'))
            .Where(p => p.Length >= 3)
            .ToList();
        var files = ImmutableList.CreateBuilder<ChangedFile>();
        foreach (var row in rows.Take(MaxFiles))
        {
            var path = row[2];
            int.TryParse(row[0], out var added);
            int.TryParse(row[1], out var removed);
            var patch = GitRunner.Run(folder, ["diff", @base.Commit, "--", path]) is { Succeeded: true } diff ? diff.Output : "";
            var lines = patch.Split('\n');
            // The header lines say nothing a reader needs; the change starts at the first "@@".
            var start = Array.FindIndex(lines, l => l.StartsWith("@@", StringComparison.Ordinal));
            var body = start >= 0 ? lines[start..] : row[0] == "-" ? ["(binary file)"] : lines;
            files.Add(new ChangedFile(path, added, removed, string.Join("\n", body.Take(MaxLines)).TrimEnd()) { Truncated = body.Length > MaxLines });
        }

        return new ReviewData(files.ToImmutable(), @base.Name) { MoreFiles = rows.Count > MaxFiles };
    }

    /// <summary>Where the branch started: its merge base with origin's main branch, or the local one.</summary>
    private static (string Commit, string Name)? BaseOf(string folder)
    {
        foreach (var name in new[] { "origin/main", "origin/master", "main", "master" })
        {
            if (GitRunner.Run(folder, ["merge-base", "HEAD", name]) is { Succeeded: true } mb && mb.Output.Trim() is { Length: > 0 } commit)
            {
                return (commit, name);
            }
        }

        return null;
    }
}

/// <summary>Made-up changes for the sample sessions' reviews.</summary>
public static class SampleDiffs
{
    public static ReviewData For(string branch) => new(
        [
            new("XtremeAgentDeck.Core/Feed/FeedActions.cs", 18, 3,
                "@@ -41,9 +41,24 @@ public static class FeedActions\n     public static NewSessionRequest StartWork(FeedItem item, string repository)\n     {\n-        var task = item.Title;\n+        // The ticket is the task, with a link back to it.\n+        var task = WorkLink.TaskFor(item.Key, item.Title, item.Body, item.Url);\n+        var branch = WorkLink.BranchFor(item.Key, item.Title);\n+        return new NewSessionRequest(repository, task, branch);\n     }"),
            new("XtremeAgentDeck/Presentation/BoardPage.xaml", 12, 0,
                "@@ -402,6 +402,18 @@\n+          <Button Command=\"{Binding StartWork}\"\n+                  CommandParameter=\"{Binding}\"\n+                  Content=\"Start work\"\n+                  AutomationProperties.AutomationId=\"FeedStartButton\" />"),
            new("XtremeAgentDeck.Tests/TicketStartTests.cs", 34, 0,
                "@@ -0,0 +1,34 @@\n+public class TicketStartTests\n+{\n+    [Test]\n+    public void The_ticket_becomes_the_task_with_a_link_back()\n+    {\n+        var request = FeedActions.StartWork(Ticket(\"DECK-26\"), \"~/code/agent-deck\");\n+        request.Branch.Should().Be(\"agent/deck-26-turn-a-ticket-into-agent-work\");\n+    }\n+}"),
        ], "origin/main");
}
