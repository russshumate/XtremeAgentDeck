using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

// The messages between the host (the engine on the desktop that runs the agents) and a companion (the
// app you look at, on that desktop or on another device). The host sends the board, first whole and then
// as small changes; the companion sends commands. Every message is one JSON object with a "t" for its type.

/// <summary>A session card as it travels: only what the card is, nothing the screen works out from it.</summary>
public sealed record CardData(
    string Id,
    string Title,
    string Project,
    string Branch,
    string Agent,
    SessionStatus Status,
    string Detail,
    DateTimeOffset LastActivity,
    string Folder = "",
    string FirstPrompt = "",
    WaitKind Wait = WaitKind.None,
    bool IsArchived = false,
    int ProcessId = 0,
    DateTimeOffset? LastPromptAt = null,
    string ToolVersion = "",
    string ReadProblem = "",
    string Origin = "",
    DateTimeOffset? PausedAt = null,
    string PauseNote = "",
    WorkReport Report = WorkReport.None,
    string ReportNote = "",
    string Trigger = "",
    bool AwaitsGoAhead = false,
    WaitingFor Waiting = WaitingFor.Nothing,
    decimal Cost = 0m,
    Automation.WorkProgress? Progress = null,
    string DesktopSessionId = "",
    ImmutableList<Feed.TicketRef>? LinkedTickets = null,
    string? Setup = null,
    bool AsksToArchive = false,
    string? OpenIn = null,
    ReplyReach Reach = ReplyReach.None,
    string? Question = null,
    string? Background = null,
    Sessions.ClaudeCode.DesktopRecord? Desktop = null,
    string? DesktopAsk = null)
{
    public static CardData From(SessionCard card) => new(
        card.Id, card.Title, card.Project, card.Branch, card.Agent, card.Status, card.Detail, card.LastActivity,
        card.Folder, card.FirstPrompt, card.Wait, card.IsArchived, card.ProcessId, card.LastPromptAt, card.ToolVersion, card.ReadProblem, card.Origin, card.PausedAt, card.PauseNote,
        card.Report, card.ReportNote, card.Trigger, card.AwaitsGoAhead, card.Waiting, card.Cost, card.Progress, card.DesktopSessionId,
        card.LinkedTickets.IsEmpty ? null : card.LinkedTickets.Items, card.Setup.Length > 0 ? card.Setup : null,
        card.AsksToArchive,
        // Only the one card open in an agent's app says so: the others leave it out of what travels.
        card.IsOpenInApp ? card.OpenIn : null,
        card.Reach,
        // The whole question travels only while the session waits for you.
        card.Question.Length > 0 && card.Status == SessionStatus.NeedsYou ? card.Question : null,
        card.IsInBackground ? card.Background : null,
        card.Desktop,
        card.DesktopAsk.Length > 0 ? card.DesktopAsk : null);

    public SessionCard ToCard() => new(Id, Title, Project, Branch, Agent, Status, Detail, LastActivity)
    {
        Folder = Folder,
        FirstPrompt = FirstPrompt,
        Wait = Wait,
        IsArchived = IsArchived,
        ProcessId = ProcessId,
        LastPromptAt = LastPromptAt,
        ToolVersion = ToolVersion ?? "",
        ReadProblem = ReadProblem ?? "",
        Origin = Origin ?? "",
        PausedAt = PausedAt,
        PauseNote = PauseNote,
        Report = Report,
        ReportNote = ReportNote ?? "",
        Trigger = Trigger ?? "",
        AwaitsGoAhead = AwaitsGoAhead,
        Waiting = Waiting,
        Cost = Cost,
        Progress = Progress,
        DesktopSessionId = DesktopSessionId ?? "",
        LinkedTickets = LinkedTickets is { IsEmpty: false } linked ? new TicketList(linked) : TicketList.Empty,
        Setup = Setup ?? "",
        AsksToArchive = AsksToArchive,
        OpenIn = OpenIn ?? "",
        Reach = Reach,
        Question = Question ?? "",
        Background = Background ?? "",
        Desktop = Desktop,
        DesktopAsk = DesktopAsk ?? "",
    };
}

