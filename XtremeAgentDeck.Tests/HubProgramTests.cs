using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The Hub as its own process, with made-up Claude Code files: no Deck, no window.</summary>
public class HubProgramTests
{
    private readonly List<Process> _started = [];
    private string _root = "";

    private string Data => Path.Combine(_root, "data");

    private string Claude => Path.Combine(_root, "claude");

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("hub-program-").FullName;
        Directory.CreateDirectory(Path.Combine(Claude, "sessions"));
        Directory.CreateDirectory(Path.Combine(Claude, "projects"));
    }

    [TearDown]
    public async Task TearDown()
    {
        foreach (var process in _started)
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }

            process.Dispose();
        }

        _started.Clear();

        // The Hub keeps its key in this computer's secure store; leave none behind.
        var secrets = SecretStores.ForThisMachine();
        if (secrets.IsAvailable)
        {
            await secrets.DeleteAsync(AppData.SecretName("link:host-key", Data), CancellationToken.None);
        }

        Directory.Delete(_root, recursive: true);
    }

    private Process Hub(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in (string[])[Path.Combine(AppContext.BaseDirectory, "XtremeAgentDeck.Hub.dll"), .. args, "--data-dir", Data, "--claude-home", Claude])
        {
            start.ArgumentList.Add(arg);
        }

        var process = Process.Start(start)!;
        _started.Add(process);
        return process;
    }

    private async Task<Process> StartHub(CancellationToken ct)
    {
        var hub = Hub();
        await WaitUntil(() => LocalHubInfo.Read(Path.Combine(Data, "hub.json")) is not null && File.Exists(Path.Combine(Data, "hooks.json")));
        hub.HasExited.Should().BeFalse();
        return hub;
    }

    /// <summary>What Claude Code does at a hook: runs the command, writes the call to it and reads its answer.</summary>
    private async Task<string> Hook(object call, CancellationToken ct)
    {
        var hook = Hub(HookInstaller.Marker);
        await hook.StandardInput.WriteAsync(JsonSerializer.Serialize(call));
        hook.StandardInput.Close();
        var answer = await hook.StandardOutput.ReadToEndAsync(ct);
        await hook.WaitForExitAsync(ct);
        return answer;
    }

    [Test]
    public async Task With_no_deck_the_hub_serves_the_board_answers_and_approvals_then_stops_cleanly()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = cts.Token;
        File.WriteAllText(Path.Combine(Claude, "sessions", $"{Environment.ProcessId}.json"),
            JsonSerializer.Serialize(new { pid = Environment.ProcessId, sessionId = "s1", cwd = _root, name = "Rename the cart", status = "idle" }));
        var hub = await StartHub(ct);
        await using var link = new LocalHubLink(Path.Combine(Data, "hub.json"));
        var source = new LinkedSessionSource(link);
        IReadOnlyList<SessionCard> board = [];
        IReadOnlyList<Approval> approvals = [];
        source.ApprovalsChanged += (_, a) => approvals = [.. a];
        _ = Task.Run(async () =>
        {
            await foreach (var cards in source.WatchAsync(ct))
            {
                board = cards;
            }
        }, ct);
        await WaitUntil(() => board.Any(c => c.Id == "s1"));

        // A session stops while you are away, and is answered. A reply sent before it waits is kept and given to it as
        // soon as it stops, so it may have its answer before any reply counts as sent.
        (await link.SendAsync(new AwayCommand(true), ct)).Succeeded.Should().BeTrue();
        var stopped = Hook(new { hook_event_name = "Stop", session_id = "s1", cwd = _root }, ct);
        CommandResult reply;
        do
        {
            await Task.Delay(100, ct);
            reply = await link.SendAsync(new ReplyCommand("s1", "Yes, rename it"), ct);
        }
        while (!reply.Succeeded && !stopped.IsCompleted);
        JsonNode.Parse(await stopped)!["reason"]!.GetValue<string>().Should().EndWith("Yes, rename it");

        // A session asks for permission, and gets it.
        var asked = Hook(new { hook_event_name = "PermissionRequest", session_id = "s1", cwd = _root, tool_name = "Bash", tool_input = new { command = "dotnet test" } }, ct);
        await WaitUntil(() => approvals.Count == 1);
        (await link.SendAsync(new DecideCommand(approvals[0].Id, true), ct)).Succeeded.Should().BeTrue();
        (await asked).Should().Contain("allow");

        // A second Hub leaves the first alone.
        var before = File.ReadAllText(Path.Combine(Data, "hooks.json"));
        var second = Hub();
        await second.WaitForExitAsync(ct);
        second.ExitCode.Should().Be(0);
        File.ReadAllText(Path.Combine(Data, "hooks.json")).Should().Be(before);
        hub.HasExited.Should().BeFalse();

        var stop = Hub("--stop");
        await stop.WaitForExitAsync(ct);
        stop.ExitCode.Should().Be(0, await stop.StandardOutput.ReadToEndAsync(ct));
        await hub.WaitForExitAsync(ct);
        hub.ExitCode.Should().Be(0);
        File.Exists(Path.Combine(Data, "hub.json")).Should().BeFalse();
        File.Exists(Path.Combine(Data, "hooks.json")).Should().BeFalse();
        var log = File.ReadAllText(Path.Combine(Data, "hub.log"));
        log.Should().Contain("The Hub started").And.Contain("already have a host").And.EndWith("The Hub stopped." + Environment.NewLine);
    }

    [Test]
    public async Task After_a_crash_the_next_hub_takes_over()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var first = await StartHub(cts.Token);
        var old = LocalHubInfo.Read(Path.Combine(Data, "hub.json"))!;
        first.Kill();
        await first.WaitForExitAsync(cts.Token);
        File.Exists(Path.Combine(Data, "hub.json")).Should().BeTrue("a killed program cleans nothing up");

        Hub();

        await WaitUntil(() => LocalHubInfo.Read(Path.Combine(Data, "hub.json")) is { } now && now.Secret != old.Secret);
    }

    [Test]
    public async Task Stopping_when_no_hub_runs_says_so()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stop = Hub("--stop");

        await stop.WaitForExitAsync(cts.Token);

        stop.ExitCode.Should().Be(1);
        (await stop.StandardOutput.ReadToEndAsync(cts.Token)).Should().Contain("No Hub to stop");
    }

    [Test]
    public async Task Only_a_program_that_allows_it_can_be_told_to_quit()
    {
        var info = Path.Combine(_root, "hub.json");
        await using var app = new LocalHubEndpoint(new HostEngine(new ListSource(), new FakeStarter()), "Desk");
        app.Start(info);

        (await LocalHubLink.QuitHubAsync(info, TimeSpan.FromMilliseconds(500), CancellationToken.None)).Should().BeFalse();
    }

    [Test]
    public async Task A_paired_device_cannot_make_the_host_quit()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([HostEngineTests.Card("a")]);
        await using var server = await PairingTests.StartHost(engine);
        var (host, me) = await PairingTests.Pair(server);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var frames = await WebSocketFrameChannel.ConnectAsync(PairingInvite.LinkAddress(host.Addresses[0]), cts.Token);
        var channel = await SecureChannel.ConnectAsync(frames, me.Keys, host.HostKeyBytes, cts.Token);
        await channel.SendAsync(ProtocolCodec.Encode(new Introduce("Phone", "")), cts.Token);
        await channel.ReceiveAsync(cts.Token);

        await channel.SendAsync(ProtocolCodec.Encode(new QuitHub()), cts.Token);
        await channel.SendAsync(ProtocolCodec.Encode(new Subscribe(0)), cts.Token);

        (await channel.ReceiveAsync(cts.Token)).Should().NotBeNull("the host is still there");
    }

    [Test]
    public void One_program_at_a_time_holds_the_lock()
    {
        var path = Path.Combine(_root, "hub.lock");
        var first = HubLock.TryTake(path);

        first.Should().NotBeNull();
        HubLock.TryTake(path).Should().BeNull();
        first!.Dispose();
        using var next = HubLock.TryTake(path);
        next.Should().NotBeNull();
    }

    [Test]
    public async Task Two_programs_saving_settings_at_once_lose_nothing()
    {
        var path = Path.Combine(_root, "settings.json");
        var hub = new JsonFileSettingsStore(path);
        var deck = new JsonFileSettingsStore(path);

        await Task.WhenAll(Enumerable.Range(0, 20).SelectMany(i => new[]
        {
            Task.Run(async () => await hub.SaveAsync($"hub{i}", i, CancellationToken.None)),
            Task.Run(async () => await deck.SaveAsync($"deck{i}", i, CancellationToken.None)),
        }));

        ((JsonObject)JsonNode.Parse(File.ReadAllText(path))!).Should().HaveCount(40);
    }

    [Test]
    public async Task Settings_busy_for_a_moment_are_not_taken_for_empty()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Only Windows keeps a reader out of a file that is open.");
        }

        var path = Path.Combine(_root, "settings.json");
        var store = new JsonFileSettingsStore(path);
        await store.SaveAsync("remote", 1, CancellationToken.None);
        var busy = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var save = Task.Run(async () => await store.SaveAsync("board", 2, CancellationToken.None));
        await Task.Delay(200);
        await busy.DisposeAsync();

        await save;

        (await store.LoadAsync("remote", 0, CancellationToken.None)).Should().Be(1);
    }

    [Test]
    public void Hooks_already_installed_follow_the_hub()
    {
        var path = Path.Combine(_root, "settings.json");
        HookInstaller.UpdateProgram(path, "/apps/Hub").Should().BeFalse("there is no file");
        File.WriteAllText(path, """{ "model": "opus" }""");
        HookInstaller.UpdateProgram(path, "/apps/Hub").Should().BeFalse("they were never installed");
        HookInstaller.Install(path, HookInstaller.CommandFor("/apps/Deck"));

        HookInstaller.UpdateProgram(path, "/apps/Hub").Should().BeTrue();

        File.ReadAllText(path).Should().NotContain("/apps/Deck").And.Contain("/apps/Hub");
        HookInstaller.IsInstalled(path).Should().BeTrue();
        HookInstaller.UpdateProgram(path, "/apps/Hub").Should().BeFalse("nothing is left to change");
    }

    [Test]
    public void Hooks_of_a_copy_with_another_data_folder_are_left_alone()
    {
        var path = Path.Combine(_root, "settings.json");
        HookInstaller.Install(path, HookInstaller.CommandFor("/apps/Deck") + " --data-dir \"/elsewhere\"");

        HookInstaller.UpdateProgram(path, "/apps/Hub").Should().BeFalse();

        File.ReadAllText(path).Should().Contain("/apps/Deck");
    }

    [Test]
    public void A_full_log_starts_over_and_keeps_the_one_before()
    {
        var path = Path.Combine(_root, "hub.log");
        var log = new LogFile(path, TimeProvider.System, maxBytes: 100);

        for (var i = 0; i < 10; i++)
        {
            log.Add($"line {i} with some words to fill it");
        }

        File.ReadAllText(path).Should().Contain("line 9").And.NotContain("line 0");
        new FileInfo(log.OldPath).Length.Should().BeLessThan(200);
    }
}
