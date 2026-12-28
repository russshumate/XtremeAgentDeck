namespace XtremeAgentDeck.Core.Feed;

using Board = XtremeAgentDeck.Core.Board;

/// <summary>Made-up tickets for screenshots and demos. The keys, people and tasks are fictional.</summary>
public sealed class SampleFeedSource(TimeProvider time) : IFeedSource
{
    public string Id => "sample";

    public string Name => "Tickets";

    public TimeSpan PollInterval => TimeSpan.FromMinutes(5);

    public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        FeedItem Ticket(string key, string title, string who, int minutesAgo, string reason, string status, string body) =>
            new($"sample:{key}", Name, key, title, who, now.AddMinutes(-minutesAgo), reason)
            {
                Url = Board.SampleSessionSource.TicketSite + key,
                Status = status,
                Body = body,
                IsMine = reason == FeedReasons.AssignedToYou,
            };

        return ValueTask.FromResult(new FeedFetch(
        [
            Ticket("DECK-38", "Outlook inbox as a feed source", "Ana Ruiz", 12, "Assigned to you", "To Do",
                "Show the emails that need you in the feed, next to the tickets, and let an email start a session like a ticket does."),
            Ticket("DECK-26", "Turn a ticket into agent work", "Sam Lee", 55, "Changed", "In Review",
                "Pick a ticket in the feed and press Start work: the agent gets a branch of its own, the ticket as its task, and its card links back."),
            Ticket("DECK-23", "Pair a phone with the host", "Kim Tan", 60 * 5, "Changed", "In Progress",
                "Show a code on the host, type it on the phone, and keep the two paired through the relay."),
            Ticket("DECK-40", "Approvals inbox on the phone", "Ana Ruiz", 60 * 20, "Assigned to you", "To Do",
                "Every permission prompt from every session in one list, answered with one tap."),
            Ticket("DECK-41", "Shelf for long-running sessions", "Kim Tan", 60 * 30, "Changed", "To Do",
                "Keep a session that runs for weeks off the board without archiving it, and show when it needs you."),
            Ticket("DECK-44", "Search and filter the feed", "Unassigned", 60 * 24 * 9, "Open", "To Do",
                "Filter the feed by source and by unread, with the same search box as the board."),
            Ticket("DECK-45", "Report an issue from inside the app", "Sam Lee", 60 * 24 * 12, "Open", "To Do",
                "One step from the app files a ticket with what happened, the version and the screen."),
        ]));
    }
}
