using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>
/// The Limits section of the host's settings: how many agents run at once in each pool of slots, how many heavy builds
/// and test runs run at once across all agents, and how much the day may cost.
/// </summary>
public sealed record LimitSettings
{
    public const string Section = "limits";

    /// <summary>The Start pool's size: the most sessions you started running at once; more waits for a free slot.</summary>
    public int MaxStart { get; init; } = 3;

    /// <summary>The Long pool's size: the most long-lasting sessions (those on the Shelf) at work at once.</summary>
    public int MaxLong { get; init; } = 5;

    /// <summary>The Auto pool's size: the most sessions the Autopilot started running at once; more waits for a free slot.</summary>
    public int MaxAuto { get; init; } = 3;

    /// <summary>
    /// The single agent limit of settings saved before there were pools; read only. <see cref="Checked"/> carries it
    /// over as the Start pool's size.
    /// </summary>
    [System.Text.Json.Serialization.JsonPropertyName("maxAgents")]
    public int? OldMaxAgents { get; init; }

    /// <summary>The most heavy builds and test runs at once, across every agent; the others wait their turn.</summary>
    public int MaxHeavyJobs { get; init; } = 2;

    /// <summary>
    /// What a day may cost, in US dollars at API prices; 0 for no limit. Once reached, triggers pause and waiting work
    /// stays waiting until the next day, while running agents finish their turn.
    /// </summary>
    public decimal DailySpendLimit { get; init; } = 25m;

    /// <summary>
    /// Folder-name patterns, separated by commas, for sessions that count as Auto though the Autopilot didn't start them,
    /// such as "auto-*". Matched against the session's working folder name or its worktree name, case ignored, with
    /// <c>*</c> for any run of characters. Empty by default.
    /// </summary>
    public string AutoFolders { get; init; } = "";

    /// <summary>Folder-name patterns, separated by commas, for sessions that count as Long though they aren't on the Shelf, such as "long-*".</summary>
    public string LongFolders { get; init; } = "";

    /// <summary>The size of one pool.</summary>
    public int SizeOf(Board.SlotPool pool) => pool switch
    {
        Board.SlotPool.Long => MaxLong,
        Board.SlotPool.Auto => MaxAuto,
        _ => MaxStart,
    };

    /// <summary>The limits, each kept to a sensible range, with an older single limit carried over as Start's size.</summary>
    public LimitSettings Checked() => this with
    {
        MaxStart = Math.Clamp(OldMaxAgents ?? MaxStart, 1, 50),
        MaxLong = Math.Clamp(MaxLong, 1, 50),
        MaxAuto = Math.Clamp(MaxAuto, 1, 50),
        OldMaxAgents = null,
        MaxHeavyJobs = Math.Clamp(MaxHeavyJobs, 1, 20),
        DailySpendLimit = Math.Max(0m, Math.Round(DailySpendLimit, 2)),
        AutoFolders = Board.FolderPools.Tidy(AutoFolders),
        LongFolders = Board.FolderPools.Tidy(LongFolders),
    };
}

/// <summary>Work waiting for a free slot, to start when an agent finishes.</summary>
/// <param name="Id">Its own id.</param>
/// <param name="Repository">Where it starts.</param>
/// <param name="Task">The task.</param>
/// <param name="Branch">Its branch.</param>
/// <param name="Title">What it is, for its card.</param>
/// <param name="QueuedAt">When it started waiting.</param>
public sealed record QueuedWork(string Id, string Repository, string Task, string Branch, string Title, DateTimeOffset QueuedAt)
{
    /// <summary>The feed item it is for, when a trigger queued it.</summary>
    public string ItemId { get; init; } = "";

    public string Key { get; init; } = "";

    public string Url { get; init; } = "";

    /// <summary>What the trigger asked for; WaitForYou for work you started by hand.</summary>
    public NewWorkAction Mode { get; init; } = NewWorkAction.WaitForYou;

    public bool ReadOnly { get; init; }

    /// <summary>What to do if the branch exists by the time it starts.</summary>
    public Sessions.BranchUse Use { get; init; } = Sessions.BranchUse.NewName;

    public Sessions.NewSessionRequest Request => new(Repository, Task, Branch) { Use = Use, ReadOnly = ReadOnly };

    /// <summary>The card it shows as while it waits.</summary>
    public const string CardPrefix = "queued:";
}

/// <summary>A heavy build or test run, holding a slot or waiting for one.</summary>
public sealed record HeavyJob(string SessionId, string Command, DateTimeOffset Since);