/// <summary>A card's details as they travel.</summary>
public sealed record DetailsData(
    CardData Card,
    ImmutableList<TimelineEntry> Timeline,
    ImmutableList<SessionMessage> Messages,
    DateTimeOffset? StartedAt = null,
    bool IsPartial = false,
    Automation.ReviewData? Review = null)
{
    public static DetailsData From(SessionDetails details) =>
        new(CardData.From(details.Card), details.Timeline, details.Messages, details.StartedAt, details.IsPartial, details.Review);

    public SessionDetails ToDetails() => new(Card.ToCard(), Timeline, Messages) { StartedAt = StartedAt, IsPartial = IsPartial, Review = Review };
}

// ── Host to companion ────────────────────────────────────────────────────────────

/// <summary>Anything the host sends a companion.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(BoardSnapshot), "board")]
[JsonDerivedType(typeof(BoardDelta), "delta")]
[JsonDerivedType(typeof(DetailsReply), "details")]
[JsonDerivedType(typeof(CommandReply), "done")]
[JsonDerivedType(typeof(ApprovalsUpdate), "approvals")]
[JsonDerivedType(typeof(HostNotice), "notice")]
[JsonDerivedType(typeof(Welcome), "welcome")]
[JsonDerivedType(typeof(HostStatus), "status")]
[JsonDerivedType(typeof(AutopilotUpdate), "autopilot")]
[JsonDerivedType(typeof(HistoryReply), "history")]
public abstract record HostMessage;

/// <summary>A board update: either the whole board or the changes since a version the companion has.</summary>
public abstract record BoardUpdate(long Version) : HostMessage;

/// <summary>The whole board, at a version.</summary>
public sealed record BoardSnapshot(long Version, ImmutableList<CardData> Cards) : BoardUpdate(Version);

/// <summary>What changed from one version of the board to the next: cards added or changed, and cards gone.</summary>
public sealed record BoardDelta(long FromVersion, long Version, ImmutableList<CardData> Changed, ImmutableList<string> Removed)
    : BoardUpdate(Version)
{
    public bool IsEmpty => Changed.IsEmpty && Removed.IsEmpty;
}

/// <summary>The answer to a <see cref="DetailsRequest"/>; no details when the session is gone.</summary>
public sealed record DetailsReply(int RequestId, DetailsData? Details) : HostMessage;

/// <summary>The answer to a <see cref="HistoryRequest"/>: the daily history from the day asked; none when the host keeps none.</summary>
public sealed record HistoryReply(int RequestId, Dashboard.DailyHistory? History) : HostMessage;

/// <summary>How a command went.</summary>
public sealed record CommandReply(int RequestId, CommandResult Result) : HostMessage;

/// <summary>Every decision waiting for you, most urgent first. Sent whole: the list is short.</summary>
public sealed record ApprovalsUpdate(ImmutableList<Approval> Approvals) : HostMessage;

/// <summary>How the host stands: whether it is in Away mode, and whether it can pass answers and approvals to its agents.</summary>
/// <param name="Away">True while sessions that stop wait for an answer from a companion instead of the desktop.</param>
/// <param name="CanAnswer">True when the host can pass replies and approvals to its agents (their hooks are in place).</param>
public sealed record HostStatus(bool Away, bool CanAnswer) : HostMessage;

/// <summary>The host working on its own: trigger rules and where they stand. Sent whole: it is small.</summary>
public sealed record AutopilotUpdate(Automation.AutopilotState State) : HostMessage;

/// <summary>The host's answer to <see cref="Introduce"/>: the connection is open.</summary>
/// <param name="HostName">The host's name, to show on the companion.</param>
/// <param name="DeviceId">The id the host knows this device by.</param>
public sealed record Welcome(string HostName, string DeviceId) : HostMessage
{
    /// <summary>The run of the host that answers (<see cref="HostEngine.RunId"/>); blank from a host that doesn't say.</summary>
    public string Run { get; init; } = "";

    /// <summary>The <see cref="ProtocolVersion"/> the host speaks; 0 when it doesn't say.</summary>
    public int Protocol { get; init; }

    /// <summary>True when the device may only look: its owner shared a read-only view.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The scope its owner shared with it; blank for every session.</summary>
    public string SharedScope { get; init; } = "";
}

