using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// Made-up sessions for screenshots and demos: agents building this app, the deck building itself.
/// The ticket keys, people, pull requests and links are fictional.
/// </summary>
public sealed class SampleSessionSource(TimeProvider time) : ISessionSource, Sessions.ClaudeCode.ISpendMeter
{
    /// <summary>The made-up ticket site the sample tickets link to.</summary>
    public const string TicketSite = "https://tickets.example.com/browse/";

    private readonly ConcurrentDictionary<string, Func<SessionCard, SessionCard>> _changes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ImmutableList<SessionMessage>> _said = new(StringComparer.Ordinal);
    private ImmutableList<SessionCard> _added = [];
    private readonly SemaphoreSlim _changed = new(0);

    public SampleSessionSource() : this(TimeProvider.System) { }

    /// <summary>The sample sessions' made-up spend today: what their cards say they cost, plus anything added.</summary>
    public decimal SpentOn(DateTimeOffset day) => GetSessionsAsync(CancellationToken.None).Result.Sum(c => c.Cost) + ExtraSpend;

    /// <summary>Made-up spend on top of the cards', to show the daily limit in a demo.</summary>
    public decimal ExtraSpend { get; set; }

    /// <summary>Changes a sample session, as if its agent had moved on (a demo's reply, approval or stop).</summary>
    public void Change(string id, Func<SessionCard, SessionCard> change)
    {
        _changes.AddOrUpdate(id, change, (_, earlier) => card => change(earlier(card)));
        _changed.Release();
    }

    /// <summary>Adds a sample session, as if an agent had just started one (a demo's new session or trigger).</summary>
    public void Add(SessionCard card)
    {
        ImmutableInterlocked.Update(ref _added, list => list.Add(card));
        _changed.Release();
    }

    /// <summary>Adds a message to a sample session's conversation.</summary>
    public void Say(string id, MessageRole role, string text)
    {
        var message = new SessionMessage(time.GetUtcNow(), role, text);
        _said.AddOrUpdate(id, [message], (_, list) => list.Add(message));
        _changed.Release();
    }

