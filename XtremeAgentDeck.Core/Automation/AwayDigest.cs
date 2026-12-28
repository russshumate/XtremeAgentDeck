using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>One line of the digest, and the card it is about when there is one.</summary>
/// <param name="Text">What: the session's title, or what happened.</param>
/// <param name="Detail">Why, or how: its report, its pull request, its question.</param>
/// <param name="SessionId">The card to open, when the line is about one.</param>
public sealed record DigestItem(string Text, string Detail, string SessionId = "")
{
    public bool HasDetail => Detail.Length > 0;

    public bool HasCard => SessionId.Length > 0;
}

/// <summary>One part of the digest: its heading and its lines.</summary>
public sealed record DigestSection(string Title, ImmutableList<DigestItem> Items, string EmptyText)
{
    public int Count => Items.Count;

    public bool IsEmpty => Items.IsEmpty;

    public string Heading => IsEmpty ? Title : $"{Title} ({Count})";
}

/// <summary>
/// "While you were away": what finished, what shipped, what is stuck and why, and what needs you first, in that order.
/// Built from the board as it is, the decisions waiting, and what the autopilot logged since you last looked.
/// </summary>
public sealed record AwayDigest(DateTimeOffset Since, DigestSection Finished, DigestSection Shipped, DigestSection Stuck, DigestSection NeedsYou)
{
    /// <summary>The four parts, in the order you read them.</summary>
    public ImmutableList<DigestSection> Sections => [Finished, Shipped, Stuck, NeedsYou];

    public bool IsEmpty => Sections.All(s => s.IsEmpty);

    /// <summary>How many lines in all.</summary>
    public int Count => Sections.Sum(s => s.Count);

    /// <summary>"Since 18:05: 2 finished, 1 shipped, 1 stuck, 3 need you."</summary>
    public string Headline(DateTimeOffset now) =>
        $"Since {SinceText(now)}: {Finished.Count} finished, {Shipped.Count} shipped, {Stuck.Count} stuck, {NeedsYou.Count} need{(NeedsYou.Count == 1 ? "s" : "")} you.";

    private string SinceText(DateTimeOffset now)
    {
        var local = Since.ToLocalTime();
        return now.ToLocalTime().Date == local.Date ? local.ToString("HH:mm") : local.ToString("MMM d, HH:mm");
    }

    /// <summary>Builds the digest of everything since a moment.</summary>
    public static AwayDigest Build(DateTimeOffset since, DateTimeOffset now, IReadOnlyList<SessionCard> cards, IReadOnlyList<Approval> approvals, IReadOnlyList<AutopilotEvent> events)
    {
        var recent = events.Where(e => e.At >= since).OrderBy(e => e.At).ToList();

        // What finished: sessions that ended since, with how they said it went.
        var finished = cards
            .Where(c => c.LastActivity >= since && !c.IsQueued && !c.IsArchived
                && (c.Status is SessionStatus.ReadyToReview or SessionStatus.ReadyToArchive || (c.Status == SessionStatus.NeedsYou && c.Wait == WaitKind.TurnEnded && c.HasReport)))
            .OrderBy(c => c.LastActivity)
            .Select(c => new DigestItem(c.Title, c.HasReport ? c.ReportText : c.Detail, c.Id))
            .ToImmutableList();

        // What shipped: merges, deployments and tickets closed, as they happened.
        var shipped = recent.Where(e => e.Kind == AutopilotEvent.Shipped)
            .Select(e => new DigestItem(e.Line, e.Title))
            .DistinctBy(i => i.Text)
            .ToImmutableList();

        // What is stuck, and why: blocked reports, failed checks, work that couldn't start or waits, pauses.
        var stuck = ImmutableList.CreateBuilder<DigestItem>();
        foreach (var card in cards.Where(c => !c.IsArchived))
        {
            if (card.Report == WorkReport.Blocked)
            {
                stuck.Add(new(card.Title, card.ReportText, card.Id));
            }
            else if (card.ProgressNeedsAttention)
            {
                stuck.Add(new(card.Title, card.ProgressText, card.Id));
            }
            else if (card.IsQueued && card.LastActivity < now.AddMinutes(-30))
            {
                stuck.Add(new(card.Title, "Still waiting for a free slot", card.Id));
            }
        }

        foreach (var e in recent.Where(e => e.Kind is AutopilotEvent.Failed or AutopilotEvent.Paused))
        {
            stuck.Add(new(e.Key.Length > 0 ? $"{e.Key}: {e.Title}" : e.Title.Length > 0 ? e.Title : "Autopilot", e.Text));
        }

        // What needs you first: the decisions waiting, most urgent first, then the sessions waiting on you.
        var needsYou = ImmutableList.CreateBuilder<DigestItem>();
        foreach (var approval in ApprovalRanking.Rank(approvals))
        {
            needsYou.Add(new(approval.Title.Length > 0 ? approval.Title : approval.Headline,
                approval.IsGuarded ? $"{approval.GuardText}: {approval.Headline}" : $"Wants to run {approval.Headline}", approval.SessionId));
        }

        var asked = approvals.Select(a => a.SessionId).ToHashSet(StringComparer.Ordinal);
        foreach (var card in BoardBuilder.Build(cards.Where(c => c.Status == SessionStatus.NeedsYou && !c.IsArchived && !asked.Contains(c.Id)), now)[0].Cards)
        {
            needsYou.Add(new(card.Title, card.AwaitsGoAhead ? "Summarized; waits for your go-ahead" : $"{card.WaitText}: {card.Detail}", card.Id));
        }

        return new AwayDigest(
            since,
            new("What finished", finished, "Nothing finished."),
            new("What shipped", shipped, "Nothing shipped."),
            new("What is stuck, and why", stuck.ToImmutable(), "Nothing is stuck."),
            new("What needs you first", needsYou.ToImmutable(), "Nothing needs you."));
    }
}

/// <summary>On this device: when you last read the digest, so the next one starts there.</summary>
public sealed record DigestSettings
{
    public const string Section = "digest";

    public DateTimeOffset? LastRead { get; init; }

    /// <summary>Where the next digest starts: when you last read one, or half a day back the first time.</summary>
    public DateTimeOffset Since(DateTimeOffset now) => LastRead ?? now.AddHours(-12);
}