/// <summary>Something the companion should show once: the device was revoked, the host is stopping.</summary>
public sealed record HostNotice(string Kind, string Text) : HostMessage
{
    public const string Revoked = "revoked";
    public const string Notify = "notify";
}

// ── Companion to host ────────────────────────────────────────────────────────────

/// <summary>Anything a companion sends the host.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(Subscribe), "watch")]
[JsonDerivedType(typeof(DetailsRequest), "details?")]
[JsonDerivedType(typeof(HistoryRequest), "history?")]
[JsonDerivedType(typeof(CommandRequest), "do")]
[JsonDerivedType(typeof(Introduce), "hello")]
[JsonDerivedType(typeof(QuitHub), "quit")]
public abstract record CompanionMessage;

/// <summary>The first message on every connection: what the device calls itself. While pairing, the name it is paired under.</summary>
public sealed record Introduce(string Name, string Platform) : CompanionMessage
{
    /// <summary>The <see cref="ProtocolVersion"/> the companion speaks; 0 when it doesn't say.</summary>
    public int Protocol { get; init; }
}

/// <summary>Start sending the board: the changes since <paramref name="SinceVersion"/> if the host still has them, else the whole board.</summary>
public sealed record Subscribe(long SinceVersion) : CompanionMessage;

/// <summary>Asks for one session's details.</summary>
public sealed record DetailsRequest(int RequestId, string SessionId) : CompanionMessage;

/// <summary>Asks for the daily history: what was open on <paramref name="From"/>, and everything since.</summary>
public sealed record HistoryRequest(int RequestId, DateTimeOffset From) : CompanionMessage;

/// <summary>Asks the host to do something.</summary>
public sealed record CommandRequest(int RequestId, HostCommand Command) : CompanionMessage;

// ── Commands ──────────────────────────────────────────────────────────────────────

/// <summary>Something a companion asks the host to do. Every one is logged.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(ReplyCommand), "reply")]
[JsonDerivedType(typeof(SteerCommand), "steer")]
[JsonDerivedType(typeof(InterruptCommand), "interrupt")]
[JsonDerivedType(typeof(StartCommand), "start")]
[JsonDerivedType(typeof(DecideCommand), "decide")]
[JsonDerivedType(typeof(StopAllCommand), "stop-all")]
[JsonDerivedType(typeof(AwayCommand), "away")]
[JsonDerivedType(typeof(PauseCommand), "pause")]
[JsonDerivedType(typeof(ResumeCommand), "resume")]
[JsonDerivedType(typeof(SaveTriggersCommand), "save-triggers")]
[JsonDerivedType(typeof(GoAheadCommand), "go-ahead")]
[JsonDerivedType(typeof(SaveLimitsCommand), "save-limits")]
[JsonDerivedType(typeof(SaveGuardrailsCommand), "save-guardrails")]
[JsonDerivedType(typeof(ResumeTriggersCommand), "resume-triggers")]
[JsonDerivedType(typeof(ReviewCommand), "review")]
[JsonDerivedType(typeof(ScanWorktreesCommand), "scan-worktrees")]
[JsonDerivedType(typeof(CleanWorktreesCommand), "clean-worktrees")]
[JsonDerivedType(typeof(TidyUpCommand), "tidy-up")]
[JsonDerivedType(typeof(SaveHousekeepingCommand), "save-housekeeping")]
[JsonDerivedType(typeof(CreateTicketCommand), "create-ticket")]
[JsonDerivedType(typeof(NewTicketCommand), "new-ticket")]
public abstract record HostCommand
{
    /// <summary>The session it acts on, if one.</summary>
    [JsonIgnore]
    public virtual string? SessionId => null;

    /// <summary>A few words on what it does, for the audit log.</summary>
    [JsonIgnore]
    public abstract string Summary { get; }
}

/// <summary>Answers a session that is waiting for you: its question, or its finished turn.</summary>
/// <param name="ForProcess">
/// Set when the reply answers a notification: the session's process when the notification came (0 for none). The host
/// then sends it only while the session still waits for an answer the reply can reach, from that same process, so an
/// old notification sends nothing.
/// </param>
public sealed record ReplyCommand(string Session, string Text, int? ForProcess = null) : HostCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Replied";
}

/// <summary>Redirects a running session: the agent gets the text at its next step.</summary>
public sealed record SteerCommand(string Session, string Text) : HostCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Steered";
}

