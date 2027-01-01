namespace XtremeAgentDeck.Core.Board;

/// <summary>One agent session, as a card on the board.</summary>
/// <param name="Id">A stable identifier for the session.</param>
/// <param name="Title">The task the agent is working on.</param>
/// <param name="Project">The project or repository the session belongs to.</param>
/// <param name="Branch">The branch the session works in.</param>
/// <param name="Agent">The agent tool running the session.</param>
/// <param name="Status">The column the card sits in.</param>
/// <param name="Detail">One line on what the session is doing or waiting for.</param>
/// <param name="LastActivity">When the session last did something.</param>
public sealed record SessionCard(
    string Id,
    string Title,
    string Project,
    string Branch,
    string Agent,
    SessionStatus Status,
    string Detail,
    DateTimeOffset LastActivity)
{
    /// <summary>How long ago the session last did something, as short text ("4m", "2h", "3d").</summary>
    public string AgeText { get; init; } = "";

    /// <summary>The folder the session works in, when known.</summary>
    public string Folder { get; init; } = "";

    /// <summary>The agent's process while it runs; 0 when it isn't running (or isn't known).</summary>
    public int ProcessId { get; init; }

    /// <summary>The first thing you asked the session, when known.</summary>
    public string FirstPrompt { get; init; } = "";

    /// <summary>The link back to the ticket or email the session was started from, if it was.</summary>
    public Uri? SourceLink => WorkLink.SourceIn(FirstPrompt);

    /// <summary>True when the session was started from a ticket or email.</summary>
    public bool HasSource => SourceLink is not null;

    /// <summary>A short name for the source, such as its ticket key.</summary>
    public string SourceText => WorkLink.NameOf(SourceLink);

    /// <summary>The tickets the session works on, with where each stands; filled in on the board from the feed.</summary>
    public TicketList Tickets { get; init; } = TicketList.Empty;

    /// <summary>
    /// The tickets made from the session (Create ticket), kept by the host: the card shows them like the tickets it
    /// finds in its branch or first prompt.
    /// </summary>
    public TicketList LinkedTickets { get; init; } = TicketList.Empty;

    /// <summary>True when the card shows its tickets.</summary>
    public bool HasTickets => !Tickets.IsEmpty;

    /// <summary>True when the card links to its source but that isn't a ticket it can show (an email, a page).</summary>
    public bool ShowsSourceOnly => HasSource && !HasTickets;

    /// <summary>Where the session was started, as the agent tool records it, such as "claude-desktop" or "cli".</summary>
    public string Origin { get; init; } = "";

    /// <summary>
    /// Claude Desktop's own id for the session ("local_…") while Claude Desktop has it open; blank otherwise. It is
    /// how the board shows that session in Claude Desktop.
    /// </summary>
    public string DesktopSessionId { get; init; } = "";

    /// <summary>
    /// What Claude Desktop keeps about the session, open or not: its id, its name in the sidebar, and whether it is
    /// archived there. Null for a session Claude Desktop doesn't know.
    /// </summary>
    public Sessions.ClaudeCode.DesktopRecord? Desktop { get; init; }

    /// <summary>True when the session is archived in Claude Desktop.</summary>
    public bool IsArchivedInDesktop => Desktop?.IsArchived == true;

    /// <summary>
    /// What the board waits for Claude Desktop to do about the session, in words: "Archiving in Claude Desktop…" or
    /// "Putting back in Claude Desktop…"; blank when they agree (<see cref="SessionArchive.Mark"/>).
    /// </summary>
    public string DesktopNote { get; init; } = "";

    /// <summary>True when the board waits for Claude Desktop to catch up with an archive or a put back.</summary>
    public bool HasDesktopNote => DesktopNote.Length > 0;

    /// <summary>
    /// What the host says about the session's request to Claude Desktop, when it has one: "Archiving in Claude Desktop…",
    /// "Not archived in Claude Desktop: no helper is running.", or why Claude Desktop refused. Blank otherwise.
    /// </summary>
    public string DesktopAsk { get; init; } = "";

    /// <summary>The mark next to an archived card: "Archiving…" while the helper archives it in Claude Desktop, else "Archived".</summary>
    public string ArchivedText => IsArchived && DesktopNote == Sessions.ClaudeCode.DesktopRequests.ArchivingNote ? "Archiving\u2026" : "Archived";

    /// <summary>
    /// The agent tool's app that has this session selected now, the one you are looking at there ("Claude Desktop");
    /// blank otherwise. One card at most has it (see <see cref="OpenInApp"/>).
    /// </summary>
    public string OpenIn { get; init; } = "";

    /// <summary>True when the card is the session you have open in its agent tool's app.</summary>
    public bool IsOpenInApp => OpenIn.Length > 0;

    /// <summary>The mark in words: "Open in Claude Desktop"; blank when it isn't.</summary>
    public string OpenInText => IsOpenInApp ? "Open in " + OpenIn : "";

    /// <summary>
    /// Whether a reply from the deck can reach the session now, as the host sees it (see <see cref="ReplyReach"/>). Only
    /// then do its notifications offer quick replies.
    /// </summary>
    public ReplyReach Reach { get; init; }

    /// <summary>True when a reply from the deck can reach the session now.</summary>
    public bool CanTakeReply => Reach != ReplyReach.None;

    /// <summary>
    /// True when the session belongs to Claude Desktop: it was started there, or Claude Desktop has it open. A reply never
    /// picks such a session up in a terminal.
    /// </summary>
    public bool BelongsToDesktop => DesktopSessionId.Length > 0 || Origin == DesktopOrigin;

    /// <summary>What Claude Code records as the origin of a session started in Claude Desktop.</summary>
    public const string DesktopOrigin = "claude-desktop";

    /// <summary>
    /// True when the session can only be answered in Claude Desktop: it belongs there, and a reply from the deck can't
    /// reach it now.
    /// </summary>
    public bool AnswersInDesktopOnly => BelongsToDesktop && !CanTakeReply;

    /// <summary>
    /// The whole of what the session asks or last said, while it waits for you; blank otherwise. The card's
    /// <see cref="Detail"/> is one line of it.
    /// </summary>
    public string Question { get; init; } = "";

    /// <summary>The version of the agent tool that wrote the session, when it says ("2.1.358").</summary>
    public string ToolVersion { get; init; } = "";

    /// <summary>Why the session's files couldn't be read, when they couldn't; blank when they could.</summary>
    public string ReadProblem { get; init; } = "";

    /// <summary>True when the card shows that its session couldn't be read.</summary>
    public bool HasReadProblem => ReadProblem.Length > 0;

    /// <summary>The line the card shows when its session couldn't be read.</summary>
    public string ReadProblemText => HasReadProblem ? $"Couldn't read this session: {ReadProblem}." : "";

    /// <summary>When you last sent the session a prompt, when known; new work after a pause ends the pause.</summary>
    public DateTimeOffset? LastPromptAt { get; init; }

    /// <summary>When you paused the session; null when it isn't paused.</summary>
    public DateTimeOffset? PausedAt { get; init; }

    /// <summary>What a paused session waits for, in your words.</summary>
    public string PauseNote { get; init; } = "";

    /// <summary>How long it has been paused, as text ("Paused for 2h"); blank when it isn't paused.</summary>
    public string PausedForText { get; init; } = "";

    /// <summary>True when you put the session on hold.</summary>
    public bool IsPaused => PausedAt is not null;

    /// <summary>True when the paused card says what it waits for.</summary>
    public bool HasPauseNote => IsPaused && PauseNote.Length > 0;

    /// <summary>The name of the card's column, such as "Ready to review".</summary>
    public string StatusTitle => BoardBuilder.TitleOf(Status);

    /// <summary>How the session said it finished, when it ended with a report line ("Report: ready to ship").</summary>
    public WorkReport Report { get; init; }

    /// <summary>What the report adds: why it is blocked, what the findings are about.</summary>
    public string ReportNote { get; init; } = "";

    /// <summary>True when the card shows a report.</summary>
    public bool HasReport => Report != WorkReport.None;

    /// <summary>The report in words: "Ready to ship", "Findings to read", "Blocked: why".</summary>
    public string ReportText => WorkReports.TextOf(Report, ReportNote);

    /// <summary>How the work started when nobody started it by hand: "Started on its own from SHOP-41".</summary>
    public string Trigger { get; init; } = "";

    /// <summary>True when a trigger started the session.</summary>
    public bool HasTrigger => Trigger.Length > 0;

    /// <summary>What went wrong setting up the session's worktree, such as a setup step that failed; blank when nothing did.</summary>
    public string Setup { get; init; } = "";

    /// <summary>True when setting up the worktree went wrong.</summary>
    public bool HasSetupProblem => Setup.Length > 0;

    /// <summary>What the session waits for that isn't you: a free agent slot, or a turn for its build.</summary>
    public WaitingFor Waiting { get; init; }

    /// <summary>
    /// What the session runs in the background while its agent waits for it, such as "tests"; blank when nothing does.
    /// Such a session is at work: its agent picks up again by itself when that work reports back.
    /// </summary>
    public string Background { get; init; } = "";

    /// <summary>True when the session's agent waits for its own background work, not for you.</summary>
    public bool IsInBackground => Status == SessionStatus.Working && Background.Length > 0;

    /// <summary>True when the work hasn't started yet: it waits for a free agent slot.</summary>
    public bool IsQueued => Waiting == WaitingFor.FreeSlot;

    /// <summary>True when the card waits for a free slot or a build slot.</summary>
    public bool IsWaitingForSlot => Waiting != WaitingFor.Nothing;

    /// <summary>The words for it: "Waiting for a free slot", "Waiting for a build slot".</summary>
    public string WaitingText => Waiting switch
    {
        WaitingFor.FreeSlot => "Waiting for a free slot",
        WaitingFor.BuildSlot => "Waiting for a build slot",
        _ => "",
    };

    /// <summary>
    /// True when the session is on the Shelf: one of the long-lasting kind, kept off the board. It takes a slot in the
    /// Long pool, not the pool it started in.
    /// </summary>
    public bool IsShelved { get; init; }

    /// <summary>
    /// The pool the session's folder name puts it in: a built-in name such as <c>auto-3</c>, or one of the Limits' folder
    /// patterns (<see cref="FolderPools.Mark"/>); null when none matches. The Shelf and the Autopilot's own trigger come
    /// first (<see cref="AgentSlots.PoolOf"/>).
    /// </summary>
    public SlotPool? FolderPool { get; init; }

    /// <summary>
    /// The slot of <see cref="FolderPool"/> its folder's built-in name asks for: 3 for a worktree named <c>auto-3</c>;
    /// 0 when the name carries no number (<see cref="FolderPools.Mark"/>).
    /// </summary>
    public int FolderSlot { get; init; }

    /// <summary>
    /// The numbered slot the session's folder is, by its name: "start-2", "auto-3", "long-1"; blank when its folder isn't
    /// one (<see cref="FolderPools.Numbered"/>).
    /// </summary>
    public string FolderSlotName => SlotNames.FolderName(FolderPool, FolderSlot);

    /// <summary>True when the session works in a numbered slot's folder, so the card shows its tag.</summary>
    public bool HasFolderSlot => FolderSlotName.Length > 0;

    /// <summary>The colour key of the slot tag: the pool its folder's name says ("Start", "Long", "Auto").</summary>
    public string FolderSlotKind => HasFolderSlot ? FolderPool!.Value.ToString() : NoSlot;

    /// <summary>The slot tag's tooltip and spoken name: "Works in slot start-2 (the start-2 folder)".</summary>
    public string FolderSlotTip => HasFolderSlot ? $"Works in slot {FolderSlotName} (the {FolderSlotName} folder)" : "";

    /// <summary>The pool of agent slots the session counts against: Start, Long or Auto (see <see cref="AgentSlots.PoolOf"/>).</summary>
    public SlotPool Pool => AgentSlots.PoolOf(this);

    /// <summary>The agent slot the session holds in its pool, from 1; 0 when it holds none (see <see cref="AgentSlots"/>).</summary>
    public int Slot { get; init; }

    /// <summary>How many slots its pool has, when the card shows its slot or that it runs over the limit; 0 otherwise.</summary>
    public int SlotMax { get; init; }

    /// <summary>True when the session holds a slot beyond its pool's size: more run than you allow.</summary>
    public bool IsOverLimit { get; init; }

    /// <summary>True when the card shows its slot, or that it runs over the limit.</summary>
    public bool ShowsSlot => Slot > 0 || IsOverLimit;

    /// <summary>
    /// The slot as the card shows it: "Auto 2 of 10", "Start 1 of 16 · waiting" for a numbered folder's session that
    /// holds its slot while it isn't at work, or "Over the limit" (its spoken name says which pool).
    /// </summary>
    public string SlotText => Slot > 0 ? $"{Pool} {Slot} of {SlotMax}{HeldSuffix(" · ")}" : IsOverLimit ? "Over the limit" : "";

    private string HeldSuffix(string separator) => AgentSlots.HeldWord(this) is { Length: > 0 } word ? separator + word : "";

    /// <summary>
    /// The colour key of the card's edge: its pool ("Start", "Long", "Auto") while it holds a slot or runs over its
    /// pool's limit, "None" when it holds none.
    /// </summary>
    public string SlotKind => ShowsSlot ? Pool.ToString() : NoSlot;

    /// <summary>The <see cref="SlotKind"/> of a card that holds no slot.</summary>
    public const string NoSlot = "None";

    /// <summary>The slot as a screen reader says it: "Auto slot 2 of 10", or "over the Auto limit".</summary>
    public string SlotSpoken => Slot > 0 ? $"{Pool} slot {Slot} of {SlotMax}{HeldSuffix(", held, ")}" : IsOverLimit ? $"over the {Pool} limit" : "";

    /// <summary>True when the session read and summarized new work, and waits for your go-ahead to start on it.</summary>
    public bool AwaitsGoAhead { get; init; }

    /// <summary>How far the work came after the session: pull request, checks, review, merge, deployment, ticket.</summary>
    public Automation.WorkProgress? Progress { get; init; }

    /// <summary>True when the card shows how far its work came.</summary>
    public bool HasProgress => Progress is { Steps.Count: > 0 };

    /// <summary>The steps in one line: "PR #12 · checks passed · approved · merged".</summary>
    public string ProgressText => Progress?.Text ?? "";

    /// <summary>True when something went wrong on the way (checks failed, changes asked).</summary>
    public bool ProgressNeedsAttention => Progress?.NeedsAttention == true;

    /// <summary>What the session cost so far, in US dollars, estimated at API prices from what the agent tool records.</summary>
    public decimal Cost { get; init; }

    /// <summary>True when the card shows a cost.</summary>
    public bool HasCost => Cost > 0;

    /// <summary>The cost as the card shows it: "$1.24".</summary>
    public string CostText => HasCost ? Money(Cost) : "";

    /// <summary>US dollars, two decimals, the same everywhere.</summary>
    public static string Money(decimal amount) => "$" + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What a card in Needs you is waiting for.</summary>
    public WaitKind Wait { get; init; }

    /// <summary>
    /// True when the session's last words only ask whether to archive it ("Archive this session?"). Such a card is in
    /// Ready to archive once its work has shipped; while the work hasn't, the question is yours and it stays in Needs you.
    /// </summary>
    public bool AsksToArchive { get; init; }

    /// <summary>
    /// The card for work found not to have shipped, saying why: back to Needs you with its question when it
    /// <see cref="AsksToArchive"/>, else in Ready to review.
    /// </summary>
    public SessionCard NotShipped(string why)
    {
        var detail = Detail.Length > 0 ? $"{why} · {Detail}" : why;
        return AsksToArchive
            ? this with { Status = SessionStatus.NeedsYou, Wait = WaitKind.Question, Detail = detail }
            : this with { Status = SessionStatus.ReadyToReview, Detail = detail };
    }

    /// <summary>True when the card was taken off the board (it shows only while archived cards are shown).</summary>
    public bool IsArchived { get; init; }

    /// <summary>True when the card offers Archive on its face: its work is done and it is still on the board.</summary>
    public bool OffersArchive => Status == SessionStatus.ReadyToArchive && !IsArchived;

    /// <summary>The card's opacity: archived cards are dimmed.</summary>
    public double Opacity => IsArchived ? 0.6 : 1.0;

    /// <summary>True when the agent is blocked on you: a permission prompt or a question.</summary>
    public bool IsUrgent => Wait is WaitKind.Permission or WaitKind.Question;

    /// <summary>True when the card shows what it is waiting for.</summary>
    public bool HasWait => Wait != WaitKind.None;

    /// <summary>True when the agent only finished its turn: it waits for you, but nothing is blocked.</summary>
    public bool IsTurnEnded => Wait == WaitKind.TurnEnded;

    /// <summary>
    /// Why the card needs you: a permission or a question, or, when its turn ended, what its report line or its summary
    /// says (ready to ship, a decision, a review, a talk, something to know, blocked). "Your turn" when nothing more is
    /// known: the card never guesses.
    /// </summary>
    public NeedReason Reason => Wait switch
    {
        WaitKind.Permission => NeedReason.Permission,
        WaitKind.Question => NeedReason.Question,
        WaitKind.TurnEnded when AwaitsGoAhead => NeedReason.Decision,
        WaitKind.TurnEnded => Report switch
        {
            WorkReport.ReadyToShip => NeedReason.ReadyToShip,
            WorkReport.Decision => NeedReason.Decision,
            WorkReport.Review or WorkReport.Findings => NeedReason.Review,
            WorkReport.Discuss => NeedReason.Discuss,
            WorkReport.Fyi => NeedReason.Fyi,
            WorkReport.Blocked => NeedReason.Blocked,
            _ => NeedReason.YourTurn,
        },
        _ => NeedReason.None,
    };

    /// <summary>A Segoe Fluent glyph for why the card needs you.</summary>
    public string WaitGlyph => Reason switch
    {
        NeedReason.Permission => "\uE72E", // Lock
        NeedReason.Question => "\uE897",   // Help
        NeedReason.ReadyToShip => "\uE9D5", // Package
        NeedReason.Decision => "\uE8D9",   // Branch
        NeedReason.Review => "\uE7B3",     // View
        NeedReason.Discuss => "\uE8F2",    // Chat bubbles
        NeedReason.Fyi => "\uE946",        // Info
        NeedReason.Blocked => "\uE7BA",    // Warning
        NeedReason.YourTurn => "\uE8FB",   // Accept
        _ => "",
    };

    /// <summary>
    /// A short label for why the card needs you: "Permission", "Question", "Ready to ship", "Needs a decision", "Needs a
    /// review", "Wants to discuss", "For your information", "Blocked", or "Your turn".
    /// </summary>
    public string WaitText => Reason switch
    {
        NeedReason.Permission => "Permission",
        NeedReason.Question => "Question",
        NeedReason.ReadyToShip => "Ready to ship",
        NeedReason.Decision => "Needs a decision",
        NeedReason.Review => "Needs a review",
        NeedReason.Discuss => "Wants to discuss",
        NeedReason.Fyi => "For your information",
        NeedReason.Blocked => "Blocked",
        NeedReason.YourTurn => "Your turn",
        _ => "",
    };
}

/// <summary>Whether a reply from the deck can reach a session now.</summary>
public enum ReplyReach
{
    /// <summary>It can't: the session waits somewhere the deck can't type for you (or nothing is known).</summary>
    None = 0,

    /// <summary>It reaches the session where it runs: the deck's hooks hold it for an answer, or it gets it at its next stop.</summary>
    Delivers = 1,

    /// <summary>The session started in a terminal has ended: the reply picks it up again in a terminal.</summary>
    Resumes = 2,
}
