namespace XtremeAgentDeck.Core.Feed;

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
                Url = $"https://tickets.example.com/browse/{key}",
                Status = status,
                Body = body,
            };

        return ValueTask.FromResult(new FeedFetch(
        [
            Ticket("SHOP-41", "Show delivery dates at checkout", "Ana Ruiz", 12, "Assigned to you", "To Do",
                "Customers want to see when an order will arrive before they pay. Show the estimated delivery date on the checkout page."),
            Ticket("SHOP-38", "Paginate the orders endpoint", "Sam Lee", 55, "Changed", "In Review",
                "The orders endpoint returns every order at once. Return pages of 50 with a cursor."),
            Ticket("BILL-9", "Retry failed webhook deliveries", "Kim Tan", 60 * 5, "Changed", "Done",
                "Webhook deliveries that fail are lost. Retry them with backoff for up to a day."),
            Ticket("SHOP-44", "Saved carts expire too soon", "Ana Ruiz", 60 * 20, "Assigned to you", "To Do",
                "Saved carts are emptied after an hour. Keep them for 30 days."),
        ]));
    }
}