/// <summary>Stops one running session.</summary>
public sealed record InterruptCommand(string Session) : HostCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Interrupted";
}

/// <summary>Starts a new session on a task, in a branch and worktree of its own.</summary>
public sealed record StartCommand(string Repository, string Task, string? Branch = null) : HostCommand
{
    public override string Summary => "Started a session";
}

/// <summary>Approves or denies a waiting decision.</summary>
public sealed record DecideCommand(string ApprovalId, bool Allow, string? Message = null) : HostCommand
{
    public override string Summary => Allow ? "Approved" : "Denied";
}

/// <summary>The kill switch: stops every running agent.</summary>
public sealed record StopAllCommand : HostCommand
{
    public override string Summary => "Stopped every agent";
}

/// <summary>Turns Away mode on or off: while on, a session that stops waits for your answer from a companion.</summary>
public sealed record AwayCommand(bool On) : HostCommand
{
    public override string Summary => On ? "Turned Away mode on" : "Turned Away mode off";
}

/// <summary>Puts a session on hold, with an optional note on what it waits for. The host keeps the list for every device.</summary>
public sealed record PauseCommand(string Session, string? Note = null) : HostCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Paused";
}

/// <summary>Takes a session off hold: it goes back to the column its state says.</summary>
public sealed record ResumeCommand(string Session) : HostCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Resumed";
}

/// <summary>
/// Makes a ticket from a session, and ties it to the session's card. The host files it with its own ticket source,
/// where the token stays.
/// </summary>
public sealed record CreateTicketCommand(string Session, TicketDraft Draft) : HostCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Created a ticket";
}

/// <summary>
/// Files a new ticket from the Feed, with no session behind it. With <paramref name="StartAgent"/> the host then starts
/// work on it at once, the way Start work on a feed item does: a branch and worktree of its own in
/// <paramref name="Repository"/>, a Start slot (or a wait for one), and the ticket moved to In Progress. It also gets
/// the auto-start label set in the Autopilot's settings, when one is set.
/// </summary>
public sealed record NewTicketCommand(TicketDraft Draft, bool StartAgent = false, string Repository = "") : HostCommand
{
    public override string Summary => StartAgent ? "Created a ticket and started work on it" : "Created a ticket";
}

/// <summary>A command for the host's autopilot: triggers, limits, guardrails and the work it follows.</summary>
public abstract record AutomationCommand : HostCommand;

/// <summary>Turns triggers on or off and saves their rules, on the host.</summary>
public sealed record SaveTriggersCommand(Automation.TriggerSettings Triggers) : AutomationCommand
{
    public override string Summary => Triggers.IsOn ? "Saved the trigger rules (on)" : "Saved the trigger rules (off)";
}

/// <summary>Your go-ahead for work that was summarized first: the agent carries on with the step it suggested.</summary>
public sealed record GoAheadCommand(string Session) : AutomationCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Gave the go-ahead";
}

/// <summary>Saves how many agents, and how many heavy builds and test runs, may run at once.</summary>
public sealed record SaveLimitsCommand(Automation.LimitSettings Limits) : AutomationCommand
{
    public override string Summary => "Saved the limits";
}

/// <summary>Saves the actions an agent never takes without you.</summary>
public sealed record SaveGuardrailsCommand(Automation.GuardrailSettings Guardrails) : AutomationCommand
{
    public override string Summary => "Saved the guardrails";
}

/// <summary>Resumes triggers after the kill switch paused them.</summary>
public sealed record ResumeTriggersCommand : AutomationCommand
{
    public override string Summary => "Resumed triggers";
}

/// <summary>Your review of a finished session: approve and merge its pull request, or send it back with a comment.</summary>
public sealed record ReviewCommand(string Session, bool Approve, string? Comment = null) : AutomationCommand
{
    public override string? SessionId => Session;
    public override string Summary => Approve ? "Approved and merged" : "Sent back";
}

/// <summary>Looks at the worktrees made for sessions, the free disk space and the agents running.</summary>
public sealed record ScanWorktreesCommand : AutomationCommand
{
    public override string Summary => "Looked at the worktrees";
}

