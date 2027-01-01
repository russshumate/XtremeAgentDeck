using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Sessions.Git;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>Where to look for Claude Code sessions, and how far back.</summary>
public sealed record ClaudeCodeOptions
{
    /// <summary>The Claude Code data folder: CLAUDE_CONFIG_DIR when set, otherwise ~/.claude.</summary>
    public string Home { get; init; } = DefaultHome();

    /// <summary>Ended sessions older than this stay off the board.</summary>
    public TimeSpan RecentWindow { get; init; } = TimeSpan.FromDays(7);

    /// <summary>The most ended sessions to show; running sessions always show.</summary>
    public int MaxEndedSessions { get; init; } = 60;

    /// <summary>How often the board refreshes even when no file changed (ages, ended processes).</summary>
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Claude Desktop's <c>claude-code-sessions</c> folder, whose records say which sessions are archived there and what
    /// they are named; blank reads none (<see cref="ClaudeDesktopSessions"/>).
    /// </summary>
    public string DesktopSessions { get; init; } = "";

    public static string DefaultHome() =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
}

/// <summary>
/// Finds Claude Code sessions on this machine by reading the files Claude Code already writes:
/// <c>sessions/&lt;pid&gt;.json</c> for the processes running now, and
/// <c>projects/&lt;folder&gt;/&lt;session&gt;.jsonl</c> for each session's transcript.
/// It only reads; it never changes those files.
/// </summary>
public sealed partial class ClaudeCodeSessionSource : ISessionSource, ISpendMeter, ISessionSpend
{
    private readonly UsageTracker _usage = new();

    /// <summary>The estimated cost of every session's model calls on a day, from the usage in their transcripts.</summary>
    public decimal SpentOn(DateTimeOffset day) => _usage.SpentOn(_usage.DayOf(day));

    /// <summary>What a session cost on each day, from the usage in its transcript.</summary>
    public IReadOnlyDictionary<DateOnly, decimal>? SpendByDay(SessionCard card) =>
        _transcripts.TryGetValue(card.Id, out var path) && File.Exists(path) ? _usage.Read(path).ByDay : null;

    /// <summary>The card with what its session cost so far, from the usage its transcript records.</summary>
    private SessionCard WithCost(SessionCard card, string? path) =>
        path is null ? card : card with { Cost = Math.Round(_usage.Read(path).Total, 2) };

    private readonly ClaudeCodeOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<int, bool> _isRunning;
    private readonly IMergeCheck _mergeCheck;
    private readonly ConcurrentDictionary<string, (long Length, DateTime WrittenUtc, TranscriptSummary Summary)> _cache = new();
    private readonly ConcurrentDictionary<string, string> _transcripts = new(StringComparer.OrdinalIgnoreCase);
    private (string Path, long Length, DateTime WrittenUtc, SessionDetails Details)? _lastDetails;
    private readonly ClaudeDesktopSessions _desktop;

    public ClaudeCodeSessionSource(ClaudeCodeOptions options, TimeProvider time, Func<int, bool>? isRunning = null, IMergeCheck? mergeCheck = null)
    {
        _options = options;
        _time = time;
        _isRunning = isRunning ?? IsProcessRunning;
        _mergeCheck = mergeCheck ?? new GitMergeCheck(time);
        _desktop = new ClaudeDesktopSessions(options.DesktopSessions);
    }

    public ClaudeCodeSessionSource(TimeProvider time) : this(new ClaudeCodeOptions(), time) { }

    private string SessionsDir => Path.Combine(_options.Home, "sessions");
    private string ProjectsDir => Path.Combine(_options.Home, "projects");

    /// <summary>True when the Claude Code data folder exists on this machine.</summary>
    public bool IsAvailable => Directory.Exists(ProjectsDir);

