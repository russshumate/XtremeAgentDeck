namespace XtremeAgentDeck.Tests;

/// <summary>The first-run welcome: when it shows, and what each step says.</summary>
public class FirstRunTests
{
    private static WelcomeFacts Facts(string tool = "Claude Code", int sessions = 3, bool hooks = false, int devices = 0, string[]? feeds = null) =>
        new(tool, sessions, ShowsSamples: false, hooks, devices, [.. feeds ?? []]);

    [Test]
    public void It_shows_on_a_desktop_until_closed_once()
    {
        FirstRun.ShowsOnStart(new WelcomeSettings(), isOnThisMachine: true, isSampleDemo: false, forced: false).Should().BeTrue();
        FirstRun.ShowsOnStart(new WelcomeSettings(Done: true), true, false, false).Should().BeFalse();
    }

    [Test]
    public void A_companion_elsewhere_and_a_sample_demo_skip_it_unless_asked()
    {
        FirstRun.ShowsOnStart(new WelcomeSettings(), isOnThisMachine: false, isSampleDemo: false, forced: false).Should().BeFalse();
        FirstRun.ShowsOnStart(new WelcomeSettings(), true, isSampleDemo: true, forced: false).Should().BeFalse();
        FirstRun.ShowsOnStart(new WelcomeSettings(Done: true), true, true, forced: true).Should().BeTrue();
    }

    [Test]
    public void A_brand_new_desktop_gets_every_step()
    {
        var steps = FirstRun.Steps(Facts(tool: "", sessions: 0));
        steps.Select(s => s.Id).Should().Equal("agents", "hooks", "pair", "feeds");
        steps[0].Title.Should().Be("No agent sessions found");
        steps[0].Text.Should().Contain("sample sessions");
        steps.Skip(1).Should().OnlyContain(s => s.HasAction && !s.IsDone);
        FirstRun.Summary(steps, new HashSet<string>()).Should().StartWith("3 things to set up");
    }

    [Test]
    public void What_is_set_up_already_is_ticked()
    {
        var steps = FirstRun.Steps(Facts(sessions: 1, hooks: true, devices: 2, feeds: ["Jira", "GitHub"]));
        steps[0].Should().Match<WelcomeStep>(s => s.Title == "Claude Code found" && s.Text == "Its 1 session is on the board." && s.IsDone);
        steps.Should().OnlyContain(s => s.IsDone && !s.HasAction);
        steps[2].Text.Should().Be("2 devices are paired.");
        steps[3].Text.Should().StartWith("Connected: Jira, GitHub.");
        FirstRun.Summary(steps, new HashSet<string>()).Should().StartWith("You're set up.");
    }

    [Test]
    public void Skipped_steps_are_not_counted_as_left()
    {
        var steps = FirstRun.Steps(Facts());
        FirstRun.Summary(steps, new HashSet<string> { "hooks", "pair" }).Should().StartWith("One thing left");
    }

    [Test]
    public void A_step_button_says_which_step_it_belongs_to()
    {
        FirstRun.Steps(Facts())[1].ActionName.Should().Be("Install hooks: Answer sessions from anywhere");
    }
}
