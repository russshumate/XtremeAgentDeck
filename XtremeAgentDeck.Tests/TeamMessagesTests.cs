using System.Text.Json;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>Teammates' agents as a feed source, through a shared folder.</summary>
public class TeamMessagesTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "agentdeck-team-" + Guid.NewGuid().ToString("N"))).FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    private void Write(string id, string kind, string from, string to, bool closed = false, params (string From, int MinutesAgo, string Text)[] messages) =>
        File.WriteAllText(Path.Combine(_folder, id + ".json"), JsonSerializer.Serialize(new TeamConversation
        {
            Kind = kind,
            Subject = $"About {id}",
            From = from,
            To = to,
            Closed = closed,
            Messages = [.. messages.Select(m => new TeamMessage(m.From, Now.AddMinutes(-m.MinutesAgo), m.Text))],
        }, TeamConversation.Json));

    private async Task<FeedFetch> Fetch(string me = "Ana")
    {
        var settings = new InMemorySettingsStore();
        await settings.SaveAsync(TeamSettings.Section, new TeamSettings(_folder, me), CancellationToken.None);
        return await new TeamFeedSource(settings).FetchAsync(FeedQuery.All, CancellationToken.None);
    }

    [Test]
    public async Task Says_whose_turn_it_is_on_every_message_and_who_sent_it()
    {
        Write("handoff-1", "handoff", "Kim", "Ana", messages: ("Kim", 30, "Can you take the relay?"));
        Write("question-2", "question", "Ana", "Sam", messages: ("Ana", 20, "Ten minutes?"));
        Write("bug-3", "bug-report", "Lee", "Ana", messages: [("Lee", 60, "It shows twice."), ("Ana", 50, "Log?"), ("Lee", 10, "Here it is.")]);
        Write("closed-4", "fyi", "Kim", "Ana", closed: true, messages: ("Kim", 5, "Done."));
        Write("not-mine-5", "question", "Kim", "Sam", messages: ("Kim", 5, "Lunch?"));
        File.WriteAllText(Path.Combine(_folder, "broken.json"), "{ not json");

        var items = (await Fetch()).Items.ToDictionary(i => i.Id);

        items.Keys.Should().BeEquivalentTo(["team:handoff-1", "team:question-2", "team:bug-3"]);
        items["team:handoff-1"].Should().BeEquivalentTo(new { Source = "Team", Who = "Kim", Reason = "Hand-off from Kim", Status = "Your turn", IsMine = true, Body = "Can you take the relay?" });
        items["team:question-2"].Should().BeEquivalentTo(new { Who = "Sam", Reason = "Question to Sam", Status = "Sam's turn", IsMine = false });
        items["team:bug-3"].Should().BeEquivalentTo(new { Who = "Lee", Reason = "Lee replied", Status = "Your turn", IsMine = true, Body = "Here it is." });
        items["team:bug-3"].When.Should().Be(Now.AddMinutes(-10));
        items["team:bug-3"].Url.Should().Be("agentdeck://team/bug-3");
    }

    [Test]
    public async Task Not_set_up_fetches_nothing_and_a_missing_folder_says_so()
    {
        var none = await new TeamFeedSource(new InMemorySettingsStore()).FetchAsync(FeedQuery.All, CancellationToken.None);
        none.Should().Be(FeedFetch.NotConnected);

        Directory.Delete(_folder);
        (await Fetch()).Problem.Should().Contain("isn't there");
        Directory.CreateDirectory(_folder);
    }

    [Test]
    public void A_reply_brings_the_linked_card_back_to_needs_you()
    {
        var item = TeamFeedSource.ToItem(new TeamConversation
        {
            Id = "bug-3",
            Subject = "Twice",
            From = "Lee",
            To = "Ana",
            Messages = [new("Lee", Now.AddMinutes(-60), "It shows twice."), new("Ana", Now.AddMinutes(-50), "Log?"), new("Lee", Now.AddMinutes(-10), "Here it is.")],
        }, "Ana")!;
        var linked = new SessionCard("s1", "Fix it", "deck", "main", "Claude Code", SessionStatus.ReadyToReview, "Done", Now.AddMinutes(-40))
        {
            FirstPrompt = WorkLink.TaskFor("", item.Title, item.Body, item.Url),
        };
        var newer = linked with { Id = "s2", LastActivity = Now.AddMinutes(-5) };
        var other = linked with { Id = "s3", FirstPrompt = "" };

        var cards = TeamReplies.Raise([linked, newer, other], [item]).ToDictionary(c => c.Id);

        cards["s1"].Status.Should().Be(SessionStatus.NeedsYou);
        cards["s1"].Wait.Should().Be(WaitKind.TurnEnded);
        cards["s1"].Detail.Should().Be("Lee replied: Here it is.");
        cards["s2"].Status.Should().Be(SessionStatus.ReadyToReview, "it did something after the reply");
        cards["s3"].Status.Should().Be(SessionStatus.ReadyToReview, "it isn't linked");
        linked.SourceText.Should().Be("Message");

        var paused = linked with { Status = SessionStatus.Paused, PausedAt = Now };
        TeamReplies.Raise([paused], [item]).Single().Should().Be(paused, "you put it on hold, so it stays there until you resume it");
    }

    [Test]
    public void A_link_with_escaped_characters_still_ties_the_card_to_its_item()
    {
        var item = TeamFeedSource.ToItem(new TeamConversation
        {
            Id = "login bug",
            Subject = "Login",
            From = "Lee",
            To = "Ana",
            Messages = [new("Ana", Now.AddMinutes(-60), "Seen it?"), new("Lee", Now.AddMinutes(-10), "Yes.")],
        }, "Ana")!;
        var card = new SessionCard("s1", "Fix it", "deck", "main", "Claude Code", SessionStatus.ReadyToReview, "Done", Now.AddMinutes(-40))
        {
            FirstPrompt = WorkLink.TaskFor("", item.Title, item.Body, item.Url),
        };

        TicketLinks.WorksOn(card, item).Should().BeTrue();
        TeamReplies.Raise([card], [item, item with { Body = "A copy." }]).Single().Status.Should().Be(SessionStatus.NeedsYou, "two items with one link don't break it");
    }

    [Test]
    public async Task A_conversation_goes_by_its_file_name_so_a_reply_goes_back_to_it()
    {
        File.WriteAllText(Path.Combine(_folder, "handoff-file.json"), """
            { "id": "something-else", "subject": "Hand-off", "kind": "handoff", "from": "Lee", "to": "Ana",
              "messages": [ { "from": "Lee", "at": "2026-05-01T11:00:00+00:00", "text": "Over to you." } ] }
            """);
        var settings = new InMemorySettingsStore();
        await settings.SaveAsync(TeamSettings.Section, new TeamSettings(_folder, "Ana"), CancellationToken.None);
        var source = new TeamFeedSource(settings);
        var item = (await source.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Single();

        var result = await source.ActAsync(item, new FeedActionRequest(FeedActionKind.Comment, "On it."), CancellationToken.None);

        item.Id.Should().Be("team:handoff-file");
        result.Succeeded.Should().BeTrue(result.Message);
        TeamFeedSource.Read(Path.Combine(_folder, "handoff-file.json"))!.Messages.Should().HaveCount(2);
    }

    [Test]
    public async Task The_sample_team_has_messages_both_ways()
    {
        var items = (await new SampleTeamSource(new FeedHubTests.SettableTime(Now)).FetchAsync(FeedQuery.All, CancellationToken.None)).Items;

        items.Should().HaveCount(3);
        items.Count(i => i.IsMine).Should().Be(2);
        items.Should().Contain(i => i.Status == "Sam Lee's turn");
        items.Should().Contain(i => i.Reason == "Lee Park replied");
    }
}
