using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Trigger rules: per source and filter, start on its own, summarize first, or wait for you (XAD-55).</summary>
public class TriggerRulesTests
{
    internal static FeedItem Ticket(string key, string title = "Show delivery dates", bool mine = true, string source = "Jira", params string[] labels) =>
        new($"{source.ToLowerInvariant()}:{key}", source, key, title, "Ana", Now, mine ? FeedReasons.AssignedToYou : FeedReasons.Open)
        {
            IsMine = mine,
            Status = "To Do",
            Labels = [.. labels],
            Url = $"https://tickets.example.com/browse/{key}",
        };

    [Test]
    public void With_no_rule_new_work_waits_for_you()
    {
        new TriggerSettings().Decide(Ticket("SHOP-1")).Should().Be(TriggerDecision.WaitForYou);
    }

    [Test]
    public void The_first_matching_rule_decides()
    {
        var summarize = new TriggerRule { Source = "Jira", Filter = "key:SHOP", Action = NewWorkAction.Summarize };
        var start = new TriggerRule { Source = "Jira", Action = NewWorkAction.Start, Label = "agent-ok" };
        var settings = new TriggerSettings { Rules = [start, summarize] };

        settings.Decide(Ticket("SHOP-1", labels: "agent-ok")).Rule.Should().Be(start);
        settings.Decide(Ticket("SHOP-2")).Rule.Should().Be(summarize);
        settings.Decide(Ticket("CART-3")).Should().Be(TriggerDecision.WaitForYou);
    }

    [Test]
    public void A_rule_matches_its_source_only()
    {
        var rule = new TriggerRule { Source = "GitHub", Action = NewWorkAction.Summarize };

        rule.Matches(Ticket("SHOP-1")).Should().BeFalse();
        rule.Matches(Ticket("shop-12", source: "GitHub")).Should().BeTrue();
        new TriggerRule { Action = NewWorkAction.Summarize }.Matches(Ticket("SHOP-1")).Should().BeTrue("a blank source is any source");
    }

    [Test]
    public void A_start_rule_always_needs_a_label_so_nothing_starts_by_surprise()
    {
        var rule = new TriggerRule { Action = NewWorkAction.Start };

        rule.RequiredLabel.Should().Be(TriggerRule.DefaultStartLabel);
        rule.Matches(Ticket("SHOP-1")).Should().BeFalse();
        rule.Matches(Ticket("SHOP-1", labels: "AGENT-OK")).Should().BeTrue("labels match whatever their case");
    }

    [Test]
    public void By_default_only_your_own_work_matches()
    {
        var rule = new TriggerRule { Action = NewWorkAction.Summarize };

        rule.Matches(Ticket("SHOP-1", mine: false)).Should().BeFalse();
        (rule with { MineOnly = false }).Matches(Ticket("SHOP-1", mine: false)).Should().BeTrue();
    }

    [Test]
    public void Finished_items_and_rules_turned_off_never_match()
    {
        var rule = new TriggerRule { Action = NewWorkAction.Summarize };

        rule.Matches(Ticket("SHOP-1") with { IsDone = true }).Should().BeFalse();
        (rule with { Enabled = false }).Matches(Ticket("SHOP-1")).Should().BeFalse();
    }

    [Test]
    public void Filters_take_words_and_fields()
    {
        var item = Ticket("SHOP-41", "Show delivery dates at checkout", labels: "frontend") with { Status = "In Review" };

        TriggerFilter.Matches(item, "delivery checkout").Should().BeTrue();
        TriggerFilter.Matches(item, "delivery invoices").Should().BeFalse();
        TriggerFilter.Matches(item, "key:SHOP").Should().BeTrue();
        TriggerFilter.Matches(item, "key:CART").Should().BeFalse();
        TriggerFilter.Matches(item, "status:\"In Review\"").Should().BeTrue();
        TriggerFilter.Matches(item, "label:frontend dates").Should().BeTrue();
        TriggerFilter.Matches(item, "label:backend").Should().BeFalse();
        TriggerFilter.Matches(item, "frontend").Should().BeTrue("labels count as words too");
    }

    [Test]
    public void A_rule_says_what_it_does()
    {
        new TriggerRule { Source = "Jira", Filter = "key:SHOP", Action = NewWorkAction.Start, Repository = "/code/shop" }.Summary
            .Should().Be("Jira · yours · label agent-ok · \u201Ckey:SHOP\u201D \u2192 Start an agent on its own in /code/shop");
        new TriggerRule { MineOnly = false, Enabled = false }.Summary.Should().Be("Any source \u2192 Wait for you (off)");
    }

