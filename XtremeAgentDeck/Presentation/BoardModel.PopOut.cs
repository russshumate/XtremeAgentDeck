namespace XtremeAgentDeck.Presentation;

/// <summary>
/// Views popped out into windows of their own (desktop only): the board, the feed, the approvals inbox and a card's
/// details. A popped-out view reads this same model, so it stays live; the main window gives it up until its window
/// closes.
/// </summary>
public partial record BoardModel
{
    /// <summary>True in the hosted web demo: the board says its sessions are made up.</summary>
    public bool IsWebDemo => App.IsWebDemo;

    /// <summary>True where views can open in windows of their own: the desktop.</summary>
    public bool CanPopOut => PopOutRequests.IsSupported;

    public IState<bool> BoardPoppedOut => State<bool>.Value(this, () => false);

    public IState<bool> FeedPoppedOut => State<bool>.Value(this, () => false);

    public IState<bool> InboxPoppedOut => State<bool>.Value(this, () => false);

    public IState<bool> DetailsPoppedOut => State<bool>.Value(this, () => false);

    /// <summary>The feed's pop-out button: on the desktop, while the feed is in the main window.</summary>
    public IFeed<bool> ShowsFeedPopOut => FeedPoppedOut.Select(out_ => CanPopOut && !out_);

    /// <summary>The board's pop-out button.</summary>
    public IFeed<bool> ShowsBoardPopOut => BoardPoppedOut.Select(out_ => CanPopOut && !out_);

    /// <summary>A card's details beside the board: open, and not in a window of their own.</summary>
    public IFeed<bool> DetailsInPanel => Feed.Combine(IsDetailsOpen, DetailsPoppedOut).Select(x => x.Item1 && !x.Item2);

    /// <summary>The inbox beside the board: open, and not in a window of its own.</summary>
    public IFeed<bool> InboxInPanel => Feed.Combine(InboxOpen, InboxPoppedOut).Select(x => x.Item1 && !x.Item2);

    /// <summary>In the details' own window, when no card is open.</summary>
    public IFeed<bool> NoDetailsToShow => IsDetailsOpen.Select(open => !open);

    /// <summary>Pops a view out into a window of its own; the window is made by the page.</summary>
    public async ValueTask PopOut(string view, CancellationToken ct)
    {
        if (!CanPopOut || StateOf(view) is not { } popped)
        {
            return;
        }

        await popped.UpdateAsync(_ => true, ct);
        if (view == "inbox")
        {
            await InboxOpen.UpdateAsync(_ => false, ct);
        }

        if (view == "dashboard")
        {
            await DashboardOpen.UpdateAsync(_ => false, ct);
        }

        PopOutRequests.Ask(view);
    }

    /// <summary>Its window closed: the view is back in the main window.</summary>
    public async ValueTask PopIn(string view, CancellationToken ct)
    {
        if (StateOf(view) is { } popped)
        {
            await popped.UpdateAsync(_ => false, ct);
        }
    }

    private IState<bool>? StateOf(string view) => view switch
    {
        "board" => BoardPoppedOut,
        "feed" => FeedPoppedOut,
        "inbox" => InboxPoppedOut,
        "details" => DetailsPoppedOut,
        "dashboard" => DashboardPoppedOut,
        _ => null,
    };
}
