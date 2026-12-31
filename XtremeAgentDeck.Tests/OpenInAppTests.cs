using System.Text.Json;

namespace XtremeAgentDeck.Tests;

/// <summary>The card of the session you have open in Claude Desktop gets a border, on every device.</summary>
public class OpenInAppTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string id, string title, string desktopId = "", int minutesAgo = 5) =>
        new(id, title, "shop", "main", SessionRules.AgentName, SessionStatus.Working, "", Now.AddMinutes(-minutesAgo)) { DesktopSessionId = desktopId };

    private static SelectedSession Selected(string title) => new(ClaudeDesktopSelection.AppName, SessionRules.AgentName, title);

    private sealed record RecordedTitle(string Title, string? Session);

    private sealed record RecordedTitles(string About, List<RecordedTitle> Titles);

    private static List<RecordedTitle> Recorded() =>
        JsonSerializer.Deserialize<RecordedTitles>(
            File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Recorded", "claude-desktop", "window-titles.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Titles;

    [Test]
    public void Claude_desktops_window_title_names_the_selected_session_and_nothing_else()
    {
        foreach (var recorded in Recorded())
        {
            var selected = ClaudeDesktopSelection.FromTitle(recorded.Title);
            (selected?.Title).Should().Be(recorded.Session, $"the title \"{recorded.Title}\"");
            if (selected is not null)
            {
                selected.App.Should().Be("Claude Desktop");
                selected.Agent.Should().Be(SessionRules.AgentName);
            }
        }
    }

    [Test]
    public void Of_several_windows_the_one_with_a_session_counts()
    {
        ClaudeDesktopSelection.FromTitles(["Claude", "Delivery dates - Claude"])!.Title.Should().Be("Delivery dates");
        ClaudeDesktopSelection.FromTitles([]).Should().BeNull();
    }

    [Test]
    public void The_selection_matches_the_card_with_its_title_or_its_desktop_id()
    {
        var cards = new[] { Card("a", "Delivery dates"), Card("b", "Fix the login", "local_b") };

        OpenInApp.Match(cards, Selected("Delivery dates"))!.Id.Should().Be("a");
        OpenInApp.Match(cards, Selected("delivery dates "))!.Id.Should().Be("a");
        OpenInApp.Match(cards, new SelectedSession("Claude Desktop", SessionRules.AgentName, DesktopSessionId: "local_b"))!.Id.Should().Be("b");
        OpenInApp.Match(cards, Selected("Something else")).Should().BeNull();
        OpenInApp.Match(cards, null).Should().BeNull();
        OpenInApp.Match(cards, new SelectedSession("Other app", "Other agent", "Delivery dates")).Should().BeNull("another agent's sessions aren't Claude Code's");
    }

    [Test]
    public void A_title_the_agent_tool_cut_short_still_matches_but_a_short_one_does_not()
    {
        // Claude Code keeps a long name cut at 64 characters; Claude Desktop shows it whole.
        const string whole = "Highlight the card of the session open in Claude Desktop, with a border";
        var cards = new[] { Card("a", whole[..64]), Card("b", "Fix") };

        OpenInApp.Match(cards, Selected(whole))!.Id.Should().Be("a");
        OpenInApp.Match(cards, Selected("Fix the login")).Should().BeNull("a short title is no proof of the same session");
    }

    [Test]
    public void Of_cards_with_the_same_title_the_one_claude_desktop_has_open_wins_then_the_latest()
    {
        var older = Card("old", "Delivery dates", minutesAgo: 60);
        var newer = Card("new", "Delivery dates", minutesAgo: 1);
        var open = Card("open", "Delivery dates", "local_open", minutesAgo: 30);

        OpenInApp.Match([older, newer], Selected("Delivery dates"))!.Id.Should().Be("new");
        OpenInApp.Match([older, open, newer], Selected("Delivery dates"))!.Id.Should().Be("open");
        OpenInApp.Match([Card("x", "Delivery date"), Card("y", "Delivery dates")], Selected("Delivery dates"))!.Id.Should().Be("y");
    }

    [Test]
    public void One_card_is_marked_and_the_mark_moves_and_clears()
    {
        IReadOnlyList<SessionCard> cards = [Card("a", "Delivery dates"), Card("b", "Fix the login")];

        var first = OpenInApp.Apply(cards, Selected("Delivery dates"));
        first.Where(c => c.IsOpenInApp).Select(c => c.Id).Should().Equal("a");
        first[0].OpenIn.Should().Be("Claude Desktop");
        first[0].OpenInText.Should().Be("Open in Claude Desktop");

        var moved = OpenInApp.Apply(first, Selected("Fix the login"));
        moved.Where(c => c.IsOpenInApp).Select(c => c.Id).Should().Equal("b");

        OpenInApp.Apply(moved, null).Should().OnlyContain(c => !c.IsOpenInApp);
        OpenInApp.Apply(moved, Selected("Nothing on the board")).Should().OnlyContain(c => !c.IsOpenInApp);
        OpenInApp.Apply(cards, null).Should().BeSameAs(cards, "nothing to mark or clear");
    }

    [Test]
    public void A_screen_reader_says_the_card_is_open_in_claude_desktop()
    {
        var card = OpenInApp.Apply([Card("a", "Delivery dates")], Selected("Delivery dates"))[0];

        CardView.SpokenNameOf(card).Should().Contain("Working, open in Claude Desktop.");
        CardView.SpokenNameOf(Card("a", "Delivery dates")).Should().NotContain("open in");
    }

    [Test]
    public async Task The_host_marks_the_card_and_the_mark_reaches_a_companion()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a", "Delivery dates"), Card("b", "Fix the login")]);

        var marked = engine.Select(Selected("Delivery dates"));
        marked!.Changed.Should().ContainSingle().Which.OpenIn.Should().Be("Claude Desktop");
        engine.Select(Selected("Delivery dates")).Should().BeNull("the same selection again changes nothing");

        // The way to a companion: the board as it travels, then a card on the companion's screen.
        var sent = engine.Snapshot();
        var received = ((BoardSnapshot)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(sent))).Cards.Select(c => c.ToCard()).ToList();
        received.Single(c => c.IsOpenInApp).Id.Should().Be("a");
        received.Single(c => c.IsOpenInApp).OpenInText.Should().Be("Open in Claude Desktop");

        // The agent tool's next look at the sessions keeps the mark.
        engine.Publish([Card("a", "Delivery dates") with { Detail = "Reading files" }, Card("b", "Fix the login")]);
        engine.Cards.Single(c => c.IsOpenInApp).Id.Should().Be("a");

        var moved = engine.Select(Selected("Fix the login"))!;
        moved.Changed.Select(c => (c.Id, c.OpenIn)).Should().BeEquivalentTo([("a", (string?)null), ("b", "Claude Desktop")]);
        var delta = (BoardDelta)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(moved));
        delta.Changed.Single(c => c.Id == "b").ToCard().IsOpenInApp.Should().BeTrue();

        engine.Select(null)!.Changed.Should().ContainSingle().Which.OpenIn.Should().BeNull("a card that isn't open leaves the mark out of what travels");
        engine.Cards.Should().OnlyContain(c => !c.IsOpenInApp);

        // A companion on the same desktop watching the host sees the same.
        engine.Select(Selected("Delivery dates"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await foreach (var message in new LocalHostLink(engine).WatchAsync(0, cts.Token))
        {
            ((BoardSnapshot)message).Cards.Single(c => c.OpenIn is not null).Id.Should().Be("a");
            break;
        }
    }

    [Test]
    public async Task Watching_claude_desktop_yields_each_change_once_and_none_when_it_closes()
    {
        var titles = new Queue<string[]>([["Delivery dates - Claude"], ["Delivery dates - Claude"], ["Fix the login - Claude"], []]);
        var watcher = new ClaudeDesktopSelection(() => titles.Count > 1 ? titles.Dequeue() : titles.Peek(), TimeSpan.FromMilliseconds(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<string?>();

        var watching = Task.Run(async () =>
        {
            await foreach (var selected in watcher.WatchAsync(cts.Token))
            {
                lock (seen)
                {
                    seen.Add(selected?.Title);
                }

                if (selected is null)
                {
                    break;
                }
            }
        });

        await watching;
        seen.Should().Equal("Delivery dates", "Fix the login", null);
    }

    [Test]
    public async Task Nothing_reports_a_selection_where_none_can_be_seen()
    {
        var none = new List<SelectedSession?>();
        await foreach (var selected in new NoSelectedSession().WatchAsync(CancellationToken.None))
        {
            none.Add(selected);
        }

        none.Should().BeEmpty();
        new ClaudeDesktopSelection().IsSupported.Should().Be(OperatingSystem.IsWindows());
    }

    [Test]
    public async Task A_selection_set_by_hand_reaches_its_watchers()
    {
        var manual = new ManualSelectedSession();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<string?>();
        await using var watch = manual.WatchAsync(cts.Token).GetAsyncEnumerator();

        (await watch.MoveNextAsync()).Should().BeTrue();
        seen.Add(watch.Current?.Title);
        manual.Select(Selected("Delivery dates"));
        (await watch.MoveNextAsync()).Should().BeTrue();
        seen.Add(watch.Current?.Title);

        seen.Should().Equal(null, "Delivery dates");
    }
}