    public ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct) =>
        new(Task.Run(() => Load(ct), ct));

    public async IAsyncEnumerable<IReadOnlyList<SessionCard>> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        using var sessionsWatcher = Watch(SessionsDir, "*.json", includeSubdirectories: false, changes.Writer);
        using var projectsWatcher = Watch(ProjectsDir, "*.jsonl", includeSubdirectories: true, changes.Writer);

        while (!ct.IsCancellationRequested)
        {
            yield return await GetSessionsAsync(ct);

            // Wait for a file change or the refresh interval, whichever comes first.
            using var tick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tick.CancelAfter(_options.RefreshInterval);
            try
            {
                await changes.Reader.ReadAsync(tick.Token);
                // A busy session writes many lines in a burst: let it settle before reading.
                await Task.Delay(TimeSpan.FromMilliseconds(750), ct);
                changes.Reader.TryRead(out _);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Refresh interval passed with no change.
            }
        }
    }

    private IReadOnlyList<SessionCard> Load(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var live = ReadLiveSessions();
        var cards = new List<SessionCard>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Running sessions first: they always show, however old their transcript is.
        foreach (var session in live.Values)
        {
            ct.ThrowIfCancellationRequested();
            var path = FindTranscript(session);
            if (path is not null)
            {
                _transcripts[session.SessionId] = path;
            }

            var transcript = path is not null ? Summarize(path) : null;
            cards.Add(WithCost(ToCard(session, transcript ?? new TranscriptSummary { SessionId = session.SessionId, Folder = session.Folder }, now), path));
            seen.Add(session.SessionId);
        }

        // Then the most recent ended sessions.
        var cutoff = now.UtcDateTime - _options.RecentWindow;
        var recent = RecentTranscripts(cutoff)
            .Where(f => !seen.Contains(Path.GetFileNameWithoutExtension(f.Name)))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(_options.MaxEndedSessions);

        foreach (var file in recent)
        {
            ct.ThrowIfCancellationRequested();
            // A transcript with no times in it (an older or newer format, or a broken file) still gets a card,
            // dated by its file, so a session never just disappears.
            if (Summarize(file.FullName) is { } transcript
                && (transcript.LastActivity is not null || transcript.Problem is not null || transcript.MessagesRead > 0 || transcript.SummaryTitle is { Length: > 0 }))
            {
                transcript = transcript.LastActivity is null ? transcript with { LastActivity = new DateTimeOffset(file.LastWriteTimeUtc) } : transcript;
                _transcripts[transcript.SessionId] = file.FullName;
                cards.Add(WithCost(ToCard(null, transcript, now), file.FullName));
            }
        }

        // What Claude Desktop says about each: archived there, and its name in the sidebar, which the card takes.
        var desktop = _desktop.Read();
        return desktop.Count == 0 ? cards
            : [.. cards.Select(c => desktop.TryGetValue(c.Id, out var record)
                ? c with { Desktop = record, Title = SessionRules.TitleOf(record, c.Title) }
                : c)];
    }

    public ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct) =>
        new(Task.Run(() => LoadDetails(card), ct));

    private SessionDetails LoadDetails(SessionCard card)
    {
        if (!_transcripts.TryGetValue(card.Id, out var path) || !File.Exists(path))
        {
            return SessionDetails.FromCard(card);
        }

        try
        {
            // The board refreshes when any session changes; only re-read this one when its own file did.
            var info = new FileInfo(path);
            if (_lastDetails is { } last && last.Path == path && last.Length == info.Length
                && last.WrittenUtc == info.LastWriteTimeUtc)
            {
                return last.Details with { Card = card };
            }

            var details = TranscriptDetailsReader.Read(path, card);
            _lastDetails = (path, info.Length, info.LastWriteTimeUtc, details);
            return details;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SessionDetails.FromCard(card);
        }
    }

    private SessionCard ToCard(LiveSession? live, TranscriptSummary transcript, DateTimeOffset now)
    {
        var folder = transcript.Folder ?? live?.Folder ?? "";
        transcript = SessionRules.WithLiveBackground(live, transcript);
        if (transcript.Problem is { } problem)
        {
            // Say so, rather than guess: a running one is still at work, an ended one needs a look.
            return new SessionCard(
                transcript.SessionId,
                SessionRules.TitleOf(live, transcript, folder),
                SessionRules.ProjectOf(folder),
                SessionRules.BranchOf(transcript.Branch),
                SessionRules.AgentName,
                live is not null ? SessionStatus.Working : SessionStatus.ReadyToReview,
                "",
                transcript.LastActivity ?? now)
            {
                Folder = folder,
                ProcessId = live?.Pid ?? 0,
                DesktopSessionId = ClaudeDesktopOpener.DesktopSessionIdOf(live),
                ToolVersion = transcript.Version ?? "",
                ReadProblem = problem,
            };
        }

        if (folder.Length > 0 && transcript.LastActivity is { } last
            && (SessionRules.WaitOf(live, transcript) == WaitKind.TurnEnded || SessionRules.AsksToArchive(live, transcript)))
        {
            // Its last turn may have changed or committed something: what git said before that turn ended is out of date.
            _mergeCheck.Forget(folder, last);
        }

        var status = SessionRules.StatusOf(
            live, transcript, isMerged: _mergeCheck.IsMerged, hasChanges: _mergeCheck.HasUncommittedChanges, isAhead: _mergeCheck.HasUnpushedCommits,
            hasMergedWork: _mergeCheck.HasMergedWork);
        var detail = SessionRules.DetailOf(status, live, transcript);
        var asksToArchive = status != SessionStatus.Working && SessionRules.AsksToArchive(live, transcript);
        if ((status == SessionStatus.ReadyToReview || (status == SessionStatus.NeedsYou && asksToArchive))
            && SessionRules.ReviewReasonOf(transcript, _mergeCheck.HasUncommittedChanges, _mergeCheck.HasUnpushedCommits) is { } reason)
        {
            detail = detail.Length > 0 ? $"{reason} · {detail}" : reason;
        }

        // Only a session that stopped has finished: a report line mid-turn isn't its last word yet.
        var report = status == SessionStatus.Working ? (Report: WorkReport.None, Note: "") : WorkReports.Parse(transcript.LastAssistantText);
        return new SessionCard(
            transcript.SessionId,
            SessionRules.TitleOf(live, transcript, folder),
            SessionRules.ProjectOf(folder),
            SessionRules.BranchOf(transcript.Branch),
            SessionRules.AgentName,
            status,
            detail,
            transcript.LastActivity ?? now)
        {
            Folder = folder,
            FirstPrompt = transcript.FirstPrompt ?? "",
            ProcessId = live?.Pid ?? 0,
            LastPromptAt = transcript.LastPromptAt,
            ToolVersion = transcript.Version ?? "",
            Origin = transcript.Entrypoint ?? "",
            DesktopSessionId = ClaudeDesktopOpener.DesktopSessionIdOf(live),
            Wait = status == SessionStatus.NeedsYou ? SessionRules.WaitOf(live, transcript) : WaitKind.None,
            Background = status == SessionStatus.Working ? SessionRules.BackgroundOf(transcript.BackgroundTasks) : "",
            AsksToArchive = asksToArchive,
            Question = SessionRules.QuestionOf(status, status == SessionStatus.NeedsYou ? SessionRules.WaitOf(live, transcript) : WaitKind.None, transcript),
            Report = report.Report,
            ReportNote = report.Note,
        };
    }

    private Dictionary<string, LiveSession> ReadLiveSessions()
    {
        var result = new Dictionary<string, LiveSession>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(SessionsDir))
        {
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(SessionsDir, "*.json"))
        {
            if (ParseLiveSession(file) is { } session && _isRunning(session.Pid))
            {
                result[session.SessionId] = session;
            }
        }

        return result;
    }

    /// <summary>Reads one <c>sessions/&lt;pid&gt;.json</c> entry; null when it can't be read.</summary>
    public static LiveSession? ParseLiveSession(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var o = doc.RootElement;
            if (!o.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var pidValue)
                || Text(o, "sessionId") is not { Length: > 0 } sessionId)
            {
                return null;
            }

            var startedAt = o.TryGetProperty("startedAt", out var started) && started.TryGetInt64(out var ms) && ms > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                : (DateTimeOffset?)null;
            return new LiveSession(pidValue, sessionId, Text(o, "cwd"), Text(o, "name"), Text(o, "status"), Text(o, "entrypoint"), Text(o, "hostSessionId"), startedAt);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null; // Being rewritten right now, or just removed.
        }

        static string? Text(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private IEnumerable<FileInfo> RecentTranscripts(DateTime cutoffUtc)
    {
        if (!Directory.Exists(ProjectsDir))
        {
            yield break;
        }

        foreach (var dir in new DirectoryInfo(ProjectsDir).EnumerateDirectories())
        {
            if (dir.LastWriteTimeUtc < cutoffUtc && !HasRecentFile(dir, cutoffUtc))
            {
                continue;
            }

            foreach (var file in dir.EnumerateFiles("*.jsonl"))
            {
                if (file.LastWriteTimeUtc >= cutoffUtc)
                {
                    yield return file;
                }
            }
        }

        // A folder's own time can lag behind the files in it, so check them when it looks old.
        static bool HasRecentFile(DirectoryInfo dir, DateTime cutoff) =>
            dir.EnumerateFiles("*.jsonl").Any(f => f.LastWriteTimeUtc >= cutoff);
    }

    private string? FindTranscript(LiveSession session)
    {
        var name = session.SessionId + ".jsonl";
        if (session.Folder is { Length: > 0 } folder)
        {
            var guess = Path.Combine(ProjectsDir, EncodeFolder(folder), name);
            if (File.Exists(guess))
            {
                return guess;
            }
        }

        return Directory.Exists(ProjectsDir)
            ? new DirectoryInfo(ProjectsDir).EnumerateDirectories()
                .Select(d => Path.Combine(d.FullName, name))
                .FirstOrDefault(File.Exists)
            : null;
    }

    /// <summary>Claude Code names a project's transcript folder after its path, with every other character as '-'.</summary>
    public static string EncodeFolder(string folder) => NonAlphanumeric().Replace(folder, "-");

    private TranscriptSummary? Summarize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (_cache.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.WrittenUtc == info.LastWriteTimeUtc)
            {
                return cached.Summary;
            }

            var summary = TranscriptReader.Read(path);
            if (summary.Problem is null || !summary.Problem.StartsWith("its file couldn't be opened", StringComparison.Ordinal))
            {
                _cache[path] = (info.Length, info.LastWriteTimeUtc, summary);
            }

            return summary;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new TranscriptSummary { SessionId = Path.GetFileNameWithoutExtension(path), Problem = $"its file couldn't be opened ({e.Message.TrimEnd('.')})" };
        }
    }

    private static FileSystemWatcher? Watch(string dir, string filter, bool includeSubdirectories, ChannelWriter<bool> changes)
    {
        if (!Directory.Exists(dir))
        {
            return null;
        }

        var watcher = new FileSystemWatcher(dir, filter)
        {
            IncludeSubdirectories = includeSubdirectories,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        FileSystemEventHandler onChange = (_, _) => changes.TryWrite(true);
        watcher.Changed += onChange;
        watcher.Created += onChange;
        watcher.Deleted += onChange;
        watcher.Renamed += (_, _) => changes.TryWrite(true);
        watcher.Error += (_, _) => changes.TryWrite(true);
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private static bool IsProcessRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NonAlphanumeric();
}
