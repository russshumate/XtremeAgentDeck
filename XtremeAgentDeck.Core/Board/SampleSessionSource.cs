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

    /// <summary>The long-lasting sample sessions, on the Shelf from the start: they hold slots in the Long pool.</summary>
    public static readonly IReadOnlyList<string> Shelved = ["s13", "s14"];

    /// <summary>
    /// The samples' pool sizes: four of six Start slots taken (three needing you), two of four Long and two of three
    /// Auto, so every pool shows in use with room left.
    /// </summary>
    public static Automation.LimitSettings Limits => new() { MaxStart = 6, MaxLong = 4, MaxAuto = 3 };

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

    /// <summary>The worktree of the sample session "Arrow keys move between cards", made for the folder-pattern check.</summary>
    public const string SampleWorktree = "pool-check-keyboard";

    /// <summary>The worktree of the sample session "Pair a phone with the host", named so it takes Auto slot 2 with nothing set.</summary>
    public const string SampleNumberedWorktree = "auto-2";

    /// <summary>
    /// The worktree of the sample session "Encrypt messages end to end", named so it holds Start slot 4 while it waits
    /// for its review: a numbered folder keeps its slot until its session is archived.
    /// </summary>
    public const string SampleHeldWorktree = "start-4";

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
                SessionStatus.NeedsYou, "Asks: read the Keychain through the security tool, or a native binding?", Ago(18))
            {
                Wait = WaitKind.Question,
                Question = "Read the Keychain through the security tool, or a native binding? The tool needs no native code but asks for your password more often; a binding is smoother but has to be built for each platform.",
            },
            new("s12", "Publish the relay image", Relay, "agent/deck-29-relay-image", "Claude Code",
                SessionStatus.NeedsYou, "Permission: Bash · git push origin agent/deck-29-relay-image", Ago(7)) { Wait = WaitKind.Permission },
            new("s3", "Screenshots for the README", Site, "docs/readme-screenshots", "Claude Code",
                SessionStatus.NeedsYou, "The screenshots are in docs/images, ready for a look.", Ago(5))
            {
                // Started in Claude Desktop and ended there: answered in Claude Desktop, never from a notification.
                Wait = WaitKind.TurnEnded, Origin = SessionCard.DesktopOrigin,
                Question = "The screenshots are in docs/images, ready for a look. Shall I add them to the README too?",
            },

            new("s4", "Arrow keys move between cards", Deck, "agent/deck-17-keyboard", "Claude Code",
                SessionStatus.Working, "Running in the background: tests", Ago(1))
            {
                // Its turn ended while its test run goes on in the background: it is at work, not waiting for you, and
                // its agent picks up again by itself when the run reports back.
                Background = "tests",
            },
            new("s5", "Settings page with Connections", Deck, "agent/deck-21-settings", "Claude Code",
                SessionStatus.Working, "Trying the connection: JIRA_TOKEN=" + "ATA" + "TT" + "demo-not-a-real-token-0000", Ago(3))
            {
                Trigger = "Started on its own from DECK-21",
            },
            new("s6", "Pair a phone with the host", Relay, "agent/deck-23-pairing", "Claude Code",
                SessionStatus.Working, "Trying the pairing code on a second device", Ago(9))
            {
                // A scheduled task's session, started outside the Deck in a worktree named auto-2 (see SampleNumberedWorktree):
                // it counts as Auto slot 2 with nothing set. Its worktree's setup went wrong, so the card says so; the agent started all the same.
                Setup = "Setup didn't fully work: Setup step 2 of 2 (npm ci) exited with 1: npm ERR! could not resolve a dependency",
            },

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
                SessionStatus.ReadyToArchive, "Merged, page published", Ago(60 * 26))
            {
                // Its last words only ask to archive it: shipped work, so it is ready to archive, not a question for you.
                AsksToArchive = true,
            },
            new("s11", "Focus the board on one scope", Deck, "agent/deck-35-scopes", "Claude Code",
                SessionStatus.ReadyToArchive, "Branch merged into main", Ago(60 * 3)),
        ];

        // Made-up folders, one per project, so the details panel has one to show, and made-up costs.
        decimal[] costs = [1.84m, 0.62m, 2.10m, 0.35m, 3.05m, 1.12m, 0m, 4.40m, 2.75m, 1.30m, 0.48m, 0.96m];
        sessions = [.. sessions.Select((s, i) => s with { Folder = Path.Combine("~", "code", s.Project), Cost = costs[i % costs.Length] })];

        // One works in a worktree of its own, named for the folder-pattern check: "pool-check-*" in the Limits puts it in Auto.
        sessions = [.. sessions.Select(s => s.Id == "s4" ? s with { Folder = Path.Combine("~", "code", s.Project, ".claude", "worktrees", SampleWorktree) } : s)];

        // One runs in a worktree named auto-2, as a scheduled task's would: it takes Auto slot 2 by its name alone.
        sessions = [.. sessions.Select(s => s.Id == "s6" ? s with { Folder = Path.Combine("~", "code", s.Project, ".claude", "worktrees", SampleNumberedWorktree) } : s)];

        // One waits for its review in a worktree named start-4: no agent works in it, but it holds Start slot 4 until it is archived.
        sessions = [.. sessions.Select(s => s.Id == "s8" ? s with { Folder = Path.Combine("~", "code", s.Project, ".claude", "worktrees", SampleHeldWorktree) } : s)];

        // Long-lasting sessions, kept on the Shelf (see Shelved): they watch something for weeks.
        IReadOnlyList<SessionCard> lasting =
        [
            new("s13", "Watch the nightly build and file what breaks", Deck, "agent/nightly-watch", "Claude Code",
                SessionStatus.Working, "Reading last night's build log", Ago(2)),
            new("s14", "Keep the docs in step with main", Site, "docs/follow-main", "Claude Code",
                SessionStatus.Working, "Checking the pages against today's merges", Ago(11)),
        ];
        return [.. sessions, .. lasting.Select(s => s with { Folder = Path.Combine("~", "code", s.Project) })];
    }

    /// <summary>
    /// A made-up conversation that fits the card: a prompt, a plan, runs of tool calls (one of them failing),
    /// and where it stands now. One finished session has a long history, to show the earlier turns folded away.
    /// </summary>
    public ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct)
    {
        var end = card.LastActivity;
        DateTimeOffset Before(int minutes) => end.AddMinutes(-minutes);
        var timeline = new List<TimelineEntry>();
        var messages = new List<SessionMessage>();

        void Prompt(DateTimeOffset at, string text)
        {
            timeline.Add(new(at, TimelineKind.Prompt, Sessions.ClaudeCode.SessionRules.OneLine(text, 160) ?? text));
            messages.Add(new(at, MessageRole.You, text));
        }

        void Reply(DateTimeOffset at, string text)
        {
            timeline.Add(new(at, TimelineKind.Reply, Sessions.ClaudeCode.SessionRules.OneLine(text, 160) ?? text));
            messages.Add(new(at, MessageRole.Agent, text));
        }

        void Tool(DateTimeOffset at, string text, bool failed = false) =>
            timeline.Add(new(at, TimelineKind.ToolRun, text) { Failed = failed });

        var started = Before(48);
        if (card.Id == "s9")
        {
            // A long session: a day of small asks before the last one.
            started = Before(60 * 9);
            string[] asks = ["Read the board's update code", "Which cards are rebuilt on each update?", "Add a test for a card that doesn't change",
                "Keep the focus on the open card", "Check the screen reader still names the cards", "Run the UI checks", "Tidy the names",
                "Measure an update of 50 cards", "Write down what you found", "Look at the lanes too", "Commit what you have",
                "Try it with the feed open", "Try it at phone width", "Does folding a lane still work?", "Run everything once more",
                "Rebase on main", "Fix the conflict in BoardModel.cs", "Check the build on Linux", "Push the branch", "Open the pull request"];
            for (var i = 0; i < asks.Length; i++)
            {
                var at = started.AddMinutes(i * 24);
                Prompt(at, asks[i]);
                Tool(at.AddMinutes(1), $"Read: BoardModel.cs");
                Tool(at.AddMinutes(2), "Bash: run the tests");
                Reply(at.AddMinutes(3), $"Done: {asks[i].ToLowerInvariant()}. The tests pass.");
            }
        }

        var prompt = card.FirstPrompt.Length > 0 ? card.FirstPrompt : $"{card.Title}. Work in {card.Branch} and keep the tests green.";
        if (card.Id != "s9")
        {
            Prompt(started, prompt);
        }
        else
        {
            Prompt(Before(48), "Merge it once the checks pass.");
        }

        Reply(Before(47), $"""
            I'll start by reading how **{card.Project}** is laid out, then make the change in small steps:

            1. Find the code that handles it
            2. Make the change, with a test
            3. Run the tests
            """);
        Tool(Before(46), "Grep: find the code that handles it");
        Tool(Before(45), "Glob: **/*.cs");
        Tool(Before(44), "Read: BoardModel.cs");
        Tool(Before(43), "Read: SessionCard.cs");
        Tool(Before(42), "Read: BoardTests.cs");
        Reply(Before(40), "Found it: the board builds its cards in `BoardModel.Apply`. I'll change it there and add a test beside the others.");
        Tool(Before(36), "Edit: BoardModel.cs");
        Tool(Before(33), "Edit: BoardTests.cs");
        Tool(Before(30), "Bash: run the tests", failed: true);
        Tool(Before(28), "Read: BoardTests.cs");
        Tool(Before(27), "Edit: BoardModel.cs");
        Tool(Before(22), "Bash: run the tests");
        Reply(Before(21), $"""
            The tests pass now. One had failed because the card kept its old title; it's fixed.

            ```
            dotnet test
            Passed!  - Failed: 0, Passed: 195
            ```
            """);

        if (card.Id == "s11")
        {
            // A wide table, written the way agents write them: compact separator, no blank line under the heading,
            // alignment colons, inline code, a link, and rows far wider than the panel.
            Reply(Before(15), """
                **What each scope shows**
                | Scope | Lanes shown | Cards | Saved in | What changed | Checked by |
                |:---|:---:|---:|---|---|---|
                | All projects | 5 | 12 | `board.json` | Nothing: this is the board as it was, with every project's sessions side by side in their lanes | `BoardScopeTests.All_projects_shows_every_card` |
                | One project | 5 | 7 | `board.json` | Only that project's cards stay; the lane counts and the capacity strip follow the scope, and the search box searches inside it | `BoardScopeTests.One_project_keeps_its_cards` and a check at *phone width* |
                | A saved view | 3 | 4 | `views/focus.json` | Lanes can be hidden too, and the scope comes back the next time the app opens; see the [notes](https://example.com/agent-deck/scopes) | `BoardScopeTests.Saved_view_comes_back` |
                """);
            Tool(Before(14), "Bash: run the tests");
        }

        if (card.IsUrgent)
        {
            Reply(end, $"The change is ready, but I need you before I go on.\n\n**{card.Detail}**");
            timeline.Add(new(end, TimelineKind.Wait, "Waiting for you"));
        }
        else
        {
            Reply(end, $"""
                {card.Detail.TrimEnd('.')}.

                - The change is in `BoardModel.cs`, with a test in `BoardTests.cs`
                - All 195 tests pass
                - Notes for the review are in the [pull request](https://example.com/agent-deck/pulls)
                """ + (card.AsksToArchive ? "\n\nArchive this session?" : ""));
        }

        foreach (var said in _said.TryGetValue(card.Id, out var list) ? list : [])
        {
            timeline.Add(new(said.At, said.Role == MessageRole.You ? TimelineKind.Prompt : TimelineKind.Reply, said.Text));
            messages.Add(said);
        }

        timeline.Reverse();
        messages.Reverse();
        return ValueTask.FromResult(new SessionDetails(card, [.. timeline], [.. messages]) { StartedAt = started });
    }
}