    [Test]
    public void Triggers_are_off_until_turned_on()
    {
        var settings = new TriggerSettings();

        settings.IsOn.Should().BeFalse();
        settings.StateText.Should().Be("Triggers are off: new work waits for you.");
    }

    [Test]
    public void Rules_are_added_replaced_and_removed_by_id()
    {
        var rule = new TriggerRule { Id = "r1", Action = NewWorkAction.Summarize };
        var settings = new TriggerSettings().WithRule(rule).WithRule(rule with { Filter = "billing" });

        settings.Rules.Should().ContainSingle().Which.Filter.Should().Be("billing");
        settings.WithoutRule("r1").Rules.Should().BeEmpty();
    }

    [Test]
    public async Task Rules_are_edited_from_any_device_and_kept_on_the_host()
    {
        var store = new InMemorySettingsStore();
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var autopilot = new Autopilot(engine, store) { RepositoryExists = _ => true };
        var rule = new TriggerRule { Source = "Jira", Action = NewWorkAction.Summarize, Repository = "/code/shop" };

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [rule] }), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be("Triggers are on, with 1 rule.");
        var saved = await store.LoadAsync(TriggerSettings.Section, new TriggerSettings(), CancellationToken.None);
        saved.Rules.Should().Equal(rule);
        saved.OnSince.Should().NotBeNull("turning triggers on marks what is already in the feed as old");
        ((InMemoryAuditLog)engine.Audit).Entries.Single().Line.Should().Be("Phone: Saved the trigger rules (on)");

        var again = new Autopilot(new HostEngine(new ListSource(), new FakeStarter()), store);
        await again.LoadAsync(CancellationToken.None);
        again.Triggers.Rules.Should().Equal(rule);
    }

    [Test]
    public async Task A_rule_that_starts_work_needs_a_repository_that_is_there()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        _ = new Autopilot(engine, new InMemorySettingsStore()) { RepositoryExists = _ => false };
        var rule = new TriggerRule { Action = NewWorkAction.Start, Repository = "/nowhere" };

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [rule] }), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("needs a repository folder");
    }

    [Test]
    public async Task Companions_hear_the_rules_and_a_teammate_never_does()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var autopilot = new Autopilot(engine, new InMemorySettingsStore());
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true }), CancellationToken.None);
        engine.Publish([Card("a")]);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var mine = await FirstAutopilot(engine.WatchAsync(new DeviceRef("p", "Phone"), 0, cts.Token));
        mine!.State.Triggers.IsOn.Should().BeTrue();

        var viewer = new DeviceRef("t", "Teammate") { Access = DeviceAccess.ReadOnly };
        engine.ForViewer(viewer, autopilot.Update()).Should().BeNull();
    }

    [Test]
    public void The_update_travels_as_json()
    {
        var state = new AutopilotState { Triggers = new TriggerSettings { IsOn = true, Rules = [new TriggerRule { Id = "r", Source = "Jira", Action = NewWorkAction.Start }] } };

        var back = (AutopilotUpdate)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(new AutopilotUpdate(state)));

        back.State.Triggers.Rules.Single().Action.Should().Be(NewWorkAction.Start);
        back.State.Triggers.IsOn.Should().BeTrue();
        var command = (CommandRequest)ProtocolCodec.DecodeCompanion(ProtocolCodec.Encode(new CommandRequest(1, new SaveTriggersCommand(state.Triggers))));
        ((SaveTriggersCommand)command.Command).Triggers.Rules.Single().Id.Should().Be("r");
    }

    [Test]
    public void Jira_and_GitHub_items_carry_their_labels()
    {
        var jira = JiraFeedSource.ToItem(new JiraIssue("SHOP-1", "x", "To Do", "me", "Me", "Ana", Now, "") { Labels = ["agent-ok"] },
            new XtremeAgentDeck.Core.Connections.JiraConnection("https://example.atlassian.net", "me@example.com") { AccountId = "me" }, Now);
        jira.Labels.Should().Equal("agent-ok");
    }

    private static async Task<AutopilotUpdate?> FirstAutopilot(IAsyncEnumerable<HostMessage> messages)
    {
        await foreach (var message in messages)
        {
            if (message is AutopilotUpdate update)
            {
                return update;
            }
        }

        return null;
    }
}
