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

    /// <summary>The first thing you asked the session, when known.</summary>
    public string FirstPrompt { get; init; } = "";

    /// <summary>The link back to the ticket or email the session was started from, if it was.</summary>
    public Uri? SourceLink => WorkLink.SourceIn(FirstPrompt);

    /// <summary>True when the session was started from a ticket or email.</summary>
    public bool HasSource => SourceLink is not null;

    /// <summary>A short name for the source, such as its ticket key.</summary>
    public string SourceText => WorkLink.NameOf(SourceLink);

    /// <summary>What a card in Needs you is waiting for.</summary>
    public WaitKind Wait { get; init; }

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

    /// <summary>A Segoe Fluent glyph for what the card waits for.</summary>
    public string WaitGlyph => Wait switch
    {
        WaitKind.Permission => "\uE72E", // Lock
        WaitKind.Question => "\uE897",   // Help
        WaitKind.TurnEnded => "\uE8FB",  // Accept
        _ => "",
    };

    /// <summary>A short label for what the card waits for: "Permission", "Question" or "Your turn".</summary>
    public string WaitText => Wait switch
    {
        WaitKind.Permission => "Permission",
        WaitKind.Question => "Question",
        WaitKind.TurnEnded => "Your turn",
        _ => "",
    };
}
