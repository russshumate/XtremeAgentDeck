using System.Text.Json.Nodes;
using FluentAssertions;
using NUnit.Framework;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;
using XtremeAgentDeck.Core.Updates;

namespace XtremeAgentDeck.Tests;

public class AppUpdaterTests
{
    private Feed _feed = new();

    [SetUp]
    public void SetUp() => _feed = new Feed();

    [Test]
    public async Task A_new_version_is_downloaded_and_waits_for_a_restart_nobody_else_asks_for()
    {
        _feed.Newest = "1.1.0";
        var updater = new AppUpdater(_feed, TimeProvider.System);

        await updater.CheckAsync(default);

        updater.State.Should().Be(new UpdateState(UpdatePhase.Ready, "1.1.0"));
        _feed.Downloads.Should().Equal("1.1.0");
        _feed.Restarts.Should().Be(0);

        await updater.RestartAsync();
        _feed.Restarts.Should().Be(1);
    }

    [Test]
    public async Task Without_a_new_version_there_is_nothing_to_restart_for()
    {
        var updater = new AppUpdater(_feed, TimeProvider.System);

        await updater.CheckAsync(default);
        await updater.RestartAsync();

        updater.State.Phase.Should().Be(UpdatePhase.UpToDate);
        _feed.Restarts.Should().Be(0);
    }

    [Test]
    public async Task A_copy_built_from_source_never_looks()
    {
        _feed.CanUpdate = false;
        _feed.Newest = "1.1.0";
        var updater = new AppUpdater(_feed, TimeProvider.System);

        await updater.RunAsync(default);
        await updater.CheckAsync(default);

        _feed.Looks.Should().Be(0);
        updater.State.Phase.Should().Be(UpdatePhase.Idle);
    }

    [Test]
    public async Task A_look_that_fails_says_why_and_the_next_one_can_work()
    {
        _feed.Problem = "no connection";
        var updater = new AppUpdater(_feed, TimeProvider.System);

        await updater.CheckAsync(default);
        updater.State.Text.Should().Be("Couldn't look for a new version: no connection");

        _feed.Problem = null;
        _feed.Newest = "1.1.0";
        await updater.CheckAsync(default);
        updater.State.IsReady.Should().BeTrue();
    }

    [Test]
    public async Task A_version_that_is_ready_stays_ready_when_a_later_look_fails()
    {
        _feed.Newest = "1.1.0";
        var updater = new AppUpdater(_feed, TimeProvider.System);
        await updater.CheckAsync(default);

        _feed.Problem = "no connection";
        await updater.CheckAsync(default);

        updater.State.Should().Be(new UpdateState(UpdatePhase.Ready, "1.1.0"));
    }

    [Test]
    public async Task A_newer_version_replaces_the_one_that_was_ready_and_the_same_one_is_not_downloaded_twice()
    {
        _feed.Newest = "1.1.0";
        var updater = new AppUpdater(_feed, TimeProvider.System);
        await updater.CheckAsync(default);
        await updater.CheckAsync(default);
        _feed.Newest = "1.2.0";
        await updater.CheckAsync(default);

        _feed.Downloads.Should().Equal("1.1.0", "1.2.0");
        updater.State.Version.Should().Be("1.2.0");
    }

    [Test]
    public void A_version_downloaded_before_the_app_was_closed_is_offered_again_at_once()
    {
        _feed.Downloaded = "1.1.0";

        new AppUpdater(_feed, TimeProvider.System).State.Should().Be(new UpdateState(UpdatePhase.Ready, "1.1.0"));
    }

    [Test]
    public async Task Whoever_watches_hears_the_state_now_and_each_change()
    {
        _feed.Newest = "1.1.0";
        var updater = new AppUpdater(_feed, TimeProvider.System);
        var seen = new List<UpdatePhase>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await foreach (var state in updater.WatchAsync(stop.Token))
        {
            seen.Add(state.Phase);
            if (state.Phase == UpdatePhase.Idle)
            {
                await updater.CheckAsync(stop.Token);
            }

            if (state.IsReady)
            {
                break;
            }
        }

        seen.Should().Equal(UpdatePhase.Idle, UpdatePhase.Checking, UpdatePhase.Downloading, UpdatePhase.Ready);
    }

    [TestCase("Started on its own from SHOP-1", SessionStatus.Working, true)]
    [TestCase("Started on its own from SHOP-1", SessionStatus.ReadyToReview, false)]
    [TestCase("", SessionStatus.Working, false)]
    public void A_restart_warns_only_while_an_agent_works_on_its_own(string trigger, SessionStatus status, bool warns)
    {
        var card = new SessionCard("s1", "x", "shop", "", "Claude Code", status, "", DateTimeOffset.UtcNow) { Trigger = trigger };

        (AppUpdater.RestartWarning([card]) is not null).Should().Be(warns);
    }

    [Test]
    public void Uninstalling_takes_out_only_the_hooks_that_run_the_uninstalled_program()
    {
        var folder = Directory.CreateTempSubdirectory("deck-uninstall").FullName;
        try
        {
            var settings = Path.Combine(folder, "settings.json");
            File.WriteAllText(settings, """{"model":"opus","hooks":{"Stop":[{"hooks":[{"type":"command","command":"mine.exe"}]}]}}""");
            var installed = Path.Combine(folder, "XtremeAgentDeck.App", "current", "XtremeAgentDeck.exe");
            HookInstaller.Install(settings, HookInstaller.CommandFor(installed));

            HookInstaller.UninstallProgram(settings, Path.Combine(folder, "other", "XtremeAgentDeck.exe")).Should().BeFalse();
            HookInstaller.IsInstalled(settings).Should().BeTrue();

            HookInstaller.UninstallProgram(settings, installed).Should().BeTrue();
            HookInstaller.IsInstalled(settings).Should().BeFalse();
            var left = JsonNode.Parse(File.ReadAllText(settings))!;
            left["model"]!.GetValue<string>().Should().Be("opus");
            left["hooks"]!["Stop"]!.AsArray().Should().ContainSingle();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Feed : IUpdateFeed
    {
        public string? Newest;
        public string? Problem;
        public int Looks;
        public int Restarts;
        public readonly List<string> Downloads = [];

        public bool CanUpdate { get; set; } = true;

        public string? Downloaded { get; set; }

        public Task<string?> FindNewerAsync(CancellationToken ct)
        {
            Looks++;
            return Problem is null ? Task.FromResult(Newest) : throw new IOException(Problem);
        }

        public Task DownloadAsync(CancellationToken ct)
        {
            Downloads.Add(Newest!);
            return Task.CompletedTask;
        }

        public Task RestartAsync()
        {
            Restarts++;
            return Task.CompletedTask;
        }
    }
}
