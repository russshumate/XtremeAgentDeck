using XtremeAgentDeck.Core.Remote;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The companion on the host desktop, talking to the engine in the same process.</summary>
public class LocalHostLinkTests
{
    [Test]
    public async Task The_desktop_board_reads_the_agents_through_the_engine()
    {
        var agents = new ListSource([Card("a")], [Card("a"), Card("b", SessionStatus.NeedsYou)]);
        var engine = new HostEngine(agents, new FakeStarter());
        var board = new LinkedSessionSource(new LocalHostLink(engine));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<string>();

        var running = engine.RunAsync(cts.Token);
        await foreach (var cards in board.WatchAsync(cts.Token))
        {
            seen.Add(string.Join(",", cards.Select(c => c.Id)));
            if (cards.Count == 2)
            {
                break;
            }
        }

        await running;
        seen.Last().Should().Be("a,b");
    }

    [Test]
    public async Task Details_open_through_the_link()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);
        var board = new LinkedSessionSource(new LocalHostLink(engine));

        var details = await board.GetDetailsAsync(Card("a"), CancellationToken.None);

        details.Card.Id.Should().Be("a");
    }

    [Test]
    public async Task A_card_the_host_no_longer_has_opens_with_what_the_card_says()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var board = new LinkedSessionSource(new LocalHostLink(engine));

        var details = await board.GetDetailsAsync(Card("gone"), CancellationToken.None);

        details.Card.Id.Should().Be("gone");
        details.HasTimeline.Should().BeFalse();
    }

    [Test]
    public void The_local_link_speaks_for_this_desktop()
    {
        DeviceRef.ThisDesktop.IsLocal.Should().BeTrue();
        DeviceRef.ThisDesktop.Id.Should().Be("local");
    }
}
