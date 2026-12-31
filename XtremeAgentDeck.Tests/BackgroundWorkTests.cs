using System.Text.Json;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// A session whose turn ended while its own background work runs (a test run, a build) is at work, not waiting for you:
/// its agent picks up again by itself when that work reports back. Read from recorded transcripts in the format Claude
/// Code writes: the start in the tool's result, the end as a task notification.
/// </summary>
public class BackgroundWorkTests
{
    /// <summary>Ten minutes after the agent sent its tests to the background, in the recorded transcripts' time.</summary>
    private static readonly DateTimeOffset At = new(2026, 12, 20, 10, 12, 0, TimeSpan.Zero);

    /// <summary>When the session's process started, before any of the recorded work.</summary>
    private static readonly DateTimeOffset ProcessStart = new(2026, 12, 20, 9, 59, 0, TimeSpan.Zero);

    private const string Folder = "C:\\code\\shop";

    private string _home = "";

    [SetUp]
    public void SetUp()
    {
        _home = Path.Combine(Path.GetTempPath(), "agentdeck-background-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_home, "sessions"));
        Directory.CreateDirectory(Path.Combine(_home, "projects", ClaudeCodeSessionSource.EncodeFolder(Folder)));
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_home, recursive: true);

    private static string Recorded(string name) =>
        Path.Combine(TestContext.CurrentContext.TestDirectory, "Recorded", "claude-code", "background", name);

    [Test]
    public void The_reader_follows_a_background_task_from_its_start_to_its_notification()
    {
        var running = TranscriptReader.Read(Recorded("running.jsonl"));
        running.Problem.Should().BeNull();
        running.BackgroundTasks.Should().ContainSingle().Which.Should().Be(
            new BackgroundTask("btests01", "Bash", "Run the test suite", new DateTimeOffset(2026, 12, 20, 10, 2, 6, TimeSpan.Zero)));
        running.PendingTools.Should().BeEmpty("the call that started it has its result");

        var stopped = TranscriptReader.Read(Recorded("stopped.jsonl"));
        stopped.BackgroundTasks.Should().BeEmpty("its notification says it completed");
        stopped.LastPromptAt.Should().Be(new DateTimeOffset(2026, 12, 20, 10, 0, 1, TimeSpan.Zero),
            "a task's notice to the agent isn't a prompt you typed");
    }

    [Test]
    public async Task A_session_with_its_tests_running_in_the_background_is_working()
    {
        var card = await CardFor("running.jsonl", "idle");

        card.Status.Should().Be(SessionStatus.Working);
        card.Wait.Should().Be(WaitKind.None);
        card.Detail.Should().Be("Running in the background: tests");
        card.Background.Should().Be("tests");
        card.IsInBackground.Should().BeTrue();
        AgentSlots.HoldsSlot(card).Should().BeTrue("it is at work like any session at work");
    }

    [Test]
    public async Task When_the_work_reports_back_and_the_agent_picks_up_again_it_stays_working()
    {
        var card = await CardFor("resumed.jsonl", "busy");

        card.Status.Should().Be(SessionStatus.Working);
        card.Detail.Should().Be("Using Read");
        card.IsInBackground.Should().BeFalse("nothing runs in the background any more");
    }

    [Test]
    public async Task When_the_work_reports_back_and_the_agent_stops_it_needs_you()
    {
        var card = await CardFor("stopped.jsonl", "idle");

        card.Status.Should().Be(SessionStatus.NeedsYou);
        card.Wait.Should().Be(WaitKind.TurnEnded);
        card.Detail.Should().Be("All 195 tests passed. The arrow keys move between cards in every lane.");
        card.IsInBackground.Should().BeFalse();
    }

    [Test]
    public async Task A_question_while_the_work_runs_needs_you()
    {
        var card = await CardFor("question.jsonl", "idle");

        card.Status.Should().Be(SessionStatus.NeedsYou);
        card.Wait.Should().Be(WaitKind.Question);
        card.IsInBackground.Should().BeFalse();
    }

    [Test]
    public async Task A_permission_prompt_while_the_work_runs_needs_you()
    {
        var card = await CardFor("running.jsonl", "waiting");

        card.Status.Should().Be(SessionStatus.NeedsYou);
        card.Wait.Should().Be(WaitKind.Permission);
    }

    [Test]
    public async Task Background_work_from_an_earlier_process_of_the_session_died_with_it()
    {
        var card = await CardFor("running.jsonl", "idle", processStart: new DateTimeOffset(2026, 12, 20, 10, 5, 0, TimeSpan.Zero));

        card.Status.Should().Be(SessionStatus.NeedsYou, "the session was restarted after its tests were sent to the background");
        card.Wait.Should().Be(WaitKind.TurnEnded);
    }

    [Test]
    public void Work_started_before_your_last_prompt_no_longer_keeps_it_at_work()
    {
        var live = new LiveSession(1, "s", Folder, null, "idle", StartedAt: At.AddHours(-2));
        var task = new BackgroundTask("w", "Bash", "Watch the inbox", At.AddMinutes(-30));
        var transcript = new TranscriptSummary { SessionId = "s", LastPromptAt = At.AddHours(-1), BackgroundTasks = [task] };

        SessionRules.WithLiveBackground(live, transcript).BackgroundTasks.Should().ContainSingle("it belongs to the turn that just ended");
        SessionRules.WithLiveBackground(live, transcript with { LastPromptAt = At.AddMinutes(-5) }).BackgroundTasks
            .Should().BeEmpty("a watch started turns ago doesn't hide a session that has since talked to you");
        SessionRules.WithLiveBackground(null, transcript).BackgroundTasks.Should().BeEmpty("an ended process took its work with it");
    }

    [TestCase("Run the test suite", "Bash", "tests")]
    [TestCase("dotnet build App.csproj -c Release", "Bash", "a build")]
    [TestCase("python inbox.py watch", "Bash", "a watch")]
    [TestCase("Copy the logs", "Bash", "a command")]
    [TestCase("Review the diff", "Agent", "an agent")]
    public void What_runs_in_the_background_in_a_few_words(string what, string tool, string words) =>
        SessionRules.BackgroundOf([new BackgroundTask("t", tool, what, At)]).Should().Be(words);

    [Test]
    public void Several_tasks_in_the_background_read_as_one_line()
    {
        BackgroundTask Task(string what) => new(what, "Bash", what, At);

        SessionRules.BackgroundOf([]).Should().BeEmpty();
        SessionRules.BackgroundOf([Task("Run the tests"), Task("Build the app")]).Should().Be("tests and a build");
        SessionRules.BackgroundOf([Task("Copy a"), Task("Copy b")]).Should().Be("2 commands");
        SessionRules.BackgroundOf([Task("Run the tests"), Task("Build the app"), Task("Copy a")]).Should().Be("3 tasks");
    }

    [Test]
    public void An_agent_launched_to_run_on_its_own_is_background_work_until_it_reports()
    {
        string[] lines =
        [
            """{"type":"assistant","isSidechain":false,"cwd":"C:\\code\\shop","timestamp":"2026-12-20T10:00:00.000Z","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_agent","name":"Agent","input":{"description":"Review the diff","run_in_background":true}}]}}""",
            """{"type":"user","isSidechain":false,"cwd":"C:\\code\\shop","timestamp":"2026-12-20T10:00:01.000Z","message":{"role":"user","content":[{"tool_use_id":"toolu_agent","type":"tool_result","content":[{"type":"text","text":"Async agent launched successfully."}]}]},"toolUseResult":{"isAsync":true,"status":"async_launched","agentId":"a0123456789abcdef","description":"Review the diff"}}""",
        ];
        var started = TranscriptReader.Scan(lines, new TranscriptSummary(), fromHead: true);
        started.BackgroundTasks.Should().ContainSingle().Which.Id.Should().Be("a0123456789abcdef");

        string[] reported = [.. lines, """{"type":"queue-operation","operation":"enqueue","timestamp":"2026-12-20T10:05:00.000Z","content":"<task-notification>\n<task-id>a0123456789abcdef</task-id>\n<status>completed</status>\n</task-notification>"}"""];
        TranscriptReader.Scan(reported, new TranscriptSummary(), fromHead: true).BackgroundTasks.Should().BeEmpty();
    }

    [Test]
    public async Task No_waits_for_you_notification_while_the_work_runs_and_one_once_the_agent_stops()
    {
        var planner = new NotificationPlanner(SecretMasker.Default, new ManualTime()) { Zone = TimeZoneInfo.Utc };
        var working = await CardFor("running.jsonl", "idle");
        planner.OnBoard([working with { Status = SessionStatus.Working, Detail = "Using Bash" }]);

        planner.OnBoard([working]).Should().BeEmpty("the agent waits for its own tests, not for you");
        planner.OnBoard([working with { LastActivity = At.AddMinutes(1) }]).Should().BeEmpty();

        var stopped = await CardFor("stopped.jsonl", "idle");
        planner.OnBoard([stopped with { Id = working.Id }]).Should().ContainSingle()
            .Which.Kind.Should().Be(NotificationKind.NeedsYou);
    }

    [Test]
    public async Task Companions_see_the_same_background_state()
    {
        var card = await CardFor("running.jsonl", "idle");

        var back = (BoardSnapshot)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(new BoardSnapshot(1, [CardData.From(card)])));
        var seen = back.Cards.Single().ToCard();

        seen.Status.Should().Be(SessionStatus.Working);
        seen.Background.Should().Be("tests");
        seen.Detail.Should().Be("Running in the background: tests");
        CardData.From(Card("idle")).Background.Should().BeNull("a card with nothing in the background leaves it out of what travels");
    }

    /// <summary>The card the source makes from a recorded transcript, with its process running in the given state.</summary>
    private async Task<SessionCard> CardFor(string recorded, string status, DateTimeOffset? processStart = null)
    {
        var sessionId = Path.GetFileNameWithoutExtension(recorded) switch
        {
            "running" => "bg-running",
            "resumed" => "bg-resumed",
            "stopped" => "bg-stopped",
            _ => "bg-question",
        };
        File.Copy(Recorded(recorded), Path.Combine(_home, "projects", ClaudeCodeSessionSource.EncodeFolder(Folder), sessionId + ".jsonl"));
        File.WriteAllText(Path.Combine(_home, "sessions", "4242.json"), JsonSerializer.Serialize(new
        {
            pid = 4242,
            sessionId,
            cwd = Folder,
            startedAt = (processStart ?? ProcessStart).ToUnixTimeMilliseconds(),
            status,
            entrypoint = "claude-desktop",
        }));

        var source = new ClaudeCodeSessionSource(new ClaudeCodeOptions { Home = _home }, new FixedTime(At), pid => pid == 4242);
        var cards = await source.GetSessionsAsync(CancellationToken.None);
        return cards.Single(c => c.Id == sessionId);
    }
}
