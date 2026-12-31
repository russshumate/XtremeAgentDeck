using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AutoStartTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>How many agents, builds and test runs run at once (XAD-58).</summary>
public class LimitsTests
{
    private static async Task<(HostEngine Engine, Autopilot Autopilot, FolderStarter Starter)> Host(int maxAgents)
    {
        var (engine, autopilot, starter) = await AutoStartTests.Host(StartRule);
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = maxAgents, MaxLong = maxAgents, MaxAuto = maxAgents }), CancellationToken.None);
        return (engine, autopilot, starter);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        condition().Should().BeTrue();
    }

    [Test]
    public async Task Work_beyond_the_cap_waits_in_Working_for_a_free_slot_and_starts_when_one_frees_up()
    {
        var (engine, autopilot, starter) = await Host(maxAgents: 1);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok"), New("SHOP-42", "agent-ok") with { When = Now.AddMinutes(6) }), CancellationToken.None);

        starter.Requests.Should().ContainSingle("one agent may run");
        autopilot.Memory.Queue.Should().ContainSingle().Which.Key.Should().Be("SHOP-42");
        var queued = engine.Cards.Single(c => c.IsQueued);
        queued.Status.Should().Be(SessionStatus.Working);
        queued.Detail.Should().Be("Waiting for a free slot");
        queued.Title.Should().Be("Show delivery dates");
        queued.Trigger.Should().Be("Started on its own from SHOP-42");
        autopilot.Memory.Journal.Last().Line.Should().Be("SHOP-42: Queued: waiting for a free Auto slot (1 of 1 Auto slots taken).");
        autopilot.State().SlotsText.Should().Be("Auto 1 of 1 · Start 0 of 1 · Long 0 of 1 · 1 waiting for a free slot · 0 of 2 builds and test runs");

        // The first agent shows on the board, at work: still no room.
        var first = starter.Folders[0];
        engine.Publish([Card("s1") with { Folder = first }]);
        starter.Requests.Should().ContainSingle();

        // It finishes: the slot goes to the work waiting.
        engine.Publish([Card("s1", SessionStatus.ReadyToReview) with { Folder = first }]);
        await Eventually(() => starter.Requests.Count == 2);
        starter.Requests[1].Branch.Should().Be("agent/shop-42-show-delivery-dates");
        await Eventually(() => autopilot.Memory.Queue.IsEmpty && !engine.Cards.Any(c => c.IsQueued));
    }

    [Test]
    public async Task A_session_started_by_hand_waits_too_when_every_slot_is_taken()
    {
        var (engine, autopilot, starter) = await Host(maxAgents: 1);
        engine.Publish([Card("busy") with { ProcessId = 7 }]);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StartCommand("/code/shop", "Add a cart page"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be("Queued: waiting for a free Start slot (1 of 1 Start slots taken). It starts on its own when there is room.");
        starter.Requests.Should().BeEmpty();
        var card = engine.Cards.Single(c => c.IsQueued);
        card.Title.Should().Be("Add a cart page");
        card.Trigger.Should().BeEmpty();

        engine.Publish([Card("busy", SessionStatus.ReadyToReview)]);
        await Eventually(() => starter.Requests.Count == 1);
        starter.Requests[0].Branch.Should().Be("agent/add-a-cart-page");
    }

    [Test]
    public async Task With_room_a_session_started_by_hand_starts_at_once()
    {
        var (engine, _, starter) = await Host(maxAgents: 3);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StartCommand("/code/shop", "Add a cart page", "feat/cart"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        starter.Requests.Single().Branch.Should().Be("feat/cart");
        starter.Requests.Single().Use.Should().Be(BranchUse.Ask, "you are there to choose when the branch exists");
    }

    [Test]
    public async Task Raising_the_limit_lets_waiting_work_start()
    {
        var (engine, autopilot, starter) = await Host(maxAgents: 1);
        engine.Publish([Card("busy") with { ProcessId = 7, Trigger = "Started on its own from SHOP-1" }]);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);
        starter.Requests.Should().BeEmpty();

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxAuto = 2 }), CancellationToken.None);

        starter.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task Raising_the_limit_while_the_autopilot_is_busy_still_starts_the_waiting_work_at_once()
    {
        // Work started by hand queues while every slot is taken, and is still saving when the limit goes up: the
        // pump that the new limit asks for finds the autopilot busy. It must run as soon as the autopilot is free,
        // not at the next tick a minute later.
        var store = new HoldingSettingsStore();
        var starter = new FolderStarter();
        var engine = new HostEngine(new ListSource(), starter, time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, store) { RepositoryExists = _ => true, TickEvery = TimeSpan.FromHours(1) };
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 1 }), CancellationToken.None);
        engine.Publish([Card("busy") with { ProcessId = 7 }]);

        store.HoldNext(AutopilotMemory.Section);
        var start = engine.ExecuteAsync(DeviceRef.ThisDesktop, new StartCommand("/code/shop", "Add a cart page"), CancellationToken.None).AsTask();
        await store.Held.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 2 }), CancellationToken.None);
        starter.Requests.Should().BeEmpty("the queued work is still being saved");
        store.Release();
        (await start).Message.Should().StartWith("Queued: waiting for a free Start slot");

        await Eventually(() => starter.Requests.Count == 1);
        starter.Requests[0].Branch.Should().Be("agent/add-a-cart-page");
        autopilot.Memory.Queue.Should().BeEmpty();
    }

    /// <summary>Settings kept in memory, where the next save of one section can be held until the test lets it go.</summary>
    private sealed class HoldingSettingsStore : ISettingsStore
    {
        private readonly InMemorySettingsStore _inner = new();
        private string? _hold;
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void HoldNext(string section) => _hold = section;

        public void Release() => _release.TrySetResult();

        public ValueTask<T> LoadAsync<T>(string section, T fallback, CancellationToken ct) => _inner.LoadAsync(section, fallback, ct);

        public async ValueTask SaveAsync<T>(string section, T value, CancellationToken ct)
        {
            if (Interlocked.CompareExchange(ref _hold, null, section) == section)
            {
                Held.TrySetResult();
                await _release.Task.WaitAsync(ct);
            }

            await _inner.SaveAsync(section, value, ct);
        }
    }

    [Test]
    public async Task Waiting_cards_are_never_stopped_by_the_kill_switch()
    {
        var (engine, autopilot, _) = await Host(maxAgents: 1);
        engine.Publish([Card("busy") with { ProcessId = 7, Trigger = "Started on its own from SHOP-1" }]);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        engine.Cards.Should().Contain(c => c.IsQueued);
        engine.Running().Should().ContainSingle().Which.Id.Should().Be("busy");
    }

    [Test]
    public async Task Limits_are_kept_on_the_host_within_sensible_bounds()
    {
        var store = new InMemorySettingsStore();
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        _ = new Autopilot(engine, store);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 0, MaxLong = 99, MaxAuto = -2, MaxHeavyJobs = 99 }), CancellationToken.None);

        result.Message.Should().Be("Saved: 1 Start, 50 Long and 1 Auto agent slots, 20 builds or test runs at once, and $25.00 a day.");
        (await store.LoadAsync(LimitSettings.Section, new LimitSettings(), CancellationToken.None)).Should().Be(new LimitSettings { MaxStart = 1, MaxLong = 50, MaxAuto = 1, MaxHeavyJobs = 20 });
    }

    [TestCase("dotnet test XtremeAgentDeck.Tests", true)]
    [TestCase("cd src && dotnet build -c Release", true)]
    [TestCase("npm run build", true)]
    [TestCase("npm test", true)]
    [TestCase("pytest -q", true)]
    [TestCase("cargo test", true)]
    [TestCase("./gradlew assembleDebug build", true)]
    [TestCase("make", true)]
    [TestCase("git status", false)]
    [TestCase("dotnet --info", false)]
    [TestCase("cat Makefile", false)]
    [TestCase("npm install", false)]
    public void Builds_and_test_runs_are_heavy(string command, bool heavy) => HeavyJobs.IsHeavy(command).Should().Be(heavy);

    [Test]
    public async Task Heavy_jobs_take_turns()
    {
        var gate = new HeavyJobGate(TimeProvider.System) { Max = 1 };

        (await gate.EnterAsync("a", "dotnet test", TimeSpan.FromSeconds(5), CancellationToken.None)).Should().BeTrue();
        var second = gate.EnterAsync("b", "npm test", TimeSpan.FromSeconds(5), CancellationToken.None);
        await Task.Delay(50);
        second.IsCompleted.Should().BeFalse("only one heavy job runs at a time");
        gate.IsWaiting("b").Should().BeTrue();
        gate.State().Waiting.Single().Command.Should().Be("npm test");

        gate.Leave("a");

        (await second).Should().BeTrue();
        gate.State().Running.Single().SessionId.Should().Be("b");
    }

    [Test]
    public async Task A_slot_never_given_back_is_taken_back()
    {
        var time = new ManualTime();
        var gate = new HeavyJobGate(time) { Max = 1, LeaseFor = TimeSpan.FromMinutes(30) };
        await gate.EnterAsync("crashed", "dotnet test", TimeSpan.FromSeconds(1), CancellationToken.None);

        time.Advance(TimeSpan.FromMinutes(31));

        (await gate.EnterAsync("next", "dotnet test", TimeSpan.FromSeconds(1), CancellationToken.None)).Should().BeTrue();
    }

    [Test]
    public async Task More_room_lets_the_waiting_ones_in()
    {
        var gate = new HeavyJobGate(TimeProvider.System) { Max = 1 };
        await gate.EnterAsync("a", "make", TimeSpan.FromSeconds(5), CancellationToken.None);
        var second = gate.EnterAsync("b", "make", TimeSpan.FromSeconds(5), CancellationToken.None);

        gate.SetMax(2);

        (await second).Should().BeTrue();
    }

    [Test]
    public async Task The_hook_holds_a_heavy_command_until_a_slot_is_free_and_the_card_says_so()
    {
        var gate = new HeavyJobGate(TimeProvider.System) { Max = 1 };
        var broker = new HookBroker(TimeProvider.System) { HeavyJobs = gate };
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        _ = new Autopilot(engine, new InMemorySettingsStore()) { HeavyJobs = gate };
        engine.Publish([Card("a"), Card("b")]);

        var first = await broker.HandleAsync(Bash("PreToolUse", "a", "dotnet test"), CancellationToken.None);
        first.Should().BeEmpty("it goes ahead as it would have");
        var second = broker.HandleAsync(Bash("PreToolUse", "b", "dotnet build"), CancellationToken.None);
        await Task.Delay(50);
        second.IsCompleted.Should().BeFalse();
        engine.Cards.Single(c => c.Id == "b").Detail.Should().Be("Waiting for a build slot (1 of 1 builds and test runs running)");
        engine.Cards.Single(c => c.Id == "b").Waiting.Should().Be(WaitingFor.BuildSlot);

        await broker.HandleAsync(Bash("PostToolUse", "a", "dotnet test"), CancellationToken.None);

        (await second).Should().BeEmpty();
        engine.Cards.Single(c => c.Id == "b").Waiting.Should().Be(WaitingFor.Nothing);
    }

    [Test]
    public async Task Light_commands_never_wait()
    {
        var gate = new HeavyJobGate(TimeProvider.System) { Max = 1 };
        var broker = new HookBroker(TimeProvider.System) { HeavyJobs = gate };
        await gate.EnterAsync("x", "dotnet test", TimeSpan.FromSeconds(1), CancellationToken.None);

        var answer = broker.HandleAsync(Bash("PreToolUse", "b", "git status"), CancellationToken.None);

        (await answer.WaitAsync(TimeSpan.FromSeconds(2))).Should().BeEmpty();
    }

    [Test]
    public void The_hooks_cover_the_end_of_each_tool_call()
    {
        var path = Path.Combine(Path.GetTempPath(), "agent-deck-tests", Guid.NewGuid().ToString("N"), "settings.json");

        HookInstaller.Install(path, "deck --agent-deck-hook");

        File.ReadAllText(path).Should().Contain("PostToolUse");
        HookInstaller.IsInstalled(path).Should().BeTrue();
    }

    private static HookCall Bash(string hookEvent, string session, string command) =>
        new(hookEvent, session, "/code/shop", "Bash", $"{{\"command\":\"{command}\"}}");
}
