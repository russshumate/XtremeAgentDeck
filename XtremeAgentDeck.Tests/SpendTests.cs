using XtremeAgentDeck.Core.Automation;
using static XtremeAgentDeck.Tests.AutoStartTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Cost per session from the usage the agent tool records, and the daily spend limit (XAD-59).</summary>
public class SpendTests
{
    private static string Line(string id, string model, string at, int input, int output, int cacheWrite = 0, int cacheRead = 0) =>
        $"{{\"type\":\"assistant\",\"timestamp\":\"{at}\",\"message\":{{\"id\":\"{id}\",\"model\":\"{model}\",\"content\":[{{\"type\":\"text\",\"text\":\"x\"}}],"
        + $"\"usage\":{{\"input_tokens\":{input},\"output_tokens\":{output},\"cache_creation_input_tokens\":{cacheWrite},\"cache_read_input_tokens\":{cacheRead}}}}}}}";

    private static string Transcript(params string[] lines)
    {
        var path = Path.Combine(Path.GetTempPath(), "agent-deck-tests", Guid.NewGuid().ToString("N") + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    [TestCase("claude-opus-5-6", 4, 20)]
    [TestCase("claude-opus-5-5-20261001", 4, 20)]
    [TestCase("claude-opus-5", 5, 25)]
    [TestCase("claude-opus-4-1-20250805", 15, 75)]
    [TestCase("claude-opus-4-5", 5, 25)]
    [TestCase("claude-sonnet-5-6", 2, 10)]
    [TestCase("claude-sonnet-4-6", 3, 15)]
    [TestCase("claude-haiku-4-5", 1, 5)]
    [TestCase("claude-fable-5-2", 8, 40)]
    [TestCase("some-other-model", 4, 20)]
    public void Prices_come_from_the_model(string model, int input, int output)
    {
        var price = PriceTable.For(model);

        price.Input.Should().Be(input);
        price.Output.Should().Be(output);
    }

    [Test]
    public void Cache_reads_and_writes_cost_what_the_price_page_says()
    {
        var cost = PriceTable.For("claude-opus-5-6").CostOf(new TokenUsage(1_000_000, 1_000_000, 1_000_000, 1_000_000, 1_000_000));

        cost.Should().Be(4m + 20m + 5m + 8m + 0.20m);
    }

    [Test]
    public void A_session_costs_each_model_call_once_whatever_the_lines_it_took()
    {
        var path = Transcript(
            Line("m1", "claude-opus-5-6", "2026-12-28T10:00:00Z", 100_000, 10_000),
            Line("m1", "claude-opus-5-6", "2026-12-28T10:00:01Z", 100_000, 10_000),
            Line("m2", "claude-sonnet-5-6", "2026-12-28T10:05:00Z", 0, 100_000, cacheRead: 1_000_000));
        var usage = new UsageTracker(TimeZoneInfo.Utc);

        var spend = usage.Read(path);

        // m1: 0.1M in at $4 + 0.01M out at $20 = $0.60; m2: 0.1M out at $10 + 1M cache reads at $0.10 = $1.10.
        spend.Total.Should().Be(1.70m);
        usage.SpentOn(new DateOnly(2026, 12, 28)).Should().Be(1.70m);
    }

    [Test]
    public void Spend_is_counted_on_the_day_it_happened_and_new_lines_are_read_as_they_come()
    {
        var path = Transcript(Line("m1", "claude-opus-5-6", "2026-12-27T23:00:00Z", 1_000_000, 0));
        var usage = new UsageTracker(TimeZoneInfo.Utc);
        usage.Read(path).Total.Should().Be(4m);

        File.AppendAllText(path, Line("m2", "claude-opus-5-6", "2026-12-28T08:00:00Z", 0, 1_000_000) + "\n");

        usage.Read(path).Total.Should().Be(24m);
        usage.SpentOn(new DateOnly(2026, 12, 27)).Should().Be(4m);
        usage.SpentOn(new DateOnly(2026, 12, 28)).Should().Be(20m);
    }

    [Test]
    public void A_half_written_line_waits_for_the_rest()
    {
        var full = Line("m1", "claude-opus-5-6", "2026-12-28T10:00:00Z", 1_000_000, 0);
        var path = Transcript();
        File.WriteAllText(path, full[..40]);
        var usage = new UsageTracker(TimeZoneInfo.Utc);
        usage.Read(path).Total.Should().Be(0m);

        File.AppendAllText(path, full[40..] + "\n");

        usage.Read(path).Total.Should().Be(4m);
    }

    [Test]
    public void The_cost_travels_with_the_card()
    {
        var card = Card("a") with { Cost = 1.24m };

        CardData.From(card).ToCard().CostText.Should().Be("$1.24");
        Card("b").CostText.Should().BeEmpty();
    }

    [Test]
    public async Task Past_the_days_limit_triggers_wait_until_tomorrow()
    {
        var meter = new FakeMeter { Spent = 30m };
        var (engine, _, starter) = await Host(StartRule);
        var autopilot = new Autopilot(engine, new Core.Settings.InMemorySettingsStore()) { RepositoryExists = _ => true, Spend = meter };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [StartRule] }), CancellationToken.None);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        starter.Requests.Should().BeEmpty();
        autopilot.Memory.Journal.Should().ContainSingle().Which.Text.Should()
            .Be("Today's spend limit is reached ($30.00 of $25.00): triggers wait until tomorrow; running agents finish their turn.");
        autopilot.State().SpendText.Should().StartWith("Today: $30.00 of $25.00. The limit is reached");

        meter.Spent = 0m; // A new day.
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        starter.Requests.Should().ContainSingle("new work is still new the next day");
    }

    [Test]
    public async Task Past_the_limit_you_can_still_start_work_by_hand()
    {
        var (engine, _, starter) = await Host(StartRule);
        _ = new Autopilot(engine, new Core.Settings.InMemorySettingsStore()) { Spend = new FakeMeter { Spent = 99m } };

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StartCommand("/code/shop", "Fix the cart"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        starter.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task No_limit_never_holds_anything()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var autopilot = new Autopilot(engine, new Core.Settings.InMemorySettingsStore()) { Spend = new FakeMeter { Spent = 1000m } };

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { DailySpendLimit = 0 }), CancellationToken.None);

        autopilot.SpendLimitReached().Should().BeFalse();
        autopilot.State().SpendText.Should().Be("Today: $1000.00, with no limit");
    }

    [Test]
    public async Task The_sample_host_has_made_up_costs()
    {
        var samples = new SampleSessionSource(TimeProvider.System);

        var cards = await samples.GetSessionsAsync(CancellationToken.None);

        cards.Count(c => c.HasCost).Should().BeGreaterThan(5);
        samples.SpentOn(DateTimeOffset.Now).Should().Be(cards.Sum(c => c.Cost));
    }

    private sealed class FakeMeter : ISpendMeter
    {
        public decimal Spent { get; set; }

        public decimal SpentOn(DateTimeOffset day) => Spent;
    }
}
