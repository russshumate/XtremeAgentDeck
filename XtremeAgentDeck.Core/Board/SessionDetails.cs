using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Board;

/// <summary>What one step of a session's timeline was.</summary>
public enum TimelineKind
{
    /// <summary>You asked the agent something.</summary>
    Prompt,

    /// <summary>The agent answered in words.</summary>
    Reply,

    /// <summary>The agent ran a tool: a command, an edit, a search.</summary>
    ToolRun,

    /// <summary>The session stood still, waiting for you.</summary>
    Wait,

    /// <summary>Something else worth a line: the conversation was compacted, a turn was interrupted.</summary>
    Note,
}

/// <summary>One step of a session's timeline.</summary>
/// <param name="At">When it happened.</param>
/// <param name="Kind">What it was.</param>
/// <param name="Text">One line about it.</param>
public sealed record TimelineEntry(DateTimeOffset At, TimelineKind Kind, string Text)
{
    /// <summary>True when a tool run reported an error. Older hosts never set it.</summary>
    public bool Failed { get; init; }

    /// <summary>A Segoe Fluent glyph for the kind of step.</summary>
    public string Glyph => Kind switch
    {
        TimelineKind.Prompt => "\uE77B",  // Contact
        TimelineKind.Reply => "\uE8BD",   // Message
        TimelineKind.ToolRun => "\uE756", // CommandPrompt
        TimelineKind.Wait => "\uE916",    // Stopwatch
        _ => "\uE946",                    // Info
    };

    /// <summary>The time of day, shown beside the step.</summary>
    public string TimeText => At.ToLocalTime().ToString("HH:mm");
}

/// <summary>Who said a message.</summary>
public enum MessageRole
{
    You,
    Agent,
}

/// <summary>One message of the conversation, in full.</summary>
public sealed record SessionMessage(DateTimeOffset At, MessageRole Role, string Text)
{
    /// <summary>"You" or "Agent", for the label above the message.</summary>
    public string RoleText => Role == MessageRole.You ? "You" : "Agent";

    /// <summary>True when the agent said it.</summary>
    public bool IsAgent => Role == MessageRole.Agent;

    /// <summary>When it was said, as short local text.</summary>
    public string TimeText => At.ToLocalTime().ToString("MMM d, HH:mm");
}

/// <summary>Everything the details panel shows for one card.</summary>
/// <param name="Card">The card as the board shows it.</param>
/// <param name="Timeline">The session's steps, newest first.</param>
/// <param name="Messages">The latest messages, newest first.</param>
public sealed record SessionDetails(SessionCard Card, ImmutableList<TimelineEntry> Timeline, ImmutableList<SessionMessage> Messages)
{
    /// <summary>When the session started, if the transcript says.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>True when only the most recent part of a long transcript was read.</summary>
    public bool IsPartial { get; init; }

    /// <summary>What the finished session changed and where its pull request stands, for review; null while there is nothing to review.</summary>
    public Automation.ReviewData? Review { get; init; }

    /// <summary>True when the details show changes to review.</summary>
    public bool HasReview => Review is not null;

    /// <summary>True when the review can approve and merge from here.</summary>
    public bool CanMerge => Review is { CanMerge: true };

    /// <summary>Why it can't be merged from here, when it can't.</summary>
    public string MergeBlockedText => Review?.MergeBlocked ?? "";

    public string Title => Card.Title;

    public string Project => Card.Project;

    public string Branch => Card.Branch.Length > 0 ? Card.Branch : "No branch";

    public string Folder => Card.Folder.Length > 0 ? ShortFolder(Card.Folder) : "Unknown folder";

    /// <summary>A folder as shown: the home folder becomes "~", so a shared screen doesn't show your user name.</summary>
    public static string ShortFolder(string folder, string? home = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            return folder;
        }

        home = home.TrimEnd('\\', '/');
        return folder.StartsWith(home, StringComparison.OrdinalIgnoreCase)
            && (folder.Length == home.Length || folder[home.Length] is '\\' or '/')
            ? "~" + folder[home.Length..]
            : folder;
    }

    public string Agent => Card.Agent;

    /// <summary>The link back to the ticket or email the session was started from.</summary>
    public Uri? SourceLink => Card.SourceLink;

    public bool HasSource => Card.HasSource;

    public string SourceText => Card.HasSource ? $"Open {Card.SourceText}" : "";

    public SessionStatus Status => Card.Status;

    public string StatusText => Card.HasWait ? $"{BoardBuilder.TitleOf(Card.Status)}: {Card.WaitText.ToLowerInvariant()}" : BoardBuilder.TitleOf(Card.Status);

    public string Detail => Card.Detail;

    public string StartedText => StartedAt?.ToLocalTime().ToString("MMM d, HH:mm") ?? "Unknown";

    public string LastActivityText => Card.LastActivity.ToLocalTime().ToString("MMM d, HH:mm");

    public bool HasTimeline => !Timeline.IsEmpty;

    /// <summary>True when the session can be put on hold: it is on the board and not paused already.</summary>
    public bool CanPause => !Card.IsArchived && !Card.IsPaused;

    /// <summary>True when the session is on hold and can be resumed.</summary>
    public bool CanResume => Card.IsPaused;

    /// <summary>What a paused session waits for, and since when.</summary>
    public string PauseText => !Card.IsPaused
        ? ""
        : Card.PauseNote.Length > 0 ? $"Paused since {Card.PausedAt!.Value.ToLocalTime():MMM d, HH:mm}. Waiting for: {Card.PauseNote}" : $"Paused since {Card.PausedAt!.Value.ToLocalTime():MMM d, HH:mm}.";

    /// <summary>True when the session can be taken off the board: anything but a session at work.</summary>
    public bool CanArchive => !Card.IsArchived && Card.Status != SessionStatus.Working;

    /// <summary>True when the session has finished, its process too, and can be tidied up: its worktree removed, then archived.</summary>
    public bool CanTidyUp => !Card.IsArchived && Card.ProcessId <= 0 && Card.Status is SessionStatus.ReadyToArchive or SessionStatus.ReadyToReview
        && Card.Folder.Replace('\\', '/').Contains("/.claude/worktrees/", StringComparison.Ordinal);

    /// <summary>True when the session is archived and can be put back.</summary>
    public bool CanRestore => Card.IsArchived;

    public bool HasMessages => !Messages.IsEmpty;

    /// <summary>The conversation, oldest turn first: prompts, replies, and the tool calls folded into the turn they belong to.</summary>
    public ImmutableList<ChatTurn> Conversation => Board.Conversation.Build(Timeline, Messages, Card.Agent);

    /// <summary>True when there is a conversation to show.</summary>
    public bool HasConversation => !Timeline.IsEmpty || !Messages.IsEmpty;

    /// <summary>True while the agent is at work: it can be steered or stopped.</summary>
    public bool IsRunning => Card.Status == SessionStatus.Working;

    /// <summary>A note under the timeline when it doesn't go back to the start.</summary>
    public string PartialText => IsPartial ? "Earlier turns are not shown: this is a long session." : "";

    /// <summary>Details with no transcript behind them: only what the card already says.</summary>
    public static SessionDetails FromCard(SessionCard card) => new(card, [], []);
}
