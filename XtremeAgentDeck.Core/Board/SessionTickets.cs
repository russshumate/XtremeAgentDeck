using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The tickets made from sessions, by session. The host keeps the list, so a ticket made from any device shows on the
/// session's card on every device, like the tickets found in its branch or first prompt.
/// </summary>
public static class SessionTickets
{
    /// <summary>No tickets made from sessions.</summary>
    public static IImmutableDictionary<string, ImmutableList<TicketRef>> Empty { get; } =
        ImmutableDictionary.Create<string, ImmutableList<TicketRef>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ties a ticket to a session. A ticket already tied to it is left as it was.</summary>
    public static IImmutableDictionary<string, ImmutableList<TicketRef>> Link(
        IImmutableDictionary<string, ImmutableList<TicketRef>> links, string sessionId, TicketRef ticket)
    {
        var tickets = links.TryGetValue(sessionId, out var found) ? found : [];
        return tickets.Any(t => t.Key.Equals(ticket.Key, StringComparison.OrdinalIgnoreCase))
            ? links
            : links.SetItem(sessionId, tickets.Add(ticket));
    }

    /// <summary>The cards with the tickets made from them.</summary>
    public static ImmutableList<SessionCard> Apply(IEnumerable<SessionCard> cards, IImmutableDictionary<string, ImmutableList<TicketRef>> links) =>
        [.. cards.Select(card => links.TryGetValue(card.Id, out var tickets) && !tickets.IsEmpty
            ? card with { LinkedTickets = new TicketList(tickets) }
            : card)];
}

/// <summary>Keeps the tickets made from sessions between runs.</summary>
public interface ITicketLinkStore
{
    ValueTask<IImmutableDictionary<string, ImmutableList<TicketRef>>> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(IImmutableDictionary<string, ImmutableList<TicketRef>> links, CancellationToken ct);
}

/// <summary>Keeps the tickets made from sessions in a small JSON file in the app's own data folder.</summary>
public sealed class JsonFileTicketLinkStore(string path) : ITicketLinkStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The store in the app's data folder for this user.</summary>
    public static JsonFileTicketLinkStore ForCurrentUser(string fileName = "session-tickets.json") => new(Settings.AppData.PathOf(fileName));

    public string Path { get; } = path;

    // Only what a ticket is; the rest of TicketRef is worked out from it.
    private sealed record Entry(string Key, string Title, string Url);

    public async ValueTask<IImmutableDictionary<string, ImmutableList<TicketRef>>> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return SessionTickets.Empty;
            }

            await using var stream = File.OpenRead(Path);
            var entries = await JsonSerializer.DeserializeAsync<Dictionary<string, List<Entry>>>(stream, cancellationToken: ct);
            return SessionTickets.Empty.AddRange((entries ?? []).Where(e => e.Value is not null).Select(e =>
                KeyValuePair.Create(e.Key, e.Value.Where(t => t?.Key is { Length: > 0 })
                    .Select(t => new TicketRef(t.Key) { Title = t.Title ?? "", Url = t.Url ?? "" }).ToImmutableList())));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return SessionTickets.Empty; // A damaged file only means the cards show the tickets they find themselves.
        }
    }

    public async ValueTask SaveAsync(IImmutableDictionary<string, ImmutableList<TicketRef>> links, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream,
                    links.ToDictionary(e => e.Key, e => e.Value.Select(t => new Entry(t.Key, t.Title, t.Url)).ToList()), cancellationToken: ct);
            }

            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// A ticket to make from a session, as the form holds it: prefilled from the session, and changed as you like before
/// it is created.
/// </summary>
/// <param name="Title">The ticket's summary: the session's title to start with.</param>
/// <param name="Description">Its text: the session's task and latest summary, with its branch and folder.</param>
/// <param name="Project">The project, by key; blank for the project reports go to.</param>
/// <param name="IssueType">The issue type, such as "Task".</param>
/// <param name="Labels">The labels.</param>
public sealed partial record TicketDraft(string Title, string Description, string Project, string IssueType, ImmutableList<string> Labels)
{
    /// <summary>The issue type a new ticket starts as.</summary>
    public const string DefaultIssueType = "Task";

    /// <summary>The issue types the form offers; any other can be typed.</summary>
    public static ImmutableList<string> IssueTypes { get; } = ["Task", "Bug", "Story"];

    /// <summary>The most of the latest summary a description carries.</summary>
    public const int MaxSummaryLength = 2000;

    /// <summary>
    /// The draft for a session: its title, then its task, its latest summary, its branch and its folder; the project
    /// and the labels to start with.
    /// </summary>
    public static TicketDraft For(SessionCard card, string latestSummary, string project, IEnumerable<string> labels)
    {
        var parts = new List<string>();
        var task = card.FirstPrompt.Trim();
        parts.Add(task.Length > 0 ? task : card.Title.Trim());
        var summary = latestSummary.Trim();
        if (summary.Length > 0)
        {
            parts.Add("Latest summary:\n" + (summary.Length > MaxSummaryLength ? summary[..MaxSummaryLength].TrimEnd() + "…" : summary));
        }

        var where = new List<string>();
        if (card.Branch.Trim().Length > 0)
        {
            where.Add($"Branch: {card.Branch.Trim()}");
        }

        if (card.Folder.Trim().Length > 0)
        {
            where.Add($"Folder: {card.Folder.Trim()}");
        }

        if (where.Count > 0)
        {
            parts.Add(string.Join("\n", where));
        }

        var title = card.Title.Trim();
        return new TicketDraft(title.Length > 250 ? title[..250] : title, string.Join("\n\n", parts), project.Trim().ToUpperInvariant(), DefaultIssueType, ParseLabels(string.Join(' ', labels)));
    }

