using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>
/// Outlook as a feed: not the whole inbox, only mail that needs you. That is mail flagged for follow-up, unread
/// mail addressed to you (not only copied), and mail that matches your rules (a sender, or a word in the subject).
/// It only reads.
/// </summary>
public sealed class OutlookFeedSource(OutlookConnection connection, GraphMailClient graph, TimeProvider? time = null) : IFeedSource
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public const string Flagged = "Flagged";
    public const string ToYou = "To you";
    public const string MatchesRule = "Matches a rule";

    public string Id => "outlook";

    public string Name => "Outlook";

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How far back the inbox is read for unread mail and rules.</summary>
    public int InboxDays { get; init; } = 7;

    /// <summary>The most messages read from each list.</summary>
    public int Top { get; init; } = 100;

    public async ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        try
        {
            if (await connection.GetAccessAsync(ct) is not { } access)
            {
                return FeedFetch.NotConnected;
            }

            var flagged = await graph.FlaggedAsync(access.AccessToken, Top, ct);
            var inbox = await graph.InboxSinceAsync(access.AccessToken, _time.GetUtcNow().AddDays(-InboxDays), Top, ct);
            var items = flagged.Concat(inbox)
                .GroupBy(m => m.Id, StringComparer.Ordinal)
                .Select(g => g.First())
                .Select(m => ToItem(m, access.Settings))
                .OfType<FeedItem>()
                .Where(query.Includes)
                .ToList();
            return new FeedFetch([.. items]);
        }
        catch (OutlookException e)
        {
            return FeedFetch.Failed(e.Message);
        }
    }

    /// <summary>Why a message needs you, or null when it doesn't.</summary>
    public static string? ReasonFor(MailMessage message, OutlookSettings settings)
    {
        if (message.IsFlagged)
        {
            return Flagged;
        }

        if (MatchesSender(message.FromAddress, settings) || settings.Keywords.Any(k => message.Subject.Contains(k, StringComparison.OrdinalIgnoreCase)))
        {
            return MatchesRule;
        }

        return !message.IsRead && settings.Account.Length > 0 && message.To.Contains(settings.Account, StringComparer.OrdinalIgnoreCase)
            ? ToYou
            : null;
    }

    private static bool MatchesSender(string address, OutlookSettings settings) =>
        address.Length > 0 && settings.Senders.Any(s => s.StartsWith('@')
            ? address.EndsWith(s, StringComparison.OrdinalIgnoreCase)
            : address.Equals(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>A message as a feed item, when it needs you; null when it doesn't.</summary>
    public static FeedItem? ToItem(MailMessage message, OutlookSettings settings)
    {
        if (ReasonFor(message, settings) is not { } reason)
        {
            return null;
        }

        return new FeedItem(
            $"outlook:{message.Id}",
            "Outlook",
            "",
            message.Subject.Length > 0 ? message.Subject : "(no subject)",
            message.FromName.Length > 0 ? message.FromName : message.FromAddress,
            message.Received,
            reason)
        {
            Url = message.WebLink,
            Body = message.Preview,
            Status = message.IsFlagged ? "Flagged" : message.IsRead ? "Read" : "Unread",
            IsMine = true,
        };
    }
}

/// <summary>Made-up mail for screenshots and demos. The people and addresses are fictional.</summary>
public sealed class SampleMailSource(TimeProvider time) : IFeedSource
{
    // The made-up items are dated from when the source was made, so they keep their times, like real ones.
    private readonly DateTimeOffset _made = time.GetUtcNow();

    /// <summary>The made-up mail site the sample messages link to.</summary>
    public const string MailSite = "https://mail.example.com/message/";

    public string Id => "outlook";

    public string Name => "Outlook";

    public TimeSpan PollInterval => TimeSpan.FromMinutes(5);

    public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        var now = _made;
        FeedItem Mail(string id, string subject, string from, int minutesAgo, string reason, string status, string body) =>
            new($"outlook:{id}", Name, "", subject, from, now.AddMinutes(-minutesAgo), reason)
            {
                Url = MailSite + id,
                Body = body,
                Status = status,
                IsMine = true,
            };

        return ValueTask.FromResult(new FeedFetch(
        [
            Mail("m1", "Can the phone app show the board offline?", "Lee Park", 25, OutlookFeedSource.ToYou, "Unread",
                "We'll be on a train most of Thursday. Could the board on the phone keep the last state and catch up later?"),
            Mail("m2", "Demo on Friday: which build?", "Ana Ruiz", 60 * 3, OutlookFeedSource.Flagged, "Flagged",
                "For Friday's demo, let's use the build with the feed column. Can you send the link by Thursday?"),
        ]));
    }
}