    /// <summary>The sessions now, then again after each change.</summary>
    public async IAsyncEnumerable<IReadOnlyList<SessionCard>> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            yield return await GetSessionsAsync(ct);
            try
            {
                await _changed.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    public ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<SessionCard>>([.. Made().Concat(_added).Select(c => _changes.TryGetValue(c.Id, out var change) ? change(c) : c)]);

    private IReadOnlyList<SessionCard> Made()
    {
        var now = time.GetUtcNow();
        DateTimeOffset Ago(int minutes) => now.AddMinutes(-minutes);
        const string Deck = "agent-deck";
        const string Relay = "agent-deck-relay";
        const string Site = "agent-deck-site";

        IReadOnlyList<SessionCard> sessions =
        [
            new("s1", "Feed panel beside the board", Deck, "agent/deck-12-feed-panel", "Claude Code",
                SessionStatus.NeedsYou, "Permission: Bash · dotnet test", Ago(42)) { Wait = WaitKind.Permission },
            new("s2", "Keep tokens in the system's secure store", Deck, "agent/deck-14-secure-store", "Claude Code",
                SessionStatus.NeedsYou, "Asks: read the Keychain through the security tool, or a native binding?", Ago(18)) { Wait = WaitKind.Question },
            new("s12", "Publish the relay image", Relay, "agent/deck-29-relay-image", "Claude Code",
                SessionStatus.NeedsYou, "Permission: Bash · git push origin agent/deck-29-relay-image", Ago(7)) { Wait = WaitKind.Permission },
            new("s3", "Screenshots for the README", Site, "docs/readme-screenshots", "Claude Code",
                SessionStatus.NeedsYou, "The screenshots are in docs/images, ready for a look.", Ago(5)) { Wait = WaitKind.TurnEnded },

            new("s4", "Arrow keys move between cards", Deck, "agent/deck-17-keyboard", "Claude Code",
                SessionStatus.Working, "Running the tests (142 of 195)", Ago(1)),
            new("s5", "Settings page with Connections", Deck, "agent/deck-21-settings", "Claude Code",
                SessionStatus.Working, "Trying the connection: JIRA_TOKEN=" + "ATA" + "TT" + "demo-not-a-real-token-0000", Ago(3)),
            new("s6", "Pair a phone with the host", Relay, "agent/deck-23-pairing", "Claude Code",
                SessionStatus.Working, "Queued: waiting for a free slot", Ago(9)),

            new("s7", "Turn a ticket into agent work", Deck, "agent/deck-26-ticket-to-work", "Claude Code",
                SessionStatus.ReadyToReview, "Pull request #26 opened, checks passed", Ago(55))
            {
                FirstPrompt = WorkLink.TaskFor("DECK-26", "Turn a ticket into agent work",
                    "Pick a ticket in the feed and press Start work: the agent gets a branch of its own, the ticket as its task, and its card links back.",
                    TicketSite + "DECK-26"),
            },
            new("s8", "Encrypt messages end to end", Relay, "agent/deck-31-e2e", "Claude Code",
                SessionStatus.ReadyToReview, "Pull request #31 opened, checks running", Ago(130)),

            new("s9", "Keep unchanged cards on screen when the board updates", Deck, "agent/deck-33-card-reuse", "Claude Code",
                SessionStatus.ReadyToArchive, "Branch merged into main", Ago(60 * 5)),
            new("s10", "Publish the roadmap page", Site, "docs/roadmap", "Claude Code",
                SessionStatus.ReadyToArchive, "Merged, page published", Ago(60 * 26)),
            new("s11", "Focus the board on one scope", Deck, "agent/deck-35-scopes", "Claude Code",
                SessionStatus.ReadyToArchive, "Branch merged into main", Ago(60 * 3)),
        ];

        // Made-up folders, one per project, so the details panel has one to show, and made-up costs.
        decimal[] costs = [1.84m, 0.62m, 2.10m, 0.35m, 3.05m, 1.12m, 0m, 4.40m, 2.75m, 1.30m, 0.48m, 0.96m];
        sessions = [.. sessions.Select((s, i) => s with { Folder = Path.Combine("~", "code", s.Project), Cost = costs[i % costs.Length] })];
        return sessions;
    }

    /// <summary>A made-up timeline that fits the card: a prompt, some work, and where it stands now.</summary>
    public ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct)
    {
        var end = card.LastActivity;
        DateTimeOffset Before(int minutes) => end.AddMinutes(-minutes);

        var prompt = card.FirstPrompt.Length > 0 ? card.FirstPrompt : $"{card.Title}. Work in {card.Branch} and keep the tests green.";
        var plan = $"I'll start by reading how {card.Project} is laid out, then make the change in small steps.";
        var timeline = new List<TimelineEntry>
        {
            new(Before(48), TimelineKind.Prompt, prompt),
            new(Before(47), TimelineKind.Reply, plan),
            new(Before(46), TimelineKind.ToolRun, "Grep: find the code that handles it"),
            new(Before(41), TimelineKind.ToolRun, "Read: the files it touches"),
            new(Before(30), TimelineKind.ToolRun, "Edit: make the change"),
            new(Before(22), TimelineKind.ToolRun, "Bash: run the tests"),
        };
        var messages = new List<SessionMessage>
        {
            new(Before(48), MessageRole.You, prompt),
            new(Before(47), MessageRole.Agent, plan),
        };

        if (card.IsUrgent)
        {
            timeline.Add(new(end, TimelineKind.Wait, card.Detail));
            messages.Add(new(end, MessageRole.Agent, $"The change is ready, but I need you before I go on.\n\n{card.Detail}"));
        }
        else
        {
            timeline.Add(new(end, TimelineKind.Reply, card.Detail));
            messages.Add(new(end, MessageRole.Agent, card.Detail));
        }

        foreach (var said in _said.TryGetValue(card.Id, out var list) ? list : [])
        {
            timeline.Add(new(said.At, said.Role == MessageRole.You ? TimelineKind.Prompt : TimelineKind.Reply, said.Text));
            messages.Add(said);
        }

        timeline.Reverse();
        messages.Reverse();
        return ValueTask.FromResult(new SessionDetails(card, [.. timeline], [.. messages]) { StartedAt = Before(48) });
    }
}