    /// <summary>A blank draft, for a new ticket from the Feed: no session to fill it in from, only the labels to start with.</summary>
    public static TicketDraft Blank(string project, IEnumerable<string> labels) =>
        new("", "", project.Trim().ToUpperInvariant(), DefaultIssueType, ParseLabels(string.Join(' ', labels)));

    /// <summary>The draft with one more label, unless it has it already; the same draft for a blank label.</summary>
    public TicketDraft AddingLabel(string label) =>
        ParseLabels(label).FirstOrDefault() is { } one && !Labels.Contains(one, StringComparer.OrdinalIgnoreCase)
            ? this with { Labels = Labels.Add(one) }
            : this;

    /// <summary>
    /// The new ticket as a feed item, before its source lists it: what starting work on it needs (its key, title, text,
    /// link and labels), with the id the feed will know it by.
    /// </summary>
    public Feed.FeedItem AsFeedItem(string sourceId, string key, string url, DateTimeOffset at) =>
        new(sourceId.Length > 0 ? $"{sourceId}:{key}" : key, sourceId, key, Title.Trim(), "You", at, Feed.FeedReasons.Open)
        {
            Url = url,
            Body = Description.Trim(),
            Status = "To Do",
            Labels = Labels,
        };

    /// <summary>
    /// The labels in a text: split at spaces and commas (Jira's labels have no spaces), each once, in the order
    /// typed.
    /// </summary>
    public static ImmutableList<string> ParseLabels(string? text) =>
        [.. LabelSplit().Split(text ?? "").Select(l => l.Trim()).Where(l => l.Length > 0)
            .Select(l => l.Length > 255 ? l[..255] : l).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Labels as the form's box shows them.</summary>
    public static string LabelsText(IEnumerable<string> labels) => string.Join(", ", labels);

    /// <summary>
    /// The labels to suggest while typing: ones used lately or set as defaults, not chosen yet, matching what is being
    /// typed after the last comma or space; every one not chosen yet when nothing is being typed.
    /// </summary>
    public static ImmutableList<string> Suggest(string? typed, IEnumerable<string> known, int max = 8)
    {
        var text = typed ?? "";
        var chosen = ParseLabels(text);
        var partial = text.Length > 0 && !LabelSplit().IsMatch(text[^1..]) ? chosen.LastOrDefault() ?? "" : "";
        var taken = partial.Length > 0 ? chosen.RemoveAt(chosen.Count - 1) : chosen;
        return [.. known.Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(l => !taken.Contains(l, StringComparer.OrdinalIgnoreCase) && !l.Equals(partial, StringComparison.OrdinalIgnoreCase))
            .Where(l => partial.Length == 0 || l.Contains(partial, StringComparison.OrdinalIgnoreCase))
            .Take(max)];
    }

    /// <summary>
    /// The text with a suggested label put in: in place of the one being typed, or after the others.
    /// </summary>
    public static string WithLabel(string? typed, string label)
    {
        var text = typed ?? "";
        var chosen = ParseLabels(text);
        var partial = text.Length > 0 && !LabelSplit().IsMatch(text[^1..]) ? chosen.LastOrDefault() : null;
        var kept = partial is not null && !partial.Equals(label, StringComparison.OrdinalIgnoreCase) && label.Contains(partial, StringComparison.OrdinalIgnoreCase)
            ? chosen.RemoveAt(chosen.Count - 1)
            : chosen;
        return LabelsText(kept.Contains(label, StringComparer.OrdinalIgnoreCase) ? kept : kept.Add(label));
    }

    /// <summary>
    /// The ticket as the filer takes it, masked like anything that leaves the desktop: keys, tokens, passwords and your
    /// own hidden words in the task or summary become markers.
    /// </summary>
    public IssueReport ToReport(SecretMasker masker) =>
        new(masker.Mask(Title.Trim()), masker.Mask(Description.Trim()), "", "", [])
        {
            Project = Project.Trim().ToUpperInvariant(),
            IssueType = IssueType.Trim().Length > 0 ? IssueType.Trim() : DefaultIssueType,
            Labels = ParseLabels(string.Join(' ', Labels)),
            FromSession = true,
        };

    [GeneratedRegex(@"[\s,;]+")]
    private static partial Regex LabelSplit();
}

/// <summary>
/// The labels a new ticket starts with and those used lately, kept in the settings on each device: the defaults are
/// yours to set, the recent ones are what you used here.
/// </summary>
public sealed record TicketSettings
{
    /// <summary>The settings file's section.</summary>
    public const string Section = "tickets";

    /// <summary>How many recent labels are kept.</summary>
    public const int RecentKept = 20;

    /// <summary>The labels every new ticket starts with.</summary>
    public ImmutableList<string> DefaultLabels { get; init; } = [];

    /// <summary>Labels used lately, newest first.</summary>
    public ImmutableList<string> RecentLabels { get; init; } = [];

    /// <summary>The settings after a ticket was made with these labels: they go to the front of the recent ones.</summary>
    public TicketSettings Used(IEnumerable<string> labels) =>
        this with { RecentLabels = [.. labels.Concat(RecentLabels ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Take(RecentKept)] };
}
