namespace XtremeAgentDeck.Core.Board;

/// <summary>Where a session stands, which is also the board column it sits in.</summary>
public enum SessionStatus
{
    /// <summary>Stopped on something only you can answer: a question, a permission prompt, an approval.</summary>
    NeedsYou,

    /// <summary>The agent is working, or queued for a free slot.</summary>
    Working,

    /// <summary>The agent has finished and its work is waiting for a review.</summary>
    ReadyToReview,

    /// <summary>The work is finished.</summary>
    Done,
}
