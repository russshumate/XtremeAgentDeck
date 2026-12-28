using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>
/// Acting on made-up items, for demos: the change shows in the sample feed at once, and nothing is sent anywhere.
/// </summary>
public sealed class SampleActions(TimeProvider time, FeedItemActions offered)
{
    private readonly ConcurrentDictionary<string, Func<FeedItem, FeedItem>> _changes = new(StringComparer.Ordinal);

    /// <summary>The items with what was done to them; closed ones are finished.</summary>
    public IEnumerable<FeedItem> Apply(IEnumerable<FeedItem> items) =>
        items.Select(i => _changes.TryGetValue(i.Id, out var change) ? change(i) : i);

    public FeedItemActions For(FeedItem item) => offered with
    {
        CanAssign = offered.CanAssign && !item.IsMine,
        Statuses = [.. offered.Statuses.Where(s => !s.Equals(item.Status, StringComparison.OrdinalIgnoreCase))],
    };

    public FeedActionResult Act(FeedItem item, FeedActionRequest request)
    {
        var name = item.KeyText.Length > 0 ? item.KeyText : item.Key.Length > 0 ? item.Key : $"\u201C{item.Title}\u201D";
        var text = request.Text.Trim();
        Func<FeedItem, FeedItem>? change = null;
        string message;
        switch (request.Kind)
        {
            case FeedActionKind.Comment when text.Length == 0:
                message = "Write it first.";
                break;
            case FeedActionKind.Comment when offered.CommentLabel == "Reply":
                change = i => i with { Status = $"{i.Who}'s turn", IsMine = false, Reason = $"Replied to {i.Who}", Body = text, When = time.GetUtcNow() };
                message = $"Replied to {item.Who}. It's their turn now (sample: nothing was sent).";
                break;
            case FeedActionKind.Comment:
                change = i => i with { When = time.GetUtcNow() };
                message = $"Commented on {name} (sample: nothing was sent).";
                break;
            case FeedActionKind.AssignToMe:
                change = i => i with { IsMine = true, Reason = FeedReasons.AssignedToYou, Who = "You" };
                message = $"{name} is assigned to you (sample).";
                break;
            case FeedActionKind.SetStatus or FeedActionKind.AddLabel when text.Length > 0:
                change = i => i with { Status = text };
                message = request.Kind == FeedActionKind.SetStatus ? $"Moved {name} to {text} (sample)." : $"Labelled {name} \u201C{text}\u201D (sample).";
                break;
            case FeedActionKind.Close:
                change = i => i with { IsDone = true, Status = "Done" };
                message = $"Closed {name} (sample).";
                break;
            default:
                message = "That can't be done here.";
                break;
        }

        if (change is null)
        {
            return new FeedActionResult(false, message);
        }

        _changes.AddOrUpdate(item.Id, change, (_, earlier) => i => change(earlier(i)));
        return new FeedActionResult(true, message);
    }
}