/// <summary>Removes the worktrees given, those that may go: merged or archived, with nothing uncommitted.</summary>
public sealed record CleanWorktreesCommand(ImmutableList<string> Paths) : AutomationCommand
{
    public override string Summary => $"Cleaned up {Paths.Count} worktree{(Paths.Count == 1 ? "" : "s")}";
}

/// <summary>Tidies up a finished card: removes its worktree, so it can be archived; nothing when it holds unfinished work.</summary>
public sealed record TidyUpCommand(string Session) : AutomationCommand
{
    public override string? SessionId => Session;
    public override string Summary => "Tidied up";
}

/// <summary>Saves the disk space warning and the clean-up rule.</summary>
public sealed record SaveHousekeepingCommand(Automation.HousekeepingSettings Settings) : AutomationCommand
{
    public override string Summary => "Saved the housekeeping";
}

/// <summary>How a command went, in one line for the person who sent it.</summary>
/// <param name="Key">What the command made, when it made something with a key, such as a ticket.</param>
/// <param name="Url">A link to it.</param>
public sealed record CommandResult(bool Succeeded, string Message, string Key = "", string Url = "")
{
    public static CommandResult Ok(string message) => new(true, message);

    public static CommandResult Failed(string message) => new(false, message);
}

// ── Approvals ─────────────────────────────────────────────────────────────────────

/// <summary>How urgent a waiting decision is.</summary>
public enum Urgency
{
    Low,
    Normal,
    High,
}

/// <summary>A stop only you can decide: a permission prompt, or a step an agent may not take on its own.</summary>
/// <param name="Id">The decision's own id.</param>
/// <param name="SessionId">The session that is waiting.</param>
/// <param name="Project">The session's project.</param>
/// <param name="Title">The session's task.</param>
/// <param name="Tool">The tool the agent wants to run, such as Bash or Edit.</param>
/// <param name="Request">What it wants to do with it: the command, the file.</param>
/// <param name="Context">The agent's last words before it stopped, for context.</param>
/// <param name="AskedAt">When it started waiting.</param>
/// <param name="Urgency">How urgent it is.</param>
public sealed record Approval(
    string Id,
    string SessionId,
    string Project,
    string Title,
    string Tool,
    string Request,
    string Context,
    DateTimeOffset AskedAt,
    Urgency Urgency)
{
    /// <summary>The action it is, when it is one an agent never takes without you ("Push"); blank for a plain prompt.</summary>
    public string Guard { get; init; } = "";

    /// <summary>True when it is an action an agent never takes without you.</summary>
    public bool IsGuarded => Guard.Length > 0;

    /// <summary>"Never without you: push", for the inbox.</summary>
    public string GuardText => IsGuarded ? $"Never without you: {Guard.ToLowerInvariant()}" : "";

    /// <summary>"Bash: dotnet test", for the line under the session's title.</summary>
    public string Headline => Request.Length > 0 ? $"{Tool}: {Request}" : Tool;

    public string AskedText => AskedAt.ToLocalTime().ToString("HH:mm");

    public bool IsHigh => Urgency == Urgency.High;
}

/// <summary>How messages are written as JSON. Generated ahead of time, so it works where reflection is trimmed away.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(HostMessage))]
[JsonSerializable(typeof(CompanionMessage))]
[JsonSerializable(typeof(HostCommand))]
[JsonSerializable(typeof(Dashboard.DailyHistory))]
public sealed partial class ProtocolJson : JsonSerializerContext;

/// <summary>Asks the Hub to close. Heard only at its local door: from any other device it does nothing.</summary>
public sealed record QuitHub : CompanionMessage;

/// <summary>The version of these messages. Raise it when a Hub and a Deck from before the change can't work together.</summary>
public static class ProtocolVersion
{
    public const int Current = 1;
}

/// <summary>Writes and reads protocol messages.</summary>
public static class ProtocolCodec
{
    public static byte[] Encode(HostMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Default.HostMessage);

    public static byte[] Encode(CompanionMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Default.CompanionMessage);

    public static HostMessage DecodeHost(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize(json, ProtocolJson.Default.HostMessage) ?? throw new JsonException("Empty message.");

    public static CompanionMessage DecodeCompanion(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize(json, ProtocolJson.Default.CompanionMessage) ?? throw new JsonException("Empty message.");
}
