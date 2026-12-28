using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>Where teammates' agents leave you messages, and who you are there.</summary>
/// <param name="Folder">A folder you and your teammates share (synced, or in a repository): one file per conversation.</param>
/// <param name="Me">Your name there, as your teammates' agents address you.</param>
public sealed record TeamSettings(string Folder = "", string Me = "")
{
    public const string Section = "team";

    public bool IsSet => Folder.Length > 0 && Me.Length > 0;
}

/// <summary>One message in a conversation.</summary>
public sealed record TeamMessage(string From, DateTimeOffset At, string Text);

/// <summary>
/// A conversation between agents (and the people behind them): a hand-off, a question, a bug report. It is one
/// file in the shared folder; whoever wrote last is waiting on the other.
/// </summary>
public sealed record TeamConversation
{
    /// <summary>The conversation's file name, without ".json". Set when it is read; an "id" in the file is ignored.</summary>
    public string Id { get; init; } = "";

    public string Subject { get; init; } = "";

    /// <summary>What kind of message it is: "handoff", "question", "bug-report", "fyi".</summary>
    public string Kind { get; init; } = "";

    /// <summary>Who started it.</summary>
    public string From { get; init; } = "";

    /// <summary>Who it is for.</summary>
    public string To { get; init; } = "";

    /// <summary>True once either side closed it: nothing is left to say.</summary>
    public bool Closed { get; init; }

    public ImmutableList<TeamMessage> Messages { get; init; } = [];

    /// <summary>The last message.</summary>
    [JsonIgnore]
    public TeamMessage? Last => Messages.MaxBy(m => m.At);

    /// <summary>Who has the next move: the one who didn't write last.</summary>
    public string TurnOf(string me)
    {
        var last = Last?.From ?? From;
        if (!last.Equals(me, StringComparison.OrdinalIgnoreCase))
        {
            return me;
        }

        // I wrote last: the turn is the other side's.
        return From.Equals(me, StringComparison.OrdinalIgnoreCase) ? To : From;
    }

    /// <summary>True when the conversation is for you or from you.</summary>
    public bool Involves(string me) =>
        From.Equals(me, StringComparison.OrdinalIgnoreCase) || To.Equals(me, StringComparison.OrdinalIgnoreCase);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}

/// <summary>
/// Teammates' agents as a feed: the open conversations you are in, tagged with who sent them, each saying whose
/// turn it is. A teammate's reply puts it back on you.
/// </summary>
public sealed class TeamFeedSource(ISettingsStore settings, TimeProvider? time = null) : IFeedSource, IFeedActions
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>A conversation can take a reply, or be closed when nothing is left to say.</summary>
    public ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct) =>
        ValueTask.FromResult(item.Id.StartsWith("team:", StringComparison.Ordinal)
            ? new FeedItemActions("Reply", false, CanClose: true, false, [])
            : FeedItemActions.None);

    /// <summary>Writes the reply (or the close) into the conversation's file, where the teammate's agent reads it.</summary>
    public async ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct)
    {
        var team = await settings.LoadAsync(TeamSettings.Section, new TeamSettings(), ct);
        var id = item.Id.StartsWith("team:", StringComparison.Ordinal) ? item.Id["team:".Length..] : "";
        var file = Path.Combine(team.Folder, id + ".json");
        if (!team.IsSet || id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Read(file) is not { } conversation)
        {
            return new FeedActionResult(false, "That conversation isn't in the shared folder any more.");
        }

        switch (request.Kind)
        {
            case FeedActionKind.Comment when !string.IsNullOrWhiteSpace(request.Text):
                conversation = conversation with { Messages = conversation.Messages.Add(new TeamMessage(team.Me, _time.GetUtcNow(), request.Text.Trim())) };
                break;
            case FeedActionKind.Close:
                conversation = conversation with { Closed = true };
                break;
            default:
                return new FeedActionResult(false, request.Kind == FeedActionKind.Comment ? "Write the reply first." : "Conversations can't do that.");
        }

        try
        {
            var temp = file + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(conversation with { Id = "" }, TeamConversation.Json), ct);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new FeedActionResult(false, $"Couldn't write to the shared folder: {e.Message}");
        }

        return new FeedActionResult(true, request.Kind == FeedActionKind.Close
            ? $"Closed \u201C{conversation.Subject}\u201D."
            : $"Replied to {item.Who}. It's their turn now.");
    }

    /// <summary>The link a conversation goes by, on its item and in a session started from it.</summary>
    public const string LinkPrefix = "agentdeck://team/";

    public string Id => "team";

    public string Name => "Team";

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(30);

    public async ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        var team = await settings.LoadAsync(TeamSettings.Section, new TeamSettings(), ct);
        if (!team.IsSet)
        {
            return FeedFetch.NotConnected;
        }

        if (!Directory.Exists(team.Folder))
        {
            return FeedFetch.Failed($"the shared folder {team.Folder} isn't there");
        }

        var items = new List<FeedItem>();
        foreach (var file in Directory.EnumerateFiles(team.Folder, "*.json"))
        {
            if (Read(file) is { Closed: false } conversation && conversation.Involves(team.Me) && ToItem(conversation, team.Me) is { } item && query.Includes(item))
            {
                items.Add(item);
            }
        }

        return new FeedFetch([.. items]);
    }

    /// <summary>Reads one conversation; null when the file isn't one (or is being written).</summary>
    public static TeamConversation? Read(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var conversation = JsonSerializer.Deserialize<TeamConversation>(stream, TeamConversation.Json);
            // A conversation goes by its file's name, whatever its body says, so a reply is written back to the same file.
            return conversation is null ? null : conversation with { Id = Path.GetFileNameWithoutExtension(file) };
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A conversation as a feed item: who sent it, what kind, and whose turn it is.</summary>
    public static FeedItem? ToItem(TeamConversation conversation, string me)
    {
        var last = conversation.Last;
        var other = conversation.From.Equals(me, StringComparison.OrdinalIgnoreCase) ? conversation.To : conversation.From;
        var turn = conversation.TurnOf(me);
        var yours = turn.Equals(me, StringComparison.OrdinalIgnoreCase);
        var kind = conversation.Kind switch
        {
            "handoff" => "Hand-off",
            "question" => "Question",
            "bug-report" => "Bug report",
            "fyi" => "FYI",
            { Length: > 0 } k => k,
            _ => "Message",
        };
        var replied = last is not null && conversation.Messages.Count > 1 && !last.From.Equals(me, StringComparison.OrdinalIgnoreCase);
        return new FeedItem(
            $"team:{conversation.Id}",
            "Team",
            "",
            conversation.Subject.Length > 0 ? conversation.Subject : "(no subject)",
            other,
            last?.At ?? DateTimeOffset.MinValue,
            replied ? $"{other} replied" : conversation.From.Equals(me, StringComparison.OrdinalIgnoreCase) ? $"{kind} to {other}" : $"{kind} from {other}")
        {
            Url = LinkPrefix + Uri.EscapeDataString(conversation.Id),
            Body = last?.Text ?? "",
            Status = yours ? "Your turn" : $"{turn}'s turn",
            IsMine = yours,
        };
    }
}

