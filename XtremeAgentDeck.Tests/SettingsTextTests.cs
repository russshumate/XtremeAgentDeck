using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>The Settings page's wording: the Autopilot summary and what a typed list left out.</summary>
public class SettingsTextTests
{
    [Test]
    public void The_autopilot_is_summed_up_in_three_lines()
    {
        var lines = SettingsText.Autopilot(new AutopilotState());
        lines.Select(l => l.Label).Should().Equal("Triggers and rules", "Limits", "Never without you");
        lines[0].Text.Should().Be("Triggers are off: new work waits for you.");
        lines[1].Text.Should().Be("Up to 3 agents at once, 2 builds or test runs, and up to $25.00 a day.");
        lines[2].Text.Should().Be("Push, Deploy, Send email, Delete data always stop for your approval in unattended sessions.");
    }

    [Test]
    public void One_agent_and_no_spend_limit_read_naturally()
    {
        var state = new AutopilotState { Limits = new LimitSettings { MaxAgents = 1, MaxHeavyJobs = 1, DailySpendLimit = 0 } };
        SettingsText.Autopilot(state)[1].Text.Should().Be("Up to 1 agent at once, 1 build or test run, with no daily spend limit.");
    }

    [Test]
    public void Repositories_that_are_not_owner_and_name_are_named()
    {
        SettingsText.NotRepositories("octo/shop, https://github.com/octo/docs.git, storefront, a/b/c").Should().Equal("storefront", "a/b/c");
        SettingsText.NotRepositories("octo/shop").Should().BeEmpty();
    }

    [Test]
    public void Project_keys_that_are_not_keys_are_named()
    {
        SettingsText.NotProjectKeys("shop, BILL-, my project").Should().BeEmpty();
        SettingsText.NotProjectKeys("SHOP, sh@p").Should().Equal("sh@p");
    }

    [Test]
    public void Saved_says_what_was_left_out_and_how_to_write_it()
    {
        SettingsText.Saved("the repositories", [], "owner/name").Should().Be("Saved the repositories.");
        SettingsText.Saved("the repositories", ["storefront"], "owner/name").Should().Be("Saved the repositories, without storefront: write it as owner/name.");
    }
}
