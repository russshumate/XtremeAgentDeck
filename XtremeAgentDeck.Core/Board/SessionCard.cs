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
}