/// <summary>Brings a session back to Needs you when a teammate replied to the conversation it was started from.</summary>
public static class TeamReplies
{
    /// <summary>
    /// Every card started from a conversation (its Source link) that is now your turn, with a reply newer than the
    /// session's last activity, goes back to Needs you, saying who replied. A paused card stays in Paused.
    /// </summary>
    public static ImmutableList<SessionCard> Raise(IEnumerable<SessionCard> cards, IEnumerable<FeedItem> items)
    {
        var waiting = items
            .Where(i => i.Id.StartsWith("team:", StringComparison.Ordinal) && i.IsMine && i.Reason.EndsWith(" replied", StringComparison.Ordinal))
            .GroupBy(i => TicketLinks.LinkKey(i.Url), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.MaxBy(i => i.When)!, StringComparer.OrdinalIgnoreCase);
        if (waiting.Count == 0)
        {
            return [.. cards];
        }

        return [.. cards.Select(card =>
        {
            if (card.SourceLink is not { } link || !waiting.TryGetValue(link.AbsoluteUri, out var reply)
                || card.IsPaused || card.Status == SessionStatus.NeedsYou || reply.When <= card.LastActivity)
            {
                return card;
            }

            return card with
            {
                Status = SessionStatus.NeedsYou,
                Wait = WaitKind.TurnEnded,
                Detail = $"{reply.Who} replied: {reply.Body}",
            };
        })];
    }
}

/// <summary>Made-up conversations with teammates' agents, for screenshots and demos. The people are fictional.</summary>
public sealed class SampleTeamSource(TimeProvider time) : IFeedSource, IFeedActions
{
    // The made-up items are dated from when the source was made, so they keep their times, like real ones.
    private readonly DateTimeOffset _made = time.GetUtcNow();

    private readonly SampleActions _actions = new(time, new FeedItemActions("Reply", false, true, false, []));

    public ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct) => ValueTask.FromResult(_actions.For(item));

    public ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct) => ValueTask.FromResult(_actions.Act(item, request));

    public const string Me = "You";

    public string Id => "team";

    public string Name => "Team";

    public TimeSpan PollInterval => TimeSpan.FromMinutes(5);

    public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        var now = _made;
        TeamConversation Conversation(string id, string kind, string subject, string from, string to, params (string From, int MinutesAgo, string Text)[] messages) =>
            new()
            {
                Id = id,
                Kind = kind,
                Subject = subject,
                From = from,
                To = to,
                Messages = [.. messages.Select(m => new TeamMessage(m.From, now.AddMinutes(-m.MinutesAgo), m.Text))],
            };

        TeamConversation[] all =
        [
            Conversation("handoff-relay-tls", "handoff", "Relay needs TLS before the demo", "Kim Tan", Me,
                ("Kim Tan", 35, "My agent finished the relay image. It still serves plain ws://; can yours add TLS before Friday?")),
            Conversation("question-pairing-code", "question", "How long should a pairing code last?", Me, "Sam Lee",
                (Me, 50, "Five minutes feels short on a slow phone. Ten?")),
            Conversation("bug-notification-twice", "bug-report", "A notification shows twice after reconnecting", "Lee Park", Me,
                ("Lee Park", 60 * 5, "After the laptop wakes up, the same approval shows twice."),
                (Me, 60 * 4, "Can you send the log from the companion?"),
                ("Lee Park", 60 * 2, "Attached it to the thread: it reconnects twice in a second.")),
        ];

        return ValueTask.FromResult(new FeedFetch([.. _actions.Apply(all.Select(c => TeamFeedSource.ToItem(c, Me)).OfType<FeedItem>()).Where(i => !i.IsDone)]));
    }
}