/// <summary>Where the heavy jobs stand: those running and those waiting their turn.</summary>
public sealed record HeavyJobsState(ImmutableList<HeavyJob> Running, ImmutableList<HeavyJob> Waiting, int Max);

/// <summary>Which commands count as heavy: builds and test runs, which slow every agent down when many run at once.</summary>
public static partial class HeavyJobs
{
    public static bool IsHeavy(string? command) => !string.IsNullOrWhiteSpace(command) && Heavy().IsMatch(command);

    [GeneratedRegex(
        @"(^|[\s;&|(/\\])(dotnet\s+(build|test|publish|pack)|msbuild|npm\s+(run\s+)?(build|test)|pnpm\s+(run\s+)?(build|test)|yarn\s+(run\s+)?(build|test)|npx\s+(jest|vitest|playwright)|gradlew?(\.bat)?\s[^;&|]*(build|test|assemble)|mvnw?\s|cargo\s+(build|test)|go\s+(build|test)|pytest|python\s+-m\s+pytest|make(\s|$)|cmake\s+--build|xcodebuild)",
        RegexOptions.IgnoreCase)]
    private static partial Regex Heavy();
}

/// <summary>
/// Lets only so many heavy builds and test runs run at once, across every agent. An agent about to run one asks for a
/// slot (the deck's hook holds its tool call until there is one) and gives it back when the command ends. A slot not
/// given back is taken back after <see cref="LeaseFor"/>, so a crashed agent never holds one for ever.
/// </summary>
public sealed class HeavyJobGate(TimeProvider time)
{
    private readonly object _gate = new();
    private readonly List<HeavyJob> _running = [];
    private readonly LinkedList<(HeavyJob Job, TaskCompletionSource Turn)> _waiting = new();

    /// <summary>How many may run at once.</summary>
    public int Max { get; set; } = 2;

    /// <summary>How long a slot is held at most when its end is never heard.</summary>
    public TimeSpan LeaseFor { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Raised when a job starts, ends or starts waiting.</summary>
    public event EventHandler? Changed;

    /// <summary>Where the jobs stand now.</summary>
    public HeavyJobsState State()
    {
        lock (_gate)
        {
            Expire();
            return new([.. _running], [.. _waiting.Select(w => w.Job)], Max);
        }
    }

    /// <summary>True while the session waits for a slot.</summary>
    public bool IsWaiting(string sessionId)
    {
        lock (_gate)
        {
            return _waiting.Any(w => w.Job.SessionId == sessionId);
        }
    }

    /// <summary>Waits for a slot, then holds it until <see cref="Leave"/>. True when it got one; false when it gave up waiting.</summary>
    public async Task<bool> EnterAsync(string sessionId, string command, TimeSpan maxWait, CancellationToken ct)
    {
        TaskCompletionSource turn;
        LinkedListNode<(HeavyJob, TaskCompletionSource)> node;
        lock (_gate)
        {
            Expire();
            var job = new HeavyJob(sessionId, command, time.GetUtcNow());
            _running.RemoveAll(r => r.SessionId == sessionId); // One heavy job per session at a time.
            if (_running.Count < Max && _waiting.Count == 0)
            {
                _running.Add(job);
                Raise();
                return true;
            }

            turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            node = _waiting.AddLast((job, turn));
        }

        Raise();
        try
        {
            await turn.Task.WaitAsync(maxWait, time, ct);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            lock (_gate)
            {
                if (node.List is not null)
                {
                    _waiting.Remove(node);
                }
            }

            Raise();
            if (e is OperationCanceledException)
            {
                throw;
            }

            return false;
        }
    }

    /// <summary>The session's heavy job ended: its slot goes to the next one waiting.</summary>
    public void Leave(string sessionId)
    {
        lock (_gate)
        {
            if (_running.RemoveAll(r => r.SessionId == sessionId) == 0)
            {
                return;
            }

            Admit();
        }

        Raise();
    }

    /// <summary>Changes how many may run at once; more room lets the waiting ones in.</summary>
    public void SetMax(int max)
    {
        lock (_gate)
        {
            Max = Math.Max(1, max);
            Admit();
        }

        Raise();
    }

    // Under the lock: drops slots held too long.
    private void Expire()
    {
        var cutoff = time.GetUtcNow() - LeaseFor;
        if (_running.RemoveAll(r => r.Since < cutoff) > 0)
        {
            Admit();
        }
    }

    // Under the lock: lets the next ones in while there is room.
    private void Admit()
    {
        while (_running.Count < Max && _waiting.First is { } next)
        {
            _waiting.RemoveFirst();
            _running.Add(next.Value.Job with { Since = time.GetUtcNow() });
            next.Value.Turn.TrySetResult();
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
