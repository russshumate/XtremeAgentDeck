using System.Runtime.CompilerServices;

namespace XtremeAgentDeck.Presentation;

/// <summary>
/// The board screen: every session as a card, in a lane for its project and a column that says
/// what it is waiting for.
/// </summary>
public partial record BoardModel(
    ISessionSource Source,
    IThemeService Theme,
    TimeProvider Time,
    IArchiveStore ArchiveStore,
    ISessionStarter Starter,
    IDispatcher Dispatcher,
    ScopeSelection Scopes,
    INavigator Navigator,
    FeedHub Hub,
    HostRuntime Runtime,
    CompanionConnection Companion,
    DeckNotifications Notices,
    ISessionOpener Opener,
    IFeedHiddenStore HiddenStore,
    IShelfStore ShelfStore,
    IFeedSeenStore SeenStore,
    ISettingsStore Settings,
    AppUpdater Updater,
    UpdateRestart Restart,
    RemoteAccess Remote)
{
    // ── Updates ─────────────────────────────────────────────────────────────────

    /// <summary>True when a new version is downloaded and waits for a restart.</summary>
    public IState<bool> UpdateReady => State.FromFeed(this, Feed.AsyncEnumerable(Updater.WatchAsync).Select(u => u.IsReady));

    /// <summary>Restarts into the new version; warns first when agents are at work on their own.</summary>
    public async ValueTask RestartToUpdate(CancellationToken ct)
    {
        var message = await Restart.ClickAsync();
        await StopAllMessage.UpdateAsync(_ => message, ct);
    }

    // ── Searching and filtering the feed ────────────────────────────────────────

    /// <summary>Which feed items you have seen here.</summary>
    public IState<FeedSeen> FeedSeenState => State.Async(this, async ct => await SeenStore.LoadAsync(ct));

    /// <summary>The source the feed shows; "All sources" for every one.</summary>
    public IState<string> FeedSourceName => State<string>.Value(this, () => FeedSourceChoice.AllName);

    /// <summary>True to show only what changed since you last saw it.</summary>
    public IState<bool> FeedUnreadOnly => State<bool>.Value(this, () => false);

    /// <summary>The waiting items, each marked unread or not.</summary>
    private IFeed<IImmutableList<FeedItem>> FeedMarked =>
        Feed.Combine(FeedWaiting, FeedSeenState).Select(x => (IImmutableList<FeedItem>)(x.Item2 is { } seen ? FeedSearch.MarkUnread(x.Item1, seen) : x.Item1.ToImmutableList()));

    /// <summary>The sources to filter by, with how many items each has, and the one chosen marked.</summary>
    public IListFeed<FeedSourceChoice> FeedSources => Feed.Combine(FeedMarked, FeedSourceName)
        .Select(x => (IImmutableList<FeedSourceChoice>)FeedSearch.Sources(x.Item1, x.Item2)).AsListFeed();

    /// <summary>The Unread only box: how many are unread.</summary>
    public IFeed<string> FeedUnreadText => FeedMarked.Select(i => $"Unread only ({i.Count(x => x.IsUnread)})");

    /// <summary>Shows only one source's items, or every source's.</summary>
    public async ValueTask PickFeedSource(string source, CancellationToken ct) => await FeedSourceName.UpdateAsync(_ => source, ct);

    /// <summary>Marks every item read.</summary>
    public async ValueTask MarkAllRead(CancellationToken ct)
    {
        var seen = FeedSeen.AllRead(Time.GetUtcNow());
        await FeedSeenState.UpdateAsync(_ => seen, ct);
        await SeenStore.SaveAsync(seen, ct);
    }

    private async ValueTask MarkSeen(FeedItem item, CancellationToken ct)
    {
        if (await FeedSeenState is { } seen)
        {
            var next = seen.MarkSeen(item);
            await FeedSeenState.UpdateAsync(_ => next, ct);
            await SeenStore.SaveAsync(next, ct);
        }
    }

    // ── The Shelf ───────────────────────────────────────────────────────────────

    /// <summary>The sessions on the Shelf, remembered between runs: off the board, still running, whatever they do.</summary>
    public IState<IImmutableDictionary<string, DateTimeOffset>> Shelf => State.Async(this, async ct => await ShelfStore.LoadAsync(ct));

    /// <summary>True while the Shelf shows in the side panel.</summary>
    public IState<bool> ShelfOpen => State<bool>.Value(this, () => false);

    /// <summary>The cards on the Shelf, those that need you first.</summary>
    private IFeed<IImmutableList<SessionCard>> Shelved =>
        Feed.Combine(Marked, Shelf).Select(x => (IImmutableList<SessionCard>)SessionShelf.OnShelf(x.Item1, x.Item2 ?? SessionShelf.Empty));

    /// <summary>The Shelf's list.</summary>
    public IListFeed<SessionCard> ShelfCards => Shelved.AsListFeed();

    /// <summary>The Shelf button: how many are on it, and how many need you.</summary>
    public IFeed<string> ShelfText => Shelved.Select(s => SessionShelf.ButtonText(s));

    /// <summary>True when the Shelf is empty.</summary>
    public IFeed<bool> ShelfIsEmpty => Shelved.Select(s => s.Count == 0);

    /// <summary>True when the open card is on the Shelf.</summary>
    public IFeed<bool> OpenCardShelved => Feed.Combine(Shelf, OpenCardId).Select(x => x.Item1 is { } s && x.Item2 is { Length: > 0 } id && s.ContainsKey(id));

    /// <summary>True when the open card is on the board, so it can be shelved.</summary>
    public IFeed<bool> OpenCardShelvable => OpenCardShelved.Select(s => !s);

    /// <summary>Shows the Shelf, or hides it.</summary>
    public async ValueTask ToggleShelf(CancellationToken ct)
    {
        var open = !(await ShelfOpen);
        if (open)
        {
            await CloseDetails(ct);
            await NewSessionOpen.UpdateAsync(_ => false, ct);
            await InboxOpen.UpdateAsync(_ => false, ct);
            await ReportOpen.UpdateAsync(_ => false, ct);
            await ActOpen.UpdateAsync(_ => false, ct);
        }

        await ShelfOpen.UpdateAsync(_ => open, ct);
    }

    /// <summary>
    /// Hides the Shelf. Its close button uses this, not the toggle: a late toggle would open it again over whatever
    /// opened since.
    /// </summary>
    public async ValueTask CloseShelf(CancellationToken ct) => await ShelfOpen.UpdateAsync(_ => false, ct);

    /// <summary>Puts a session on the Shelf: off the board, still running, until you put it back.</summary>
    public async ValueTask ShelveCard(string id, CancellationToken ct)
    {
        await Shelf.UpdateAsync(s => SessionShelf.Shelve(s ?? SessionShelf.Empty, id, Time.GetUtcNow()), ct);
        await SaveShelf(ct);
        if (await OpenCardId == id)
        {
            await CloseDetails(ct);
        }

        await StopAllMessage.UpdateAsync(_ => "On the Shelf. It keeps running; the Shelf says when it needs you.", ct);
    }

    /// <summary>Puts a session back on the board, in the column its state says.</summary>
    public async ValueTask PutBackCard(string id, CancellationToken ct)
    {
        await Shelf.UpdateAsync(s => SessionShelf.PutBack(s ?? SessionShelf.Empty, id), ct);
        await SaveShelf(ct);
        await StopAllMessage.UpdateAsync(_ => "Back on the board.", ct);
    }

    private async ValueTask SaveShelf(CancellationToken ct)
    {
        if (await Shelf is { } shelf)
        {
            await ShelfStore.SaveAsync(SessionShelf.Prune(shelf, await AllSessions ?? ImmutableList<SessionCard>.Empty, Time.GetUtcNow()), ct);
        }
    }

    // ── Acting on a feed item ───────────────────────────────────────────────────

    /// <summary>The feed items dismissed or snoozed here, remembered between runs.</summary>
    public IState<IImmutableDictionary<string, HiddenItem>> FeedHidden =>
        State.Async(this, async ct => (IImmutableDictionary<string, HiddenItem>)await HiddenStore.LoadAsync(ct));

    /// <summary>The item being acted on.</summary>
    public IState<FeedItem> ActingOn => State<FeedItem>.Empty(this);

    /// <summary>True while the panel to act on an item is open.</summary>
    public IState<bool> ActOpen => State<bool>.Value(this, () => false);

    /// <summary>What the item's source lets you do to it.</summary>
    public IState<FeedItemActions> ActActions => State<FeedItemActions>.Value(this, () => FeedItemActions.None);

    /// <summary>The comment or reply typed, or a label's name.</summary>
    public IState<string> ActText => State<string>.Value(this, () => "");

    /// <summary>How the last action went.</summary>
    public IState<string> ActMessage => State<string>.Value(this, () => "");

    /// <summary>Opens the panel to act on an item where it appears: reply, assign, move, close, dismiss or snooze.</summary>
    public async ValueTask OpenActions(FeedItem item, CancellationToken ct)
    {
        if (item is null)
        {
            return;
        }

        await CloseDetails(ct);
        await NewSessionOpen.UpdateAsync(_ => false, ct);
        await InboxOpen.UpdateAsync(_ => false, ct);
        await ReportOpen.UpdateAsync(_ => false, ct);
        await ShelfOpen.UpdateAsync(_ => false, ct);
        await ActingOn.UpdateAsync(_ => item, ct);
        await MarkSeen(item, ct);
        await ActText.UpdateAsync(_ => "", ct);
        await ActMessage.UpdateAsync(_ => "", ct);
        await ActActions.UpdateAsync(_ => FeedItemActions.None, ct);
        await ActOpen.UpdateAsync(_ => true, ct);
        var actions = await Hub.ActionsForAsync(item, ct);
        await ActActions.UpdateAsync(_ => actions, ct);
    }

    /// <summary>Closes the panel.</summary>
    public async ValueTask CloseActions(CancellationToken ct) => await ActOpen.UpdateAsync(_ => false, ct);

    /// <summary>Sends the comment or reply to the item's source.</summary>
    public async ValueTask ActComment(CancellationToken ct) => await Act(new FeedActionRequest(FeedActionKind.Comment, await ActText ?? ""), clearText: true, ct);

    /// <summary>Assigns the item to you, in its source.</summary>
    public async ValueTask ActAssign(CancellationToken ct) => await Act(new FeedActionRequest(FeedActionKind.AssignToMe), false, ct);

    /// <summary>Moves the item to another status, in its source.</summary>
    public async ValueTask ActSetStatus(string status, CancellationToken ct) => await Act(new FeedActionRequest(FeedActionKind.SetStatus, status), false, ct);

    /// <summary>Adds the typed label, in its source.</summary>
    public async ValueTask ActLabel(CancellationToken ct) => await Act(new FeedActionRequest(FeedActionKind.AddLabel, await ActText ?? ""), clearText: true, ct);

    /// <summary>Closes the item in its source.</summary>
    public async ValueTask ActClose(CancellationToken ct) => await Act(new FeedActionRequest(FeedActionKind.Close), false, ct);

    private async ValueTask Act(FeedActionRequest request, bool clearText, CancellationToken ct)
    {
        if (await ActingOn is not { } item)
        {
            return;
        }

        await ActMessage.UpdateAsync(_ => "…", ct);
        var result = await Hub.ActAsync(item, request, ct);
        await ActMessage.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded && clearText)
        {
            await ActText.UpdateAsync(_ => "", ct);
        }

        if (result.Succeeded)
        {
            var actions = await Hub.ActionsForAsync(item, ct);
            await ActActions.UpdateAsync(_ => actions, ct);
        }
    }

    /// <summary>Takes the item out of the feed here until it changes in its source.</summary>
    public async ValueTask DismissItem(CancellationToken ct) =>
        await Hide(item => FeedHiding.Dismiss(Hidden(), item, Time.GetUtcNow()), "Dismissed. It comes back if it changes.", ct);

    /// <summary>Takes the item out of the feed for an hour.</summary>
    public async ValueTask SnoozeHour(CancellationToken ct) =>
        await Hide(item => FeedHiding.Snooze(Hidden(), item, Time.GetUtcNow().AddHours(1), Time.GetUtcNow()), "Snoozed for an hour.", ct);

    /// <summary>Takes the item out of the feed until tomorrow morning.</summary>
    public async ValueTask SnoozeTomorrow(CancellationToken ct) =>
        await Hide(item => FeedHiding.Snooze(Hidden(), item, FeedHiding.Tomorrow(Time.GetUtcNow()), Time.GetUtcNow()), "Snoozed until tomorrow morning.", ct);

    private ImmutableDictionary<string, HiddenItem> _hidden = FeedHiding.Empty;

    private ImmutableDictionary<string, HiddenItem> Hidden() => _hidden;

    private async ValueTask Hide(Func<FeedItem, ImmutableDictionary<string, HiddenItem>> hide, string message, CancellationToken ct)
    {
        if (await ActingOn is not { } item)
        {
            return;
        }

        _hidden = (await FeedHidden)?.ToImmutableDictionary(StringComparer.Ordinal) ?? FeedHiding.Empty;
        _hidden = FeedHiding.Prune(hide(item), Time.GetUtcNow());
        await FeedHidden.UpdateAsync(_ => _hidden, ct);
        await HiddenStore.SaveAsync(_hidden, ct);
        await ActMessage.UpdateAsync(_ => message, ct);
        await StopAllMessage.UpdateAsync(_ => $"\u201C{item.Title}\u201D: {message}", ct);
        await ActOpen.UpdateAsync(_ => false, ct);
    }

    // ── Opening a session in Claude Desktop ─────────────────────────────────────

    /// <summary>True where a card can be opened in the agent tool's app (the desktop that runs the sessions).</summary>
    public bool CanOpenSessions => Opener.IsSupported;

    /// <summary>The session offered a terminal, because Claude Desktop couldn't open it; blank when none is.</summary>
    public IState<string> TerminalOfferId => State<string>.Value(this, () => "");

    /// <summary>True when the open card's session is offered a terminal.</summary>
    public IFeed<bool> OffersTerminal => Feed.Combine(TerminalOfferId, OpenCardId).Select(x => x.Item1.Length > 0 && x.Item1 == x.Item2);

    /// <summary>
    /// Brings the session up in Claude Desktop, ready to type, running or ended. When Claude Desktop can't take it,
    /// its details open and say why, with a terminal to pick it up in instead.
    /// </summary>
    public async ValueTask OpenInDesktop(string id, CancellationToken ct)
    {
        if ((await Marked)?.FirstOrDefault(c => c.Id == id) is not { } card)
        {
            return;
        }

        var result = await Opener.OpenAsync(card, ct);
        await ActionMessage.UpdateAsync(_ => result.OffersTerminal ? result.Message : "", ct);
        await StopAllMessage.UpdateAsync(_ => result.Succeeded ? result.Message : "", ct);
        if (!result.Succeeded && !result.OffersTerminal)
        {
            await ActionMessage.UpdateAsync(_ => result.Message, ct);
        }

        await TerminalOfferId.UpdateAsync(_ => result.OffersTerminal ? id : "", ct);
        if (!result.Succeeded && await OpenCardId != id)
        {
            await OpenCard(id, ct);
        }
    }

    /// <summary>Opens the open card's session in Claude Desktop (Ctrl+O).</summary>
    public async ValueTask OpenOpenCardInDesktop(CancellationToken ct)
    {
        if (await OpenCardId is { Length: > 0 } id)
        {
            await OpenInDesktop(id, ct);
        }
    }

    /// <summary>Picks the open card's session up again in a terminal.</summary>
    public async ValueTask ResumeInTerminal(CancellationToken ct)
    {
        if (await OpenCardId is not { Length: > 0 } id || (await Marked)?.FirstOrDefault(c => c.Id == id) is not { } card)
        {
            return;
        }

        var result = await Opener.ResumeInTerminalAsync(card, ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded)
        {
            await TerminalOfferId.UpdateAsync(_ => "", ct);
        }
    }

    /// <summary>The objects on screen, kept from one update to the next.</summary>
    private readonly BoardView _board = new();

    /// <summary>Every session on the machine, renewed each time they change.</summary>
    private IFeed<IImmutableList<SessionCard>> AllSessions { get; } =
        Feed.AsyncEnumerable(ct => Watch(Source, ct));

    /// <summary>The scopes the user set up, and the one shown when the board opened.</summary>
    private IFeed<ScopeSettings> ScopeSettings => Feed.Async(async ct => await Scopes.LoadAsync(ct));

    /// <summary>The names in the scope picker: every session first, then each scope.</summary>
    /// <remarks>A plain list, not a list feed: a list feed's current item would select the first name on its own.</remarks>
    public IFeed<IImmutableList<string>> ScopeNames => ScopeSettings.Select(s => (IImmutableList<string>)s.Names);

    /// <summary>True when there are scopes to pick from.</summary>
    public IFeed<bool> HasScopes => ScopeSettings.Select(s => !s.Scopes.IsEmpty);

    /// <summary>The name of the scope the board shows. Remembered for next time.</summary>
    public IState<string> ActiveScope => State.FromFeed(this, Feed.AsyncEnumerable(Scopes.WatchAsync))
        .ForEach(async (name, ct) => await Scopes.SetAsync(name, ct));

    /// <summary>The scope the board shows.</summary>
    private IFeed<BoardScope> Scope => Feed.Combine(ScopeSettings, ActiveScope).Select(x => x.Item1.Find(x.Item2));

    /// <summary>
    /// The sessions in the scope. Everything else on the screen derives from it. Work tied to a ticket the
    /// feed shows as open is kept out of Ready to archive. The sessions you paused come from the host already in Paused.
    /// </summary>
    /// <remarks>Each card gets the tickets it works on, with their status and epic, looked up by the feed's sources.</remarks>
    private IFeed<IImmutableList<SessionCard>> Sessions =>
        Feed.Combine(AllSessions, Scope, FeedSnapshots).Select(x =>
        {
            var scoped = (x.Item2.IsAll ? x.Item1 : x.Item1.Where(x.Item2.Includes)).ToList();
            Hub.WantTickets(TicketBook.KeysOf(scoped));
            // A teammate's reply to the conversation a session was started from brings it back to Needs you.
            return (IImmutableList<SessionCard>)
                TicketBook.Attach(TeamReplies.Raise(TicketLinks.Settle(scoped, x.Item3.Items), x.Item3.Items), x.Item3);
        });

    /// <summary>
    /// A warning when the sessions came from an agent tool newer than any the board was checked with: its files
    /// may have changed, so a card may be wrong. Blank otherwise.
    /// </summary>
    public IFeed<string> AgentToolWarning => AllSessions.Select(cards => ClaudeCodeFormat.WarningFor(cards) ?? "");

    /// <summary>True when there is such a warning.</summary>
    public IFeed<bool> HasAgentToolWarning => AgentToolWarning.Select(w => w.Length > 0);

    // ── Pausing ─────────────────────────────────────────────────────────────────

    /// <summary>What the open session waits for, typed before pausing it.</summary>
    public IState<string> PauseNote => State<string>.Value(this, () => "");

    /// <summary>Puts a session on hold, with the note typed for it. The host keeps it, so every device shows it paused.</summary>
    public async ValueTask PauseCard(string id, CancellationToken ct)
    {
        var result = await Runtime.Link.SendAsync(new PauseCommand(id, await PauseNote ?? ""), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded)
        {
            await PauseNote.UpdateAsync(_ => "", ct);
        }
    }

    /// <summary>Takes a session off hold, on the host: it goes back to the column its state says on every device.</summary>
    public async ValueTask ResumeCard(string id, CancellationToken ct)
    {
        var result = await Runtime.Link.SendAsync(new ResumeCommand(id), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
    }

    // ── The feed ────────────────────────────────────────────────────────────────

    /// <summary>Every source's items, renewed each time a source brings something new.</summary>
    private IFeed<FeedSnapshot> FeedSnapshots { get; } = Feed.AsyncEnumerable(ct => Hub.WatchAsync(ct));

    /// <summary>The feed in the board's scope. The sources are asked for that scope too.</summary>
    private IFeed<FeedSnapshot> ScopedFeed => Feed.Combine(FeedSnapshots, Scope).Select(x =>
    {
        var query = new FeedQuery(x.Item2);
        Hub.SetQuery(query);
        return x.Item1 with { Items = x.Item1.ItemsIn(query, Time.GetUtcNow()) };
    });

    /// <summary>
    /// The open work waiting to be started, in the board's scope: a ticket with a session on the board leaves
    /// the Feed column, and the session's card takes its place. An archived session gives its ticket back.
    /// </summary>
    /// <remarks>Items you dismissed or snoozed here stay out until they change, or their snooze ends.</remarks>
    private IFeed<IImmutableList<FeedItem>> FeedWaiting =>
        Feed.Combine(ScopedFeed, AllSessions, Archived, FeedHidden).Select(x => (IImmutableList<FeedItem>)FeedHiding.Visible(
            FeedColumn.Waiting(x.Item1.Items, SessionArchive.Mark(x.Item2, x.Item3 ?? SessionArchive.Empty).Where(c => !c.IsArchived)),
            x.Item4 ?? FeedHiding.Empty,
            Time.GetUtcNow()));

    /// <summary>Which part of the Feed column shows: All, AssignedToYou or ChangedRecently.</summary>
    public IState<string> FeedFilterName => State<string>.Value(this, () => nameof(FeedFilter.All));

    /// <summary>Shows a part of the Feed column: All, AssignedToYou or ChangedRecently.</summary>
    public async ValueTask SetFeedFilter(string filter, CancellationToken ct) =>
        await FeedFilterName.UpdateAsync(_ => FeedColumn.Parse(filter).ToString(), ct);

    /// <remarks>The board's search box narrows the feed too, with the same rule as the cards.</remarks>
    private IFeed<(IImmutableList<FeedItem> Items, FeedFilter Filter)> FilteredFeed =>
        Feed.Combine(FeedMarked, FeedFilterName, FeedSourceName, FeedUnreadOnly, Search).Select(x =>
        {
            var filter = FeedColumn.Parse(x.Item2);
            var now = Time.GetUtcNow();
            var shown = FeedSearch.Apply(x.Item1.Where(i => FeedColumn.Passes(i, filter, now)), x.Item3, x.Item4, x.Item5);
            return ((IImmutableList<FeedItem>)shown, filter);
        });

    /// <summary>The items in the Feed column, newest first.</summary>
    public IListFeed<FeedItem> FeedItems => FilteredFeed.Select(f => f.Items).AsListFeed();

    /// <summary>True when the feed has nothing to show.</summary>
    public IFeed<bool> FeedIsEmpty => FilteredFeed.Select(f => f.Items.Count == 0);

    /// <summary>What the empty feed says.</summary>
    public IFeed<string> FeedEmptyText => Feed.Combine(ScopedFeed, FilteredFeed).Select(x =>
        !Runtime.IsOnThisMachine ? "The feed shows on your desktop, where its connections and tokens are."
        : !x.Item1.Sources.Any(s => s.IsConnected) ? x.Item1.EmptyText
        : x.Item2.Filter switch
        {
            FeedFilter.AssignedToYou => "Nothing assigned to you is waiting to be started.",
            FeedFilter.ChangedRecently => "Nothing waiting changed this week.",
            _ => "Nothing is waiting to be started in this scope.",
        });

    /// <summary>How each source is doing.</summary>
    public IFeed<string> FeedStatus => ScopedFeed.Select(f => !Runtime.IsOnThisMachine ? "" : f.StatusText);

    /// <summary>How many items the Feed column shows.</summary>
    public IFeed<int> FeedCount => FilteredFeed.Select(f => f.Items.Count);

    /// <summary>The feed's heading, with how many items it holds (the phone's Feed tab).</summary>
    public IFeed<string> FeedTitle => FilteredFeed.Select(f => f.Items.Count == 0 ? "Feed" : $"Feed ({f.Items.Count})");

    /// <summary>The filters' labels, each with how many items it would show.</summary>
    public IFeed<string> FeedAllText => FeedWaiting.Select(i => FeedColumn.Label(FeedFilter.All, i.Count));

    public IFeed<string> FeedMineText => FeedWaiting.Select(i => FeedColumn.Label(FeedFilter.AssignedToYou, i.Count(x => x.IsMine)));

    public IFeed<string> FeedChangedText => FeedWaiting.Select(i =>
    {
        var now = Time.GetUtcNow();
        return FeedColumn.Label(FeedFilter.ChangedRecently, i.Count(x => FeedColumn.Passes(x, FeedFilter.ChangedRecently, now)));
    });

    /// <summary>True for the filter that shows, to mark its button.</summary>
    public IFeed<bool> FeedFilterIsAll => FeedFilterName.Select(f => FeedColumn.Parse(f) == FeedFilter.All);

    public IFeed<bool> FeedFilterIsMine => FeedFilterName.Select(f => FeedColumn.Parse(f) == FeedFilter.AssignedToYou);

    public IFeed<bool> FeedFilterIsChanged => FeedFilterName.Select(f => FeedColumn.Parse(f) == FeedFilter.ChangedRecently);

    /// <summary>True while the feed shows beside the board (wide screens).</summary>
    public IState<bool> FeedOpen => State<bool>.Value(this, () => true);

    /// <summary>True while the feed column shows: it steps aside while the side panel is open, so the board keeps its width.</summary>
    public IFeed<bool> FeedColumnShown => Feed.Combine(FeedOpen, IsSidePanelOpen, FeedPoppedOut).Select(x => x.Item1 && !x.Item2 && !x.Item3);

    /// <summary>On a phone: true while the feed tab shows instead of the board.</summary>
    public IState<bool> PhoneFeedTab => State<bool>.Value(this, () => false);

    /// <summary>On a phone: true while the board tab shows.</summary>
    public IFeed<bool> PhoneBoardTab => PhoneFeedTab.Select(feed => !feed);

    /// <summary>Shows the feed beside the board, or hides it.</summary>
    public async ValueTask ToggleFeed(CancellationToken ct) => await FeedOpen.UpdateAsync(open => !open, ct);

    /// <summary>On a phone: shows the board tab.</summary>
    public async ValueTask ShowBoardTab(CancellationToken ct)
    {
        await DashboardOpen.UpdateAsync(_ => false, ct);
        await PhoneFeedTab.UpdateAsync(_ => false, ct);
    }

    /// <summary>On a phone: shows the feed tab.</summary>
    public async ValueTask ShowFeedTab(CancellationToken ct)
    {
        await DashboardOpen.UpdateAsync(_ => false, ct);
        await PhoneFeedTab.UpdateAsync(_ => true, ct);
    }

    /// <summary>What the search box holds. Every word must appear somewhere on a card.</summary>
    public IState<string> Search => State<string>.Value(this, () => "");

    /// <summary>The projects whose lanes show only their header.</summary>
    public IState<IImmutableSet<string>> Folded =>
        State<IImmutableSet<string>>.Value(this, NoLanesFolded);

    /// <summary>The sessions taken off the board, and when. The board's own list, kept by the app.</summary>
    public IState<IImmutableDictionary<string, DateTimeOffset>> Archived =>
        State.Async(this, async ct => await ArchiveStore.LoadAsync(ct));

    /// <summary>True while archived cards are shown on the board too.</summary>
    public IState<bool> ShowArchived => State<bool>.Value(this, () => false);

    /// <summary>Every session, with the archived and shelved ones marked, and the pool and agent slot each holds.</summary>
    private IFeed<IImmutableList<SessionCard>> Marked =>
        Feed.Combine(Sessions, Archived, Capacity, Shelf, PoolSizes).Select(x => (IImmutableList<SessionCard>)x.Item3.Mark(
            PoolMarks(x.Item1, x.Item2, x.Item4, x.Item5)));

    /// <summary>
    /// The cards with what decides their pool marked: archived, on the Shelf, and the pool their folder's name puts them
    /// in. The cards and the pills are marked the same way, so they always agree.
    /// </summary>
    private static ImmutableList<SessionCard> PoolMarks(IEnumerable<SessionCard> cards, IImmutableDictionary<string, DateTimeOffset>? archived,
        IImmutableDictionary<string, DateTimeOffset>? shelf, LimitSettings? limits) =>
        FolderPools.Mark(SessionShelf.Mark(SessionArchive.Mark(cards, archived ?? SessionArchive.Empty), shelf ?? SessionShelf.Empty), limits);

    // ── The agent slots: three pools, one pill each ────────────────────────────────────────

    /// <summary>Which slot each session held last time, so a session keeps its dot while others come and go.</summary>
    private readonly SlotMemory _slots = new();

    private sealed class SlotMemory
    {
        public SlotPools? Last { get; set; }
    }

    /// <summary>How big each pool of agent slots is, as the host has it.</summary>
    private IFeed<LimitSettings> PoolSizes => AutopilotNow.Select(a => a.Limits);

    /// <summary>
    /// The agent slots: every session on the machine, whatever the scope, counted by the limits' own rule
    /// (<see cref="AgentSlots.HoldsSlot"/>) in its own pool (<see cref="AgentSlots.PoolOf"/>), so the pills, the limits
    /// and their warning always agree.
    /// </summary>
    private IFeed<SlotPools> Capacity => Feed.Combine(AllSessions, Archived, PoolSizes, Shelf).Select(x =>
    {
        var cards = PoolMarks(x.Item1, x.Item2, x.Item4, x.Item3);
        var pools = AgentSlots.AssignPools(cards, x.Item3, _slots.Last);
        _slots.Last = pools;
        return pools;
    });

    /// <summary>One pill per pool: Start, Long and Auto, each with its dots, what is free and what runs over.</summary>
    public IListFeed<CapacityStrip> SlotPills => Capacity.Select(p => (IImmutableList<CapacityStrip>)p.All).AsListFeed();

    /// <summary>The pills' name together, for a screen reader: "Agent slots: Start 4 of 6, Long 2 of 4, Auto 2 of 3".</summary>
    public IFeed<string> CapacityName => Capacity.Select(p => p.Name);

    /// <summary>
    /// Goes to the card of the session in a slot: opens its details. When the scope leaves the card out, the board
    /// shows every session first, so the card is there to go to.
    /// </summary>
    public async ValueTask OpenSlot(string sessionId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        if ((await Marked)?.Any(c => c.Id == sessionId) != true)
        {
            await ActiveScope.UpdateAsync(_ => BoardScope.AllName, ct);
        }

        await OpenCard(sessionId, ct);
    }

    /// <summary>The menu of a slot dot: what can be done with the session holding it; nothing for a free dot.</summary>
    public ImmutableList<SlotAction> SlotActionsFor(SlotDot dot) => SlotActions.For(dot, Opener);

    /// <summary>Runs a slot dot's menu item. Each <see cref="SlotActionKind"/> has its case here.</summary>
    public async ValueTask RunSlotAction(SlotAction action, CancellationToken ct)
    {
        if (!action.IsEnabled)
        {
            return;
        }

        switch (action.Kind)
        {
            case SlotActionKind.OpenInDeck:
                await OpenSlot(action.SessionId, ct);
                break;
            case SlotActionKind.OpenInAgent:
                await OpenInDesktop(action.SessionId, ct);
                break;
        }
    }

    /// <summary>The sessions on the board: archived ones only while they are shown.</summary>
    /// <remarks>Sessions on the Shelf never show on the board.</remarks>
    private IFeed<IImmutableList<SessionCard>> Visible =>
        Feed.Combine(Marked, ShowArchived, Shelf).Select(x => (IImmutableList<SessionCard>)SessionShelf.OffShelf(
            SessionArchive.Visible(x.Item1, x.Item2), x.Item3 ?? SessionShelf.Empty));

    /// <summary>The label of the archive button: how many sessions are archived.</summary>
    public IFeed<string> ArchivedText => Feed.Combine(Marked, ShowArchived).Select(x =>
    {
        var count = x.Item1.Count(c => c.IsArchived);
        return x.Item2 ? $"Hide archived ({count})" : $"Archived ({count})";
    });

    /// <summary>The cards that match the search.</summary>
    private IFeed<IImmutableList<SessionCard>> Matching =>
        Feed.Combine(Visible, Search).Select(x =>
            (IImmutableList<SessionCard>)x.Item1.Where(card => BoardBuilder.Matches(card, x.Item2)).ToImmutableList());

    /// <summary>One lane per project. While searching, every lane with a match is open.</summary>
    private IFeed<IImmutableList<BoardLane>> Lanes =>
        Feed.Combine(Matching, Folded, Search)
            .Select(x => (IImmutableList<BoardLane>)BoardBuilder.BuildLanes(
                x.Item1,
                Time.GetUtcNow(),
                string.IsNullOrWhiteSpace(x.Item3) ? new HashSet<string>(x.Item2, StringComparer.OrdinalIgnoreCase) : null));

    /// <summary>
    /// The board on screen. Every new arrangement of the lanes is applied to the same objects on the
    /// UI thread, so cards whose session did not change keep their containers, focus and automation peers.
    /// </summary>
    public IFeed<BoardView> Board => Lanes.SelectAsync(async (lanes, ct) =>
    {
        await Dispatcher.ExecuteAsync(_ =>
        {
            _board.Apply(lanes);
            return ValueTask.FromResult(true);
        }, ct);
        return _board;
    });

    /// <summary>The column headers across the top, with the number of matching cards in each.</summary>
    public IListFeed<BoardColumn> Columns =>
        Matching.Select(cards => (IImmutableList<BoardColumn>)BoardBuilder.Build(cards, Time.GetUtcNow())).AsListFeed();

    /// <summary>One line that counts the matching cards in each column.</summary>
    public IFeed<string> Summary => Feed.Combine(Matching, Search, Scope).Select(x =>
    {
        var counts = string.Join("  ·  ", BoardBuilder.Build(x.Item1, Time.GetUtcNow())
            .Select(c => $"{c.Count} {c.Title.ToLowerInvariant()}"));
        var matching = string.IsNullOrWhiteSpace(x.Item2) ? counts : $"Matching \u201C{x.Item2.Trim()}\u201D:  {counts}";
        return x.Item3.IsAll ? matching : $"Only {x.Item3.Name}  ·  {matching}";
    });

    /// <summary>True when no card matches the search.</summary>
    public IFeed<bool> NothingMatches => Feed.Combine(Matching, Search).Select(x => x.Item1.Count == 0 && !string.IsNullOrWhiteSpace(x.Item2));

    /// <summary>The id of the card whose details are open; blank when none is.</summary>
    public IState<string> OpenCardId => State<string>.Value(this, () => "");

    /// <summary>The open card, read in depth. Renewed when the sessions change, so a running session stays live.</summary>
    public IFeed<SessionDetails> Details =>
        Feed.Combine(Marked, OpenCardId).SelectAsync(async (x, ct) =>
            x.Item1.FirstOrDefault(c => c.Id == x.Item2) is { } card
                ? await Source.GetDetailsAsync(card, ct)
                : null!);

    /// <summary>True while a card's details are open.</summary>
    /// <remarks>A card on the Shelf can be opened from there.</remarks>
    public IFeed<bool> IsDetailsOpen =>
        Feed.Combine(Visible, Shelved, OpenCardId).Select(x => x.Item3.Length > 0 && (x.Item1.Any(c => c.Id == x.Item3) || x.Item2.Any(c => c.Id == x.Item3)));

    /// <summary>Opens a card's details.</summary>
    public async ValueTask OpenCard(string id, CancellationToken ct)
    {
        await DigestOpen.UpdateAsync(_ => false, ct);
        await ShelfOpen.UpdateAsync(_ => false, ct);
        await ReportOpen.UpdateAsync(_ => false, ct);
        await ActOpen.UpdateAsync(_ => false, ct);
        await NewSessionOpen.UpdateAsync(_ => false, ct);
        await InboxOpen.UpdateAsync(_ => false, ct);
        await OpenCardId.UpdateAsync(_ => id, ct);
    }

    /// <summary>True while the side panel shows something: a card's details, a new session, the inbox or a report.</summary>
    public IFeed<bool> IsSidePanelOpen => Feed.Combine(OtherPanelOpen, WelcomeOpen).Select(x => x.Item1 || x.Item2);

    /// <summary>True while a panel other than the welcome is open: the welcome waits behind it.</summary>
    private IFeed<bool> OtherPanelOpen =>
        Feed.Combine(Feed.Combine(DetailsInPanel, NewSessionOpen, InboxInPanel, ReportOpen, ActOpen, ShelfOpen).Select(x => x.Item1 || x.Item2 || x.Item3 || x.Item4 || x.Item5 || x.Item6), DigestOpen)
            .Select(x => x.Item1 || x.Item2);

    /// <summary>True while the welcome shows in the side panel.</summary>
    public IFeed<bool> WelcomeShown => Feed.Combine(WelcomeOpen, OtherPanelOpen).Select(x => x.Item1 && !x.Item2);

    // ── Reporting a problem ─────────────────────────────────────────────────────

    /// <summary>True while the form to report a problem is open.</summary>
    public IState<bool> ReportOpen => State<bool>.Value(this, () => false);

    /// <summary>One line on what went wrong.</summary>
    public IState<string> ReportSummary => State<string>.Value(this, () => "");

    /// <summary>What you did, what you expected and what happened instead.</summary>
    public IState<string> ReportText => State<string>.Value(this, () => "");

    /// <summary>The ticket's title as it will be filed, or what is missing before it can be.</summary>
    public IFeed<string> ReportTitle => ReportSummary.Select(s => string.IsNullOrWhiteSpace(s)
        ? "Say in one line what went wrong: it becomes the ticket's title."
        : $"Title: {s.Trim()}");

    /// <summary>How filing the report went.</summary>
    public IState<string> ReportMessage => State<string>.Value(this, () => "");

    /// <summary>What the report carries besides your words.</summary>
    public IState<string> ReportIncluded => State<string>.Value(this, () => "");

    /// <summary>The app's version, as the report gives it.</summary>
    public static string AppVersion => BuildInfo.Version;

    /// <summary>Opens the form to report a problem, saying what it will send besides your words.</summary>
    public async ValueTask OpenReport(CancellationToken ct)
    {
        var report = await BuildReport(ct);
        await ShelfOpen.UpdateAsync(_ => false, ct);
        await ActOpen.UpdateAsync(_ => false, ct);
        await CloseDetails(ct);
        await NewSessionOpen.UpdateAsync(_ => false, ct);
        await InboxOpen.UpdateAsync(_ => false, ct);
        await ReportIncluded.UpdateAsync(_ => report.IncludedText, ct);
        await ReportMessage.UpdateAsync(_ => "", ct);
        await ReportOpen.UpdateAsync(_ => true, ct);
    }

    /// <summary>Closes the form.</summary>
    public async ValueTask CloseReport(CancellationToken ct) => await ReportOpen.UpdateAsync(_ => false, ct);

    /// <summary>Files the report as a ticket in the app's own project; it then shows in the feed, ready to start work on.</summary>
    public async ValueTask FileReport(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(await ReportSummary))
        {
            await ReportMessage.UpdateAsync(_ => "Say in one line what went wrong.", ct);
            return;
        }

        await ReportMessage.UpdateAsync(_ => "Filing…", ct);
        var result = await Hub.FileIssueAsync(await BuildReport(ct), ct);
        await ReportMessage.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded)
        {
            await ReportSummary.UpdateAsync(_ => "", ct);
            await ReportText.UpdateAsync(_ => "", ct);
        }
    }

    private async ValueTask<IssueReport> BuildReport(CancellationToken ct)
    {
        var scope = await Scope;
        var details = await Details;
        var screen = "Board" + (scope is { IsAll: false } ? $", scope {scope.Name}" : "")
            + (details is not null ? $", details of \u201C{details.Card.Title}\u201D" : "");
        return IssueReport.Masked(await ReportSummary ?? "", await ReportText ?? "", AppVersion, screen,
            RecentLog.Shared.Last(IssueReport.MaxLogLines), Runtime.Engine?.Masker ?? SecretMasker.Default);
    }

    // ── Notifications ───────────────────────────────────────────────────────────

    /// <summary>The notifications on screen, newest first.</summary>
    public IListFeed<DeckNotification> Notifications => NotificationsNow.Select(n => (IImmutableList<DeckNotification>)n.Shown).AsListFeed();

    /// <summary>What is on screen, and how much of it is new since you last looked.</summary>
    private IFeed<(ImmutableList<DeckNotification> Shown, int Unseen)> NotificationsNow => Feed.AsyncEnumerable(WatchNotifications);

    /// <summary>Where the notifications are docked, and whether the dock is open: kept in the settings.</summary>
    public IState<NotificationDockSettings> NotificationDock =>
        State.Async(this, async ct => await Settings.LoadAsync(NotificationDockSettings.Section, new NotificationDockSettings(), ct));

    /// <summary>True while there is a notification: the dock takes no room without one.</summary>
    public IFeed<bool> HasNotifications => NotificationsNow.Select(n => !n.Shown.IsEmpty);

    /// <summary>The dock beside the window's right edge (on a wide window).</summary>
    public IFeed<bool> NotificationsDockedRight =>
        Feed.Combine(HasNotifications, NotificationDock).Select(x => x.Item1 && !x.Item2.IsBottom);

    /// <summary>The dock along the window's bottom edge (on a wide window).</summary>
    public IFeed<bool> NotificationsDockedBottom =>
        Feed.Combine(HasNotifications, NotificationDock).Select(x => x.Item1 && x.Item2.IsBottom);

    /// <summary>The dock is open, showing each notification.</summary>
    public IFeed<bool> NotificationsExpanded => NotificationDock.Select(d => d.Expanded);

    /// <summary>The dock is folded to a narrow strip with a count.</summary>
    public IFeed<bool> NotificationsCollapsed => NotificationDock.Select(d => !d.Expanded);

    /// <summary>How many notifications there are: "3".</summary>
    public IFeed<string> NotificationCountText => NotificationsNow.Select(n => n.Shown.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));

    /// <summary>True when a notification came since you last looked: the count stands out.</summary>
    public IFeed<bool> HasUnseenNotifications => NotificationsNow.Select(n => n.Unseen > 0);

    /// <summary>What the dock's strip says to a screen reader: "Notifications, 3, 1 new. Open them."</summary>
    public IFeed<string> NotificationStripName => NotificationsNow.Select(n =>
        $"Notifications, {n.Shown.Count}" + (n.Unseen > 0 ? $", {n.Unseen} new" : "") + ". Open them.");

    /// <summary>The phone's notification sheet: opened by hand, closed on every start.</summary>
    public IState<bool> PhoneNotificationsOpen => State<bool>.Value(this, () => false);

    /// <summary>The phone's sheet shows its notifications.</summary>
    public IFeed<bool> PhoneNotificationsShown => Feed.Combine(PhoneNotificationsOpen, HasNotifications).Select(x => x.Item1 && x.Item2);

    /// <summary>The glyph on the phone's strip: up to open the sheet, down to close it.</summary>
    public IFeed<string> PhoneNotificationsGlyph => PhoneNotificationsOpen.Select(open => open ? "\uE70D" : "\uE70E");

    /// <summary>Opens or folds the dock.</summary>
    public async ValueTask ToggleNotifications(CancellationToken ct) => await ChangeDock(d => d with { Expanded = !d.Expanded }, ct);

    /// <summary>Docks the notifications at the other edge: right or bottom.</summary>
    public async ValueTask FlipNotificationDock(CancellationToken ct) => await ChangeDock(d => d.Flipped(), ct);

    /// <summary>Opens or closes the phone's notification sheet.</summary>
    public async ValueTask TogglePhoneNotifications(CancellationToken ct)
    {
        await PhoneNotificationsOpen.UpdateAsync(open => !open, ct);
        Notices.Stack.MarkSeen();
    }

    /// <summary>Clear all: takes every notification off the screen.</summary>
    public async ValueTask ClearNotifications(CancellationToken ct)
    {
        Notices.Stack.Clear();
        await PhoneNotificationsOpen.UpdateAsync(_ => false, ct);
    }

    private async ValueTask ChangeDock(Func<NotificationDockSettings, NotificationDockSettings> change, CancellationToken ct)
    {
        await NotificationDock.UpdateAsync(d => change(d ?? new NotificationDockSettings()), ct);
        var dock = await NotificationDock ?? new NotificationDockSettings();
        Notices.Stack.MarkSeen();
        await Settings.SaveAsync(NotificationDockSettings.Section, dock, ct);
    }

    /// <summary>Approves the step a notification is about.</summary>
    public async ValueTask NotificationApprove(string approvalId, CancellationToken ct) => await DecideFromNotification(approvalId, true, ct);

    /// <summary>Denies the step a notification is about.</summary>
    public async ValueTask NotificationDeny(string approvalId, CancellationToken ct) => await DecideFromNotification(approvalId, false, ct);

    /// <summary>A quick reply from a notification: yes, carry on.</summary>
    public async ValueTask NotificationGoAhead(string sessionId, CancellationToken ct) =>
        await QuickReply(sessionId, "Yes, go ahead.", ct);

    /// <summary>A quick reply from a notification: stop and sum up.</summary>
    public async ValueTask NotificationStopHere(string sessionId, CancellationToken ct) =>
        await QuickReply(sessionId, "Stop here for now, and sum up where things stand.", ct);

    /// <summary>
    /// Sends a quick reply, only while its notification still offers one: the session still waits for an answer a reply
    /// can reach. The host checks the same again, so an old notification sends nothing.
    /// </summary>
    private async ValueTask QuickReply(string sessionId, string text, CancellationToken ct)
    {
        if (Notices.Stack.NeedsYouAbout(sessionId) is not { CanReply: true } notification)
        {
            await StopAllMessage.UpdateAsync(_ => "That notification is out of date, so nothing was sent.", ct);
            Notices.Stack.Keep(n => !(n.IsAboutOneSession && n.SessionId == sessionId));
            return;
        }

        var result = await Runtime.Link.SendAsync(new ReplyCommand(sessionId, text, ForProcess: notification.ProcessId), ct);
        await StopAllMessage.UpdateAsync(_ => result.Message, ct);
        // Sent, or out of date: either way the notification has nothing more to offer.
        Notices.Stack.Keep(n => n.Key != notification.Key);
    }

    /// <summary>Opens the session a notification is about in Claude Desktop, where it is answered.</summary>
    public async ValueTask NotificationOpenInDesktop(string sessionId, CancellationToken ct)
    {
        Notices.Stack.Keep(n => n.SessionId != sessionId);
        await OpenInDesktop(sessionId, ct);
    }

    /// <summary>Opens the card a notification is about.</summary>
    public async ValueTask NotificationOpen(string sessionId, CancellationToken ct)
    {
        Notices.Stack.Keep(n => n.SessionId != sessionId);
        await OpenCard(sessionId, ct);
    }

    /// <summary>Takes a notification off the screen.</summary>
    public ValueTask NotificationDismiss(string key)
    {
        Notices.Stack.Dismiss(key);
        return ValueTask.CompletedTask;
    }

    private async ValueTask DecideFromNotification(string approvalId, bool allow, CancellationToken ct)
    {
        var result = await Runtime.Link.SendAsync(new DecideCommand(approvalId, allow), ct);
        await StopAllMessage.UpdateAsync(_ => result.Message, ct);
        Notices.Stack.Keep(n => n.ApprovalId != approvalId);
    }

    private async IAsyncEnumerable<(ImmutableList<DeckNotification> Shown, int Unseen)> WatchNotifications([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, EventArgs e) => changes.Writer.TryWrite(true);
        Notices.Stack.Changed += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                yield return (Notices.Stack.Shown, Notices.Stack.Unseen);
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Notices.Stack.Changed -= OnChanged;
        }
    }

    // ── The kill switch ─────────────────────────────────────────────────────────

    /// <summary>True while the kill switch asks to confirm.</summary>
    public IState<bool> ConfirmingStopAll => State<bool>.Value(this, () => false);

    /// <summary>The kill switch: asks once, then stops every running agent on the host.</summary>
    public async ValueTask StopAll(CancellationToken ct) => await ConfirmingStopAll.UpdateAsync(_ => true, ct);

    /// <summary>Confirmed: stops every running agent.</summary>
    public async ValueTask ConfirmStopAll(CancellationToken ct)
    {
        await ConfirmingStopAll.UpdateAsync(_ => false, ct);
        var result = await Runtime.Link.SendAsync(new StopAllCommand(), ct);
        await StopAllMessage.UpdateAsync(_ => result.Message, ct);
    }

    /// <summary>Not now: the agents keep running.</summary>
    public async ValueTask CancelStopAll(CancellationToken ct) => await ConfirmingStopAll.UpdateAsync(_ => false, ct);

    /// <summary>Where the host's autopilot stands, as last heard.</summary>
    private IFeed<AutopilotState> AutopilotNow => Feed.AsyncEnumerable(WatchAutopilot);

    private async IAsyncEnumerable<AutopilotState> WatchAutopilot([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, AutopilotState e) => changes.Writer.TryWrite(true);
        Runtime.Board.AutopilotChanged += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                yield return Runtime.Board.Autopilot ?? new AutopilotState();
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Runtime.Board.AutopilotChanged -= OnChanged;
        }
    }

    // ── "While you were away" ───────────────────────────────────────────────────

    /// <summary>True while the digest shows in the side panel.</summary>
    public IState<bool> DigestOpen => State<bool>.Value(this, () => false);

    /// <summary>The digest as it was built when opened.</summary>
    public IState<AwayDigest> Digest => State<AwayDigest>.Empty(this);

    /// <summary>The digest's first line: since when, and how much in each part.</summary>
    public IFeed<string> DigestHeadline => Digest.Select(d => d.Headline(Time.GetUtcNow()));

    /// <summary>The digest's four parts, in order.</summary>
    public IListFeed<DigestSection> DigestSections => Digest.Select(d => (IImmutableList<DigestSection>)d.Sections).AsListFeed();

    /// <summary>
    /// Builds the digest of everything since you last read one on this device, and shows it: what finished, what
    /// shipped, what is stuck and why, and what needs you first.
    /// </summary>
    public async ValueTask OpenDigest(CancellationToken ct)
    {
        var saved = await Settings.LoadAsync(DigestSettings.Section, new DigestSettings(), ct);
        var now = Time.GetUtcNow();
        var cards = await Source.GetSessionsAsync(ct);
        var digest = AwayDigest.Build(saved.Since(now), now, cards, Runtime.Board.Approvals, Runtime.Board.Autopilot?.Recent ?? []);
        await Digest.UpdateAsync(_ => digest, ct);
        await ShelfOpen.UpdateAsync(_ => false, ct);
        await ReportOpen.UpdateAsync(_ => false, ct);
        await ActOpen.UpdateAsync(_ => false, ct);
        await NewSessionOpen.UpdateAsync(_ => false, ct);
        await InboxOpen.UpdateAsync(_ => false, ct);
        await OpenCardId.UpdateAsync(_ => "", ct);
        await DigestOpen.UpdateAsync(_ => true, ct);
    }

    /// <summary>Done reading: the next digest starts from now.</summary>
    public async ValueTask MarkDigestRead(CancellationToken ct)
    {
        await Settings.SaveAsync(DigestSettings.Section, new DigestSettings { LastRead = Time.GetUtcNow() }, ct);
        await DigestOpen.UpdateAsync(_ => false, ct);
    }

    /// <summary>Closes the digest without marking it read.</summary>
    public async ValueTask CloseDigest(CancellationToken ct) => await DigestOpen.UpdateAsync(_ => false, ct);

    /// <summary>Opens the card a digest line is about.</summary>
    public async ValueTask OpenDigestCard(string id, CancellationToken ct)
    {
        await DigestOpen.UpdateAsync(_ => false, ct);
        await OpenCard(id, ct);
    }

    /// <summary>True while the kill switch holds triggers: the board says so, with Resume.</summary>
    public IFeed<bool> TriggersPaused => AutopilotNow.Select(a => a.Triggers.IsPaused);

    /// <summary>What holds triggers, in a line.</summary>
    public IFeed<string> TriggersPausedText => AutopilotNow.Select(a => a.Triggers.IsPaused
        ? $"Triggers are paused by {a.Triggers.PausedBy}{(a.Queue.IsEmpty ? "" : $", and {a.Queue.Count} waiting stay waiting")}. Nothing new starts on its own until you resume."
        : "");

    /// <summary>Resumes triggers after the kill switch.</summary>
    public async ValueTask ResumeTriggers(CancellationToken ct)
    {
        var result = await Runtime.Link.SendAsync(new ResumeTriggersCommand(), ct);
        await StopAllMessage.UpdateAsync(_ => result.Message, ct);
    }

    /// <summary>How the kill switch went.</summary>
    public IState<string> StopAllMessage => State<string>.Value(this, () => "");

    // ── The approvals inbox ─────────────────────────────────────────────────────

    /// <summary>True while the inbox shows in the side panel.</summary>
    public IState<bool> InboxOpen => State<bool>.Value(this, () => false);

    /// <summary>Every decision waiting on the host, most urgent first.</summary>
    private IFeed<IImmutableList<Approval>> WaitingApprovals => Feed.AsyncEnumerable(WatchApprovals);

    /// <summary>The decisions in the inbox.</summary>
    public IListFeed<Approval> Approvals => WaitingApprovals.AsListFeed();

    /// <summary>True when nothing waits for a decision.</summary>
    public IFeed<bool> InboxIsEmpty => WaitingApprovals.Select(a => a.Count == 0);

    /// <summary>The inbox button: how many decisions wait.</summary>
    public IFeed<string> InboxText => WaitingApprovals.Select(a => a.Count == 0 ? "Inbox" : $"Inbox ({a.Count})");

    /// <summary>Opens the inbox, or closes it.</summary>
    public async ValueTask ToggleInbox(CancellationToken ct)
    {
        var open = !(await InboxOpen);
        if (open)
        {
            await ShelfOpen.UpdateAsync(_ => false, ct);
            await ReportOpen.UpdateAsync(_ => false, ct);
            await ActOpen.UpdateAsync(_ => false, ct);
            await NewSessionOpen.UpdateAsync(_ => false, ct);
            await OpenCardId.UpdateAsync(_ => "", ct);
        }

        await InboxOpen.UpdateAsync(_ => open, ct);
    }

    /// <summary>Closes the inbox; never opens it, however late it runs.</summary>
    public async ValueTask CloseInbox(CancellationToken ct) => await InboxOpen.UpdateAsync(_ => false, ct);

    /// <summary>Approves a waiting step: the agent goes ahead.</summary>
    public async ValueTask Approve(string approvalId, CancellationToken ct) => await Decide(approvalId, true, ct);

    /// <summary>Denies a waiting step: the agent is told no.</summary>
    public async ValueTask Deny(string approvalId, CancellationToken ct) => await Decide(approvalId, false, ct);

    /// <summary>How the last decision went.</summary>
    public IState<string> InboxMessage => State<string>.Value(this, () => "");

    private async ValueTask Decide(string approvalId, bool allow, CancellationToken ct)
    {
        var result = await Runtime.Link.SendAsync(new DecideCommand(approvalId, allow), ct);
        await InboxMessage.UpdateAsync(_ => result.Message, ct);
    }

    private async IAsyncEnumerable<IImmutableList<Approval>> WatchApprovals([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, ImmutableList<Approval> e) => changes.Writer.TryWrite(true);
        Runtime.Board.ApprovalsChanged += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                yield return Runtime.Board.Approvals;
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Runtime.Board.ApprovalsChanged -= OnChanged;
        }
    }

    /// <summary>True while the form for a new session is open.</summary>
    public IState<bool> NewSessionOpen => State<bool>.Value(this, () => false);

    /// <summary>True where this app can start sessions itself (the desktop that runs the agents), unless it may only look.</summary>
    public IFeed<bool> CanStartSessions => CanAct.Select(can => can && Starter.IsSupported);

    /// <summary>
    /// False on a teammate's read-only view: nothing here can answer, approve, steer, start or stop anything, so
    /// those controls are hidden. The host refuses them either way.
    /// </summary>
    public IFeed<bool> CanAct => Feed.AsyncEnumerable(WatchCanAct);

    /// <summary>True on a teammate's read-only view.</summary>
    public IFeed<bool> IsReadOnlyView => CanAct.Select(can => !can);

    private async IAsyncEnumerable<bool> WatchCanAct([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, EventArgs e) => changes.Writer.TryWrite(true);
        Companion.Changed += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                yield return !(Runtime.IsCompanion && Companion.IsReadOnly);
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Companion.Changed -= OnChanged;
        }
    }

    /// <summary>The repositories the recent sessions worked in, most recent first, to pick from.</summary>
    public IListFeed<string> Repositories => Sessions.Select(cards => (IImmutableList<string>)cards
        .Where(c => c.Folder.Length > 0)
        .OrderByDescending(c => c.LastActivity)
        .Select(c => SessionRules.RepositoryOf(c.Folder))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(r => Runtime.IsSample || !Runtime.IsHost || Directory.Exists(r))
        .Take(8)
        .ToImmutableList()).AsListFeed();

    /// <summary>The repository the new session starts in.</summary>
    public IState<string> NewRepository => State<string>.Value(this, () => "");

    /// <summary>What the new session should do; its first prompt.</summary>
    public IState<string> NewTask => State<string>.Value(this, () => "");

    /// <summary>The new session's branch; blank for one named after the task.</summary>
    public IState<string> NewBranch => State<string>.Value(this, () => "");

    /// <summary>The branch a blank branch box stands for.</summary>
    public IFeed<string> SuggestedBranch => NewTask.Select(task => Worktrees.BranchFor(task ?? ""));

    /// <summary>How the last start went.</summary>
    public IState<string> NewSessionMessage => State<string>.Value(this, () => "");

    /// <summary>Opens the form for a new session, in the open card's repository when there is one.</summary>
    public async ValueTask OpenNewSession(CancellationToken ct)
    {
        var details = await Details;
        if (details is not null && details.Card.Folder.Length > 0)
        {
            await NewRepository.UpdateAsync(_ => SessionRules.RepositoryOf(details.Card.Folder), ct);
        }
        else if (string.IsNullOrWhiteSpace(await NewRepository) && (await Repositories)?.FirstOrDefault() is { } recent)
        {
            await NewRepository.UpdateAsync(_ => recent, ct);
        }

        await CloseDetails(ct);
        await ForgetTicket(ct);
        await ReportOpen.UpdateAsync(_ => false, ct);
        await ShelfOpen.UpdateAsync(_ => false, ct);
        await ActOpen.UpdateAsync(_ => false, ct);
        await NewSessionMessage.UpdateAsync(_ => "", ct);
        await NewSessionOpen.UpdateAsync(_ => true, ct);
    }

    // ── Starting work on a ticket ──────────────────────────────────────────────

    /// <summary>The feed item the form was filled from, if it was; told when its work starts.</summary>
    public IState<FeedItem> StartedFrom => State<FeedItem>.Empty(this);

    /// <summary>The sessions already working on that ticket, to go to instead of starting another.</summary>
    public IState<IImmutableList<SessionCard>> TicketSessions =>
        State<IImmutableList<SessionCard>>.Value(this, () => (IImmutableList<SessionCard>)ImmutableList<SessionCard>.Empty);

    /// <summary>True when the ticket already has a session.</summary>
    public IFeed<bool> HasTicketSessions => TicketSessions.Select(s => s is { Count: > 0 });

    /// <summary>A branch that already exists for the work: found for the ticket, or reported by a start.</summary>
    public IState<string> ExistingBranch => State<string>.Value(this, () => "");

    /// <summary>The existing branch as one line: where it is checked out, or that only origin has it.</summary>
    public IState<string> ExistingBranchText => State<string>.Value(this, () => "");

    /// <summary>True when the form offers to start on the existing branch.</summary>
    public IFeed<bool> HasExistingBranch => ExistingBranch.Select(b => !string.IsNullOrEmpty(b));

    /// <summary>True when the plain Start button shows: no existing branch to choose about.</summary>
    public IFeed<bool> NoExistingBranch => ExistingBranch.Select(b => string.IsNullOrEmpty(b));

    private async ValueTask ForgetTicket(CancellationToken ct)
    {
        await StartedFrom.UpdateAsync(_ => null!, ct);
        await TicketSessions.UpdateAsync(_ => ImmutableList<SessionCard>.Empty, ct);
        await ExistingBranch.UpdateAsync(_ => "", ct);
        await ExistingBranchText.UpdateAsync(_ => "", ct);
    }

    /// <summary>
    /// Looks for work already under way on the item: sessions tied to its ticket, and branches named after
    /// its key in the repository the form starts in.
    /// </summary>
    private async ValueTask FindExistingWork(FeedItem item, string repository, CancellationToken ct)
    {
        var all = await AllSessions ?? ImmutableList<SessionCard>.Empty;
        var archive = await Archived ?? SessionArchive.Empty;
        var sessions = SessionArchive.Mark(all, archive)
            .Where(c => !c.IsArchived && TicketLinks.WorksOn(c, item))
            .OrderByDescending(c => c.LastActivity)
            .ToImmutableList();
        await TicketSessions.UpdateAsync(_ => (IImmutableList<SessionCard>)sessions, ct);

        var branches = Source is SampleSessionSource || !Directory.Exists(repository)
            ? []
            : await Task.Run(() => Worktrees.FindFor(repository, item.Key), ct);
        var branch = branches.OrderBy(b => b.IsRemoteOnly).ThenBy(b => b.Folder is null).FirstOrDefault();
        await ExistingBranch.UpdateAsync(_ => branch?.Name ?? "", ct);
        await ExistingBranchText.UpdateAsync(_ => branch?.Text ?? "", ct);
    }

    /// <summary>
    /// Turns a feed item into work: the New session form, filled in with the item's text as the task
    /// (with a link back to it), a branch named after its key, and the scope's repository when it has one.
    /// </summary>
    public async ValueTask StartWorkOn(FeedItem item, CancellationToken ct)
    {
        if (item is null)
        {
            return;
        }

        var scope = await Scope;
        if (scope?.Repositories.FirstOrDefault() is { Length: > 0 } repository)
        {
            await NewRepository.UpdateAsync(_ => BoardScope.Expand(repository), ct);
        }
        else if (string.IsNullOrWhiteSpace(await NewRepository) && (await Repositories)?.FirstOrDefault() is { } recent)
        {
            await NewRepository.UpdateAsync(_ => recent, ct);
        }

        await NewTask.UpdateAsync(_ => WorkLink.TaskFor(item.KeyText.Length > 0 ? item.KeyText : item.Key, item.Title, item.Body, item.Url), ct);
        await NewBranch.UpdateAsync(_ => WorkLink.BranchFor(item.Key, item.Title), ct);
        await CloseDetails(ct);
        await ForgetTicket(ct);
        await StartedFrom.UpdateAsync(_ => item, ct);
        await MarkSeen(item, ct);
        await ShelfOpen.UpdateAsync(_ => false, ct);
        await ReportOpen.UpdateAsync(_ => false, ct);
        await ActOpen.UpdateAsync(_ => false, ct);
        await NewSessionMessage.UpdateAsync(_ => "", ct);
        await NewSessionOpen.UpdateAsync(_ => true, ct);
        await FindExistingWork(item, await NewRepository ?? "", ct);
    }

    /// <summary>Closes the form for a new session.</summary>
    public async ValueTask CloseNewSession(CancellationToken ct) =>
        await NewSessionOpen.UpdateAsync(_ => false, ct);

    /// <summary>Picks one of the recent repositories.</summary>
    public async ValueTask PickRepository(string repository, CancellationToken ct) =>
        await NewRepository.UpdateAsync(_ => repository, ct);

    /// <summary>
    /// Makes the branch and worktree and starts the agent there. Its card appears once the agent is up. When
    /// the branch exists already, nothing starts: the form offers that branch, or a new one.
    /// </summary>
    public async ValueTask StartSession(CancellationToken ct) =>
        await Start(BranchUse.Ask, await NewBranch, ct);

    /// <summary>Starts on the branch that already exists for the work.</summary>
    public async ValueTask StartOnExistingBranch(CancellationToken ct) =>
        await Start(BranchUse.Existing, await ExistingBranch, ct);

    /// <summary>Starts on a second branch, with a free name, though one already exists.</summary>
    public async ValueTask StartOnNewBranch(CancellationToken ct) =>
        await Start(BranchUse.NewName, await NewBranch, ct);

    private async ValueTask Start(BranchUse use, string? branch, CancellationToken ct)
    {
        var request = new NewSessionRequest(await NewRepository ?? "", await NewTask ?? "", branch) { Use = use };
        await NewSessionMessage.UpdateAsync(_ => "Starting…", ct);
        var result = await Starter.StartAsync(request, ct);
        if (!result.Succeeded)
        {
            if (result.ExistingBranch is { Length: > 0 } existing)
            {
                await ExistingBranch.UpdateAsync(_ => existing, ct);
                await ExistingBranchText.UpdateAsync(_ => existing, ct);
            }

            await NewSessionMessage.UpdateAsync(_ => result.Message, ct);
            return;
        }

        // The ticket moves to In Progress, and the form says whether it did.
        var message = result.Message;
        if (await StartedFrom is { } item && await Hub.MarkStartedAsync(item, ct) is { } marked)
        {
            message = $"{message}\n{marked.Message}";
        }

        await NewSessionMessage.UpdateAsync(_ => message, ct);
        await NewTask.UpdateAsync(_ => "", ct);
        await NewBranch.UpdateAsync(_ => "", ct);
        await ForgetTicket(ct);
    }

    /// <summary>Closes the details and goes back to the board.</summary>
    public async ValueTask CloseDetails(CancellationToken ct) =>
        await OpenCardId.UpdateAsync(_ => "", ct);

    /// <summary>Takes a card off the board, and closes its details when they are open.</summary>
    public async ValueTask ArchiveCard(string id, CancellationToken ct)
    {
        await Archived.UpdateAsync(a => a is null ? null : SessionArchive.Archive(a, id, Time.GetUtcNow()), ct);
        await SaveArchive(ct);
        if (!(await ShowArchived) && await OpenCardId == id)
        {
            await CloseDetails(ct);
        }
    }

    /// <summary>
    /// One click on a finished card: removes its worktree on the host, then archives it here. When the worktree has
    /// unfinished work, neither happens, and the message says why.
    /// </summary>
    public async ValueTask TidyUpAndArchive(string id, CancellationToken ct)
    {
        await ActionMessage.UpdateAsync(_ => "Tidying up…", ct);
        var result = await Runtime.Link.SendAsync(new TidyUpCommand(id), ct);
        if (result.Succeeded)
        {
            await ArchiveCard(id, ct);
            await StopAllMessage.UpdateAsync(_ => $"{result.Message} Archived.", ct);
        }

        await ActionMessage.UpdateAsync(_ => result.Succeeded ? $"{result.Message} Archived." : result.Message, ct);
    }

    /// <summary>A warning from the host's housekeeping (low disk space, too many agents); blank when all is well.</summary>
    public IFeed<string> HousekeepingWarning => AutopilotNow.Select(a => a.Housekeeping.WarningsText);

    /// <summary>True when the host warns about disk space or agents.</summary>
    public IFeed<bool> HasHousekeepingWarning => AutopilotNow.Select(a => a.Housekeeping.HasWarnings);

    /// <summary>Puts an archived card back on the board.</summary>
    public async ValueTask RestoreCard(string id, CancellationToken ct)
    {
        await Archived.UpdateAsync(a => a is null ? null : SessionArchive.Restore(a, id, Time.GetUtcNow()), ct);
        await SaveArchive(ct);
    }

    /// <summary>Shows the archived cards on the board, or hides them again.</summary>
    public async ValueTask ToggleShowArchived(CancellationToken ct) =>
        await ShowArchived.UpdateAsync(show => !show, ct);

    private async ValueTask SaveArchive(CancellationToken ct)
    {
        if (await Archived is { } archive)
        {
            await ArchiveStore.SaveAsync(SessionArchive.Prune(archive, Time.GetUtcNow()), ct);
        }
    }

    /// <summary>Folds a project's lane, or unfolds it.</summary>
    public async ValueTask ToggleLane(string project, CancellationToken ct) =>
        await Folded.UpdateAsync(set => set is null ? null : set.Contains(project) ? set.Remove(project) : set.Add(project), ct);

    /// <summary>Folds every lane.</summary>
    public async ValueTask FoldAll(CancellationToken ct)
    {
        var lanes = await Lanes;
        await Folded.UpdateAsync(set => set?.Union(lanes?.Select(l => l.Project) ?? []), ct);
    }

    /// <summary>Unfolds every lane.</summary>
    public async ValueTask UnfoldAll(CancellationToken ct) =>
        await Folded.UpdateAsync(set => set?.Clear(), ct);

    /// <summary>Empties the search box.</summary>
    public async ValueTask ClearSearch(CancellationToken ct) =>
        await Search.UpdateAsync(_ => "", ct);

    // ── Acting on a session ─────────────────────────────────────────────────────

    /// <summary>The reply typed for the open session.</summary>
    public IState<string> ReplyText => State<string>.Value(this, () => "");

    /// <summary>How the last action on a session went.</summary>
    public IState<string> ActionMessage => State<string>.Value(this, () => "");

    /// <summary>
    /// True when the open session can only be answered in Claude Desktop: it belongs there and a reply from here can't
    /// reach it. The reply box makes way for Open in Claude Desktop, so a reply never picks it up in a terminal.
    /// </summary>
    public IFeed<bool> AnswersInDesktopOnly =>
        Feed.Combine(Marked, OpenCardId).Select(x => x.Item1.FirstOrDefault(c => c.Id == x.Item2)?.AnswersInDesktopOnly == true);

    /// <summary>True when the reply box shows: you can act, and a reply from here can reach the open session or pick it up again.</summary>
    public IFeed<bool> ShowsReplyBar => Feed.Combine(CanAct, AnswersInDesktopOnly).Select(x => x.Item1 && !x.Item2);

    /// <summary>True when the details say to answer the open session in Claude Desktop instead.</summary>
    public IFeed<bool> ShowsAnswerInDesktop => Feed.Combine(CanAct, AnswersInDesktopOnly).Select(x => x.Item1 && x.Item2);

    /// <summary>Opens the open card's session in Claude Desktop, to answer it there.</summary>
    public async ValueTask AnswerInDesktop(CancellationToken ct) => await OpenOpenCardInDesktop(ct);

    /// <summary>Sends the reply to the open session's agent, on the desktop.</summary>
    public async ValueTask SendReply(CancellationToken ct)
    {
        var id = await OpenCardId ?? "";
        var text = await ReplyText ?? "";
        if (id.Length == 0)
        {
            return;
        }

        await ActionMessage.UpdateAsync(_ => "Sending…", ct);
        var result = await Runtime.Link.SendAsync(new ReplyCommand(id, text), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded)
        {
            await ReplyText.UpdateAsync(_ => "", ct);
        }
    }

    /// <summary>Redirects the open session: the agent gets the typed text at its next step.</summary>
    public async ValueTask SteerSession(CancellationToken ct)
    {
        var id = await OpenCardId ?? "";
        if (id.Length == 0)
        {
            return;
        }

        var result = await Runtime.Link.SendAsync(new SteerCommand(id, await ReplyText ?? ""), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded)
        {
            await ReplyText.UpdateAsync(_ => "", ct);
        }
    }

    /// <summary>Approves the open session's work and merges its pull request.</summary>
    public async ValueTask ApproveAndMerge(string id, CancellationToken ct)
    {
        await ActionMessage.UpdateAsync(_ => "Merging…", ct);
        var result = await Runtime.Link.SendAsync(new ReviewCommand(id, Approve: true), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
    }

    /// <summary>Sends the open session's work back to its agent with what you typed in the reply box; its session resumes with it.</summary>
    public async ValueTask SendBack(CancellationToken ct)
    {
        var id = await OpenCardId ?? "";
        if (id.Length == 0)
        {
            return;
        }

        var result = await Runtime.Link.SendAsync(new ReviewCommand(id, Approve: false, await ReplyText ?? ""), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded)
        {
            await ReplyText.UpdateAsync(_ => "", ct);
        }
    }

    /// <summary>Your go-ahead for a session that summarized new work: it carries on with the step it suggested.</summary>
    public async ValueTask GoAhead(string id, CancellationToken ct)
    {
        var result = await Runtime.Link.SendAsync(new GoAheadCommand(id), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
    }

    /// <summary>Stops the open session's agent.</summary>
    public async ValueTask InterruptSession(CancellationToken ct)
    {
        var id = await OpenCardId ?? "";
        if (id.Length > 0)
        {
            var result = await Runtime.Link.SendAsync(new InterruptCommand(id), ct);
            await ActionMessage.UpdateAsync(_ => result.Message, ct);
        }
    }

    /// <summary>The host's status: Away mode, and whether answers reach the agents.</summary>
    private IFeed<HostStatus> HostState => Feed.AsyncEnumerable(WatchHostStatus);

    /// <summary>The label of the Away button.</summary>
    public IFeed<string> AwayText => HostState.Select(s => s.Away ? "Away: on" : "Away");

    /// <summary>Turns Away mode on or off, on the host.</summary>
    public async ValueTask ToggleAway(CancellationToken ct)
    {
        var wasAway = Runtime.Board.Status.Away;
        var result = await Runtime.Link.SendAsync(new AwayCommand(!wasAway), ct);
        await ActionMessage.UpdateAsync(_ => result.Message, ct);
        if (wasAway && result.Succeeded)
        {
            // Back at the desk: what happened while you were away comes first.
            await OpenDigest(ct);
        }
    }

    private async IAsyncEnumerable<HostStatus> WatchHostStatus([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, HostStatus e) => changes.Writer.TryWrite(true);
        Runtime.Board.StatusChanged += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                yield return Runtime.Board.Status;
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Runtime.Board.StatusChanged -= OnChanged;
        }
    }

    // ── The link to the host ────────────────────────────────────────────────────

    /// <summary>True when this board is a companion's, reading a host elsewhere.</summary>
    public bool IsCompanion => Runtime.IsCompanion;

    /// <summary>True when this board is the host's own.</summary>
    public bool IsHost => Runtime.IsHost;

    /// <summary>True when the feed's connections are kept on this machine.</summary>
    public bool HasConnections => Runtime.IsOnThisMachine;

    /// <summary>On a companion: which host it reads, and whether it is connected right now.</summary>
    public IFeed<string> LinkText => Feed.AsyncEnumerable(WatchLink);

    private async IAsyncEnumerable<string> WatchLink([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, EventArgs e) => changes.Writer.TryWrite(true);
        Companion.Changed += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                yield return Runtime.IsCompanion ? Companion.Status.Text : "";
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Companion.Changed -= OnChanged;
        }
    }

    /// <summary>Opens Settings.</summary>
    public async ValueTask OpenSettings(CancellationToken ct) =>
        await Navigator.NavigateViewModelAsync<SettingsModel>(this, cancellation: ct);

    /// <summary>Opens the Autopilot screen: triggers, limits and guardrails on the host.</summary>
    public async ValueTask OpenAutopilot(CancellationToken ct) =>
        await Navigator.NavigateViewModelAsync<AutopilotModel>(this, cancellation: ct);

    /// <summary>Light and dark don't apply while high contrast is on: the system's colours are used then.</summary>
    public bool ShowsThemeSwitch => !SystemDisplay.Current.HighContrast;

    /// <summary>Switches between the light and dark themes.</summary>
    public async ValueTask ToggleTheme() =>
        await Theme.SetThemeAsync(Theme.IsDark ? AppTheme.Light : AppTheme.Dark);

    private static IImmutableSet<string> NoLanesFolded() => ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

    private static async IAsyncEnumerable<IImmutableList<SessionCard>> Watch(
        ISessionSource source, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var list in source.WatchAsync(ct))
        {
            yield return list.ToImmutableList();
        }
    }
}
