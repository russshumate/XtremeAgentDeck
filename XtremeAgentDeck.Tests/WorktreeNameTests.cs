using FluentAssertions;
using NUnit.Framework;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

public class WorktreeNameTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("deck-worktree").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    [TestCase("ref: refs/heads/claude/open-with-agent-icon", "open-with-agent-icon")]
    [TestCase("ref: refs/heads/feature/new-board", "new-board")]
    [TestCase("ref: refs/heads/fix/board", "fix/board")]
    [TestCase("07d1731f0c2b6b1d5c5e2d1f6a7b8c9d0e1f2a3b", "clever-solomon")]
    public void A_copy_built_in_a_worktree_is_named_after_its_branch_or_else_its_folder(string head, string expected)
    {
        WorktreeName.AddTo("XtremeAgentDeck", Worktree(head)).Should().Be($"XtremeAgentDeck  [{expected}]");
    }

    [Test]
    public void A_copy_from_the_main_checkout_or_installed_keeps_the_plain_title()
    {
        var main = Directory.CreateDirectory(Path.Combine(_root, "main", "bin")).FullName;
        Directory.CreateDirectory(Path.Combine(_root, "main", ".git"));

        WorktreeName.AddTo("XtremeAgentDeck", main).Should().Be("XtremeAgentDeck");
        WorktreeName.AddTo("XtremeAgentDeck", Path.Combine(_root, "installed")).Should().Be("XtremeAgentDeck");
    }

    /// <summary>A worktree as git lays it out; returns the folder a program built in it runs from.</summary>
    private string Worktree(string head)
    {
        var git = Directory.CreateDirectory(Path.Combine(_root, "repo", ".git", "worktrees", "clever-solomon")).FullName;
        File.WriteAllText(Path.Combine(git, "HEAD"), head + "\n");
        var worktree = Directory.CreateDirectory(Path.Combine(_root, "repo", ".claude", "worktrees", "clever-solomon")).FullName;
        File.WriteAllText(Path.Combine(worktree, ".git"), $"gitdir: {git.Replace('\\', '/')}\n");
        return Directory.CreateDirectory(Path.Combine(worktree, "App", "bin", "Debug")).FullName;
    }
}
