namespace XtremeAgentDeck.Tests;

public class SampleDataTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Test]
    public async Task The_sample_board_shows_the_deck_building_itself()
    {
        var sessions = await new SampleSessionSource(new FixedTime(Now)).GetSessionsAsync(CancellationToken.None);

        sessions.Select(s => s.Project).Distinct().Should().OnlyContain(p => p.StartsWith("agent-deck"));
        sessions.Select(s => s.Status).Distinct().Should().HaveCount(4);
        sessions.Where(s => s.Status == SessionStatus.NeedsYou).Select(s => s.Wait)
            .Should().BeEquivalentTo([WaitKind.Permission, WaitKind.Permission, WaitKind.Question, WaitKind.TurnEnded]);
    }

    [Test]
    public async Task One_sample_session_was_started_from_a_ticket_and_links_back()
    {
        var source = new SampleSessionSource(new FixedTime(Now));
        var card = (await source.GetSessionsAsync(CancellationToken.None)).Single(s => s.HasSource);

        card.SourceLink!.ToString().Should().StartWith(SampleSessionSource.TicketSite);
        card.Branch.Should().Contain(card.SourceText.ToLowerInvariant());
        var details = await source.GetDetailsAsync(card, CancellationToken.None);
        details.Messages.Last().Text.Should().Be(card.FirstPrompt, "the first message is the prompt the session started with");
    }

    [Test]
    public async Task Sample_tickets_link_to_the_made_up_ticket_site_only()
    {
        var fetch = await new SampleFeedSource(new FixedTime(Now)).FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Items.Should().OnlyContain(i => i.Key.StartsWith("DECK-") && i.Url == SampleSessionSource.TicketSite + i.Key);
    }
}
