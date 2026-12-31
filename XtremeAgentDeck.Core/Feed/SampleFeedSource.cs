namespace XtremeAgentDeck.Core.Feed;

using Board = XtremeAgentDeck.Core.Board;

/// <summary>Made-up tickets for screenshots and demos. The keys, people and tasks are fictional.</summary>
public sealed class SampleFeedSource(TimeProvider time) : IFeedSource, ITicketDirectory, IIssueFiler, IFeedActions
{
    // The made-up items are dated from when the source was made, so they keep their times, like real ones.
    private readonly DateTimeOffset _made = time.GetUtcNow();

    private readonly SampleActions _actions = new(time, new FeedItemActions("Comment", true, true, false, ["To Do", "In Progress", "In Review"]));

    public ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct) => ValueTask.FromResult(_actions.For(item));

    public ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct) => ValueTask.FromResult(_actions.Act(item, request));

    private readonly System.Collections.Concurrent.ConcurrentQueue<FeedItem> _reported = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<FeedItem> _arrived = new();

    /// <summary>
    /// A new sample ticket arrives, assigned to you, as if someone had just filed it: for showing triggers in a demo.
    /// It carries the start rule's label, so the sample rules pick it up when triggers are on.
    /// </summary>
    /// <param name="summarize">True for a ticket labelled for the sample summarize rule instead.</param>
    public FeedItem Arrive(bool summarize = false)
    {
        var n = _arrived.Count + 1;
        var key = $"DECK-{60 + n}";
        var title = summarize ? "Approvals inbox at phone width" : n == 1 ? "Show the daily spend in the header" : $"Sample ticket {n} that arrived just now";
        var item = new FeedItem($"sample:{key}", Name, key, title, "Ana Ruiz", time.GetUtcNow(), FeedReasons.AssignedToYou)
        {
            Url = Board.SampleSessionSource.TicketSite + key,
            Status = "To Do",
            Body = summarize
                ? "Every permission prompt from every session in one list on the phone, answered with one tap."
                : "Show today's spend next to the limit, so you see it before it stops anything.",
            IsMine = true,
            Labels = [summarize ? "summarize" : Automation.TriggerRule.DefaultStartLabel],
        };
        _arrived.Enqueue(item);
        return item;
    }

    /// <summary>
    /// Files a made-up ticket for the report, in the project it names (DECK when it names none), with its labels: it
    /// shows in the sample feed, ready to start work on.
    /// </summary>
    public ValueTask<IssueFiled> FileAsync(IssueReport report, CancellationToken ct)
    {
        var project = report.Project.Trim().ToUpperInvariant() is { Length: > 0 } chosen ? chosen : "DECK";
        var key = $"{project}-{50 + _reported.Count}";
        _reported.Enqueue(new FeedItem($"sample:{key}", Name, key, report.Title, "You", time.GetUtcNow(), FeedReasons.Open)
        {
            Url = Board.SampleSessionSource.TicketSite + key,
            Status = "To Do",
            Body = report.WhatHappened,
            Labels = report.Labels ?? [],
        });
        var message = report.FromSession ? $"Created {key}." : $"Filed {key}. It shows in the feed, ready to start work on.";
        return ValueTask.FromResult(new IssueFiled(true, message, key, Board.SampleSessionSource.TicketSite + key));
    }

    // Made-up epics, and where the sample sessions' tickets stand.
    private static readonly Dictionary<string, (string Title, string Status, string Epic)> Tickets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DECK-12"] = ("Feed panel beside the board", "In Progress", "DECK-3"),
        ["DECK-14"] = ("Keep tokens in the system's secure store", "In Progress", "DECK-3"),
        ["DECK-17"] = ("Arrow keys move between cards", "In Progress", "DECK-1"),
        ["DECK-21"] = ("Settings page with Connections", "In Progress", "DECK-3"),
        ["DECK-23"] = ("Pair a phone with the host", "In Progress", "DECK-2"),
        ["DECK-26"] = ("Turn a ticket into agent work", "In Review", "DECK-3"),
        ["DECK-29"] = ("Publish the relay image", "In Progress", "DECK-2"),
        ["DECK-31"] = ("Encrypt messages end to end", "In Review", "DECK-2"),
        ["DECK-33"] = ("Keep unchanged cards on screen when the board updates", "Done", "DECK-1"),
        ["DECK-35"] = ("Focus the board on one scope", "Done", "DECK-1"),
    };

    private static readonly Dictionary<string, string> Epics = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DECK-1"] = "The board",
        ["DECK-2"] = "Remote",
        ["DECK-3"] = "The feed",
    };

    public ValueTask<IReadOnlyList<TicketRef>> LookupAsync(IReadOnlyCollection<string> keys, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<TicketRef>>([.. keys
            .Where(Tickets.ContainsKey)
            .Select(k => (Key: k.ToUpperInvariant(), Ticket: Tickets[k]))
            .Select(x => new TicketRef(x.Key)
            {
                Title = x.Ticket.Title,
                Status = x.Ticket.Status,
                IsDone = x.Ticket.Status == "Done",
                Url = Board.SampleSessionSource.TicketSite + x.Key,
                EpicKey = x.Ticket.Epic,
                EpicTitle = Epics[x.Ticket.Epic],
            })]);

    public string Id => "sample";

    public string Name => "Tickets";

    public TimeSpan PollInterval => TimeSpan.FromMinutes(5);

    public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        var now = _made;
        FeedItem Ticket(string key, string title, string who, int minutesAgo, string reason, string status, string body, params string[] labels) =>
            new($"sample:{key}", Name, key, title, who, now.AddMinutes(-minutesAgo), reason)
            {
                Url = Board.SampleSessionSource.TicketSite + key,
                Status = status,
                Body = body,
                IsMine = reason == FeedReasons.AssignedToYou,
                Labels = [.. labels],
            };

        return ValueTask.FromResult(new FeedFetch([.. _actions.Apply(
        [
            .. _reported,
            .. _arrived,
            Ticket("DECK-38", "Outlook inbox as a feed source", "Ana Ruiz", 12, "Assigned to you", "To Do",
                "Show the emails that need you in the feed, next to the tickets, and let an email start a session like a ticket does.", "agent-ok"),
            Ticket("DECK-26", "Turn a ticket into agent work", "Sam Lee", 55, "Changed", "In Review",
                "Pick a ticket in the feed and press Start work: the agent gets a branch of its own, the ticket as its task, and its card links back."),
            Ticket("DECK-23", "Pair a phone with the host", "Kim Tan", 60 * 5, "Changed", "In Progress",
                "Show a code on the host, type it on the phone, and keep the two paired through the relay."),
            Ticket("DECK-40", "Approvals inbox on the phone", "Ana Ruiz", 60 * 20, "Assigned to you", "To Do",
                "Every permission prompt from every session in one list, answered with one tap.", "summarize"),
            Ticket("DECK-41", "Shelf for long-running sessions", "Kim Tan", 60 * 30, "Changed", "To Do",
                "Keep a session that runs for weeks off the board without archiving it, and show when it needs you."),
            Ticket("DECK-44", "Search and filter the feed", "Unassigned", 60 * 24 * 9, "Open", "To Do",
                "Filter the feed by source and by unread, with the same search box as the board."),
            Ticket("DECK-45", "Report an issue from inside the app", "Sam Lee", 60 * 24 * 12, "Open", "To Do",
                "One step from the app files a ticket with what happened, the version and the screen."),
        ])]));
    }
}
