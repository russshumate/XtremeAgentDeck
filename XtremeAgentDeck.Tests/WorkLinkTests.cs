using XtremeAgentDeck.Core.Sessions;

namespace XtremeAgentDeck.Tests;

public class WorkLinkTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void The_task_holds_the_ticket_its_text_and_a_link_back()
    {
        WorkLink.TaskFor("SHOP-41", "Show delivery dates", "Customers want dates.", "https://example.atlassian.net/browse/SHOP-41")
            .Should().Be("Work on SHOP-41: Show delivery dates\n\nCustomers want dates.\n\nSource: https://example.atlassian.net/browse/SHOP-41");
    }

    [Test]
    public void An_item_with_no_key_or_text_still_makes_a_task() =>
        WorkLink.TaskFor("", "Reply to the designer", "", "").Should().Be("Work on: Reply to the designer");

    [Test]
    public void The_branch_starts_with_the_ticket_key()
    {
        var branch = WorkLink.BranchFor("SHOP-41", "Show delivery dates at checkout");

        branch.Should().Be("agent/shop-41-show-delivery-dates-at-checkout");
        Worktrees.IsValidBranch(branch).Should().BeTrue();
    }

    [Test]
    public void A_card_started_from_a_ticket_links_back_to_it()
    {
        var prompt = WorkLink.TaskFor("SHOP-41", "Show delivery dates", "Text.", "https://example.atlassian.net/browse/SHOP-41");
        var card = new SessionCard("s1", "Show delivery dates", "shop", "agent/shop-41", "Claude Code", SessionStatus.Working, "", Now)
        {
            FirstPrompt = prompt,
        };

        card.HasSource.Should().BeTrue();
        card.SourceLink!.ToString().Should().Be("https://example.atlassian.net/browse/SHOP-41");
        card.SourceText.Should().Be("SHOP-41");
        new CardView(card).SourceText.Should().Be("SHOP-41");
        SessionDetails.FromCard(card).SourceText.Should().Be("Open SHOP-41");
    }

    [Test]
    public void The_link_is_found_when_the_prompt_was_put_on_one_line()
    {
        var prompt = ClaudeCodeLauncher.ForCmd(WorkLink.TaskFor("SHOP-41", "Say \"hi\"", "Line one\nLine two", "https://example.com/browse/SHOP-41"));

        prompt.Should().NotContain("\n").And.NotContain("\"");
        WorkLink.SourceIn(prompt)!.ToString().Should().Be("https://example.com/browse/SHOP-41");
    }

    [TestCase("")]
    [TestCase("Fix the build")]
    [TestCase("Source: not a link")]
    [TestCase("Source: javascript:alert(1)")]
    public void A_prompt_without_a_web_link_has_no_source(string prompt)
    {
        WorkLink.SourceIn(prompt).Should().BeNull();
        new SessionCard("s1", "t", "p", "b", "a", SessionStatus.Working, "", Now) { FirstPrompt = prompt }.HasSource.Should().BeFalse();
    }

    [Test]
    public void A_scope_repository_is_expanded_to_a_full_path() =>
        BoardScope.Expand("~/code/shop").Should().Be(Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "code", "shop")));
}
