namespace XtremeAgentDeck.Core.Board;

/// <summary>Where a session stands, which is also the board column it sits in.</summary>
public enum SessionStatus
{
    /// <summary>Stopped on something only you can answer: a question, a permission prompt, an approval.</summary>
    NeedsYou,

    /// <summary>The agent is working, or queued for a free slot.</summary>
    Working,

    /// <summary>On hold by your choice: waiting on something outside the agent, such as an answer to an email.</summary>
    Paused,

    /// <summary>The agent has finished and its work is waiting for a review: unmerged commits, uncommitted changes or an open ticket.</summary>
    ReadyToReview,

    /// <summary>Nothing is left to do: the work shipped (its branch was merged), or the session left nothing behind.</summary>
    ReadyToArchive,
}

/// <summary>What a session in <see cref="SessionStatus.NeedsYou"/> is waiting for.</summary>
public enum WaitKind
{
    /// <summary>Not waiting for you.</summary>
    None,

    /// <summary>Stopped at a permission prompt: it wants to run a tool and needs your yes.</summary>
    Permission,

    /// <summary>Asked you a question and can't go on without the answer.</summary>
    Question,

    /// <summary>Finished its turn; the next step is yours when you're ready.</summary>
    TurnEnded,
}

/// <summary>What a card in Working waits for that isn't you.</summary>
public enum WaitingFor
{
    /// <summary>Nothing: it runs, or it isn't in Working.</summary>
    Nothing,

    /// <summary>The work hasn't started: as many agents run as the limit allows.</summary>
    FreeSlot,

    /// <summary>Its build or test run waits for another to end.</summary>
    BuildSlot,
}

/// <summary>
/// Why a card in Needs you needs you, so you can pick what to answer first. Known only from what the session says
/// (its wait, its report line, a summary waiting for a go-ahead); when that isn't clear, it is "Your turn".
/// </summary>
public enum NeedReason
{
    None,
    Permission,
    Question,
    ReadyToShip,
    Decision,
    Review,
    Discuss,
    Fyi,
    Blocked,
    YourTurn,
}
