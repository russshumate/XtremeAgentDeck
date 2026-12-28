using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>Acting on a feed item where it appears: every action goes back to its source; dismissing and snoozing stay here.</summary>
public class FeedActionTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static FeedItem Item(string id, int minutesAgo = 10) =>
        new(id, "Jira", "SHOP-1", "Dates", "Kim", Now.AddMinutes(-minutesAgo), FeedReasons.Open) { Status = "To Do" };

    [Test]
    public void A_dismissed_item_stays_out_until_it_changes()
    {
        var item = Item("jira:SHOP-1");
        var hidden = FeedHiding.Dismiss(FeedHiding.Empty, item);

        FeedHiding.Visible([item], hidden, Now).Should().BeEmpty();
        FeedHiding.Visible([item with { When = Now }], hidden, Now).Should().ContainSingle("it changed in its source");
    }

    [Test]
    public void An_item_that_has_not_changed_for_months_can_still_be_dismissed()
    {
        var item = Item("jira:SHOP-1", minutesAgo: 60 * 24 * 90);
        var hidden = FeedHiding.Prune(FeedHiding.Dismiss(FeedHiding.Empty, item, Now), Now);

        FeedHiding.Visible([item], hidden, Now).Should().BeEmpty();
        FeedHiding.Prune(hidden, Now.AddDays(61)).Should().BeEmpty("a dismissal is forgotten 60 days after it was made");
    }

    [Test]
    public void A_snoozed_item_comes_back_when_the_snooze_ends()
    {
        var item = Item("jira:SHOP-1");
        var hidden = FeedHiding.Snooze(FeedHiding.Empty, item, Now.AddHours(1));

        FeedHiding.Visible([item], hidden, Now.AddMinutes(30)).Should().BeEmpty();
        FeedHiding.Visible([item], hidden, Now.AddHours(2)).Should().ContainSingle();
        FeedHiding.Prune(hidden, Now.AddHours(2)).Should().BeEmpty("an ended snooze is forgotten");
    }

    [Test]
    public void Tomorrow_is_eight_in_the_morning()
    {
        var tomorrow = FeedHiding.Tomorrow(Now).ToLocalTime();

        tomorrow.Hour.Should().Be(8);
        tomorrow.Date.Should().Be(Now.ToLocalTime().Date.AddDays(1));
    }

    [Test]
    public async Task Dismissed_items_are_kept_between_runs()
    {
        var path = Path.Combine(Path.GetTempPath(), "agentdeck-hidden-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await new JsonFileFeedHiddenStore(path).SaveAsync(FeedHiding.Dismiss(FeedHiding.Empty, Item("jira:SHOP-1")), CancellationToken.None);

            var read = await new JsonFileFeedHiddenStore(path).LoadAsync(CancellationToken.None);

            read.Should().ContainKey("jira:SHOP-1");
            read["jira:SHOP-1"].ItemWhen.Should().Be(Now.AddMinutes(-10));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task Jira_comments_assigns_and_moves_a_ticket()
    {
        var sent = new List<(string Method, string Path, string Body)>();
        var handler = new FakeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            sent.Add((request.Method.Method, path, request.Content?.ReadAsStringAsync().Result ?? ""));
            return path switch
            {
                _ when path.EndsWith("/myself") => (HttpStatusCode.OK, """{ "accountId": "acc-ana", "displayName": "Ana" }"""),
                _ when path.EndsWith("/transitions") && request.Method == HttpMethod.Get => (HttpStatusCode.OK, """
                    { "transitions": [
                      { "id": "21", "to": { "name": "In Progress", "statusCategory": { "key": "indeterminate" } } },
                      { "id": "31", "to": { "name": "Done", "statusCategory": { "key": "done" } } } ] }
                    """),
                _ when path.EndsWith("/comment") => (HttpStatusCode.Created, """{ "id": "1" }"""),
                _ => (HttpStatusCode.NoContent, ""),
            };
        });
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "SHOP", CancellationToken.None);
        var source = new JiraFeedSource(service, new JiraClient(new HttpClient(handler)));
        var hub = new FeedHub([source], new FeedHubTests.SettableTime(Now));
        var item = Item("jira:SHOP-1");

        var actions = await hub.ActionsForAsync(item, CancellationToken.None);
        actions.Should().BeEquivalentTo(new { CommentLabel = "Comment", CanAssign = true, CanClose = true, CanLabel = false });
        actions.Statuses.Should().Equal("In Progress", "Done");

        (await hub.ActAsync(item, new FeedActionRequest(FeedActionKind.Comment, "On it.\n\nSoon."), CancellationToken.None)).Message.Should().Be("Commented on SHOP-1.");
        (await hub.ActAsync(item, new FeedActionRequest(FeedActionKind.AssignToMe), CancellationToken.None)).Message.Should().Be("SHOP-1 is assigned to you.");
        (await hub.ActAsync(item, new FeedActionRequest(FeedActionKind.SetStatus, "in progress"), CancellationToken.None)).Message.Should().Be("Moved SHOP-1 to In Progress.");
        (await hub.ActAsync(item, new FeedActionRequest(FeedActionKind.Close), CancellationToken.None)).Message.Should().Be("Moved SHOP-1 to Done.");
        (await hub.ActAsync(item, new FeedActionRequest(FeedActionKind.SetStatus, "Archived"), CancellationToken.None)).Succeeded.Should().BeFalse();

        var comment = JsonDocument.Parse(sent.Single(s => s.Path.EndsWith("/comment")).Body).RootElement;
        comment.GetProperty("body").GetProperty("content").GetArrayLength().Should().Be(2, "one paragraph each");
        sent.Single(s => s.Path.EndsWith("/assignee")).Body.Should().Contain("acc-ana");
        sent.Where(s => s.Method == "POST" && s.Path.EndsWith("/transitions")).Select(s => JsonDocument.Parse(s.Body).RootElement.GetProperty("transition").GetProperty("id").GetString())
            .Should().Equal("21", "31");
    }

    [Test]
    public async Task GitHub_comments_assigns_labels_and_closes_an_issue()
    {
        var sent = new List<(string Method, string Path, string Body)>();
        var handler = new FakeHandler(request =>
        {
            sent.Add((request.Method.Method, request.RequestUri!.AbsolutePath, request.Content?.ReadAsStringAsync().Result ?? ""));
            return request.RequestUri.AbsolutePath == "/user" ? (HttpStatusCode.OK, """{ "login": "ana" }""") : (HttpStatusCode.OK, "{}");
        });
        var client = new GitHubClient(new HttpClient(handler));
        var connection = new GitHubConnection(new InMemorySettingsStore(), new InMemorySecretStore(), client);
        await connection.ConnectAsync("not-a-real-token", "octo-org/storefront", CancellationToken.None);
        var source = new GitHubFeedSource(connection, client);
        var item = GitHubFeedSource.ToItem(new GitHubIssue("octo-org/storefront", 12, "Dates", "", "open", "kim", [], [], Now, "https://github.com/octo-org/storefront/issues/12", false), FeedReasons.Changed);

        (await source.ActionsForAsync(item, CancellationToken.None)).Should().BeEquivalentTo(new { CanComment = true, CanAssign = true, CanClose = true, CanLabel = true });
        (await source.ActAsync(item, new FeedActionRequest(FeedActionKind.Comment, "On it."), CancellationToken.None)).Message.Should().Be("Commented on storefront#12.");
        (await source.ActAsync(item, new FeedActionRequest(FeedActionKind.AssignToMe), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await source.ActAsync(item, new FeedActionRequest(FeedActionKind.AddLabel, "bug"), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await source.ActAsync(item, new FeedActionRequest(FeedActionKind.Close), CancellationToken.None)).Message.Should().Be("Closed storefront#12.");

        sent.Skip(1).Select(s => $"{s.Method} {s.Path}").Should().Equal(
            "POST /repos/octo-org/storefront/issues/12/comments",
            "POST /repos/octo-org/storefront/issues/12/assignees",
            "POST /repos/octo-org/storefront/issues/12/labels",
            "PATCH /repos/octo-org/storefront/issues/12");
        sent[2].Body.Should().Contain("ana");
        sent[4].Body.Should().Contain("\"state\":\"closed\"");
    }

    [Test]
    public async Task A_reply_to_a_teammate_goes_into_the_shared_file_and_makes_it_their_turn()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "agentdeck-team-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "q-1.json"), JsonSerializer.Serialize(new TeamConversation
            {
                Kind = "question", Subject = "Ten minutes?", From = "Kim", To = "Ana",
                Messages = [new TeamMessage("Kim", Now.AddMinutes(-30), "Is ten minutes enough?")],
            }, TeamConversation.Json));
            var settings = new InMemorySettingsStore();
            await settings.SaveAsync(TeamSettings.Section, new TeamSettings(folder, "Ana"), CancellationToken.None);
            var source = new TeamFeedSource(settings, new FeedHubTests.SettableTime(Now));
            var item = (await source.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Single();
            item.Status.Should().Be("Your turn");

            var result = await source.ActAsync(item, new FeedActionRequest(FeedActionKind.Comment, "Yes, ten is fine."), CancellationToken.None);

            result.Message.Should().Be("Replied to Kim. It's their turn now.");
            var after = (await source.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Single();
            after.Status.Should().Be("Kim's turn");
            after.Body.Should().Be("Yes, ten is fine.");

            await source.ActAsync(after, new FeedActionRequest(FeedActionKind.Close), CancellationToken.None);
            (await source.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Should().BeEmpty("a closed conversation leaves the feed");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task A_source_that_cant_act_says_so()
    {
        var hub = new FeedHub([new StaticFeedSource("notes", "Notes", [])], TimeProvider.System);
        var item = new FeedItem("notes:1", "Notes", "", "x", "", Now, "");

        (await hub.ActionsForAsync(item, CancellationToken.None)).Should().Be(FeedItemActions.None);
        (await hub.ActAsync(item, new FeedActionRequest(FeedActionKind.Close), CancellationToken.None)).Message.Should().Be("Notes items can't be changed from here.");
    }

    [Test]
    public async Task Sample_actions_show_at_once_and_send_nothing()
    {
        var time = new FeedHubTests.SettableTime(Now);
        var tickets = new SampleFeedSource(time);
        var item = (await tickets.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Single(i => i.Key == "DECK-44");

        (await tickets.ActAsync(item, new FeedActionRequest(FeedActionKind.SetStatus, "In Progress"), CancellationToken.None)).Message.Should().EndWith("(sample).");
        (await tickets.ActAsync(item, new FeedActionRequest(FeedActionKind.AssignToMe), CancellationToken.None)).Succeeded.Should().BeTrue();
        var changed = (await tickets.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Single(i => i.Key == "DECK-44");
        changed.Status.Should().Be("In Progress");
        changed.IsMine.Should().BeTrue();

        var team = new SampleTeamSource(time);
        var conversation = (await team.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.First(i => i.Status == "Your turn");
        await team.ActAsync(conversation, new FeedActionRequest(FeedActionKind.Comment, "On it."), CancellationToken.None);
        (await team.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Single(i => i.Id == conversation.Id).Status.Should().Be($"{conversation.Who}'s turn");
    }
}
