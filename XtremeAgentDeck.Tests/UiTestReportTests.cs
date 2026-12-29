using System.Xml.Linq;
using XtremeAgentDeck.Core.Testing;

namespace XtremeAgentDeck.Tests;

/// <summary>The report the app's own UI checks write for CI.</summary>
public class UiTestReportTests
{
    [Test]
    public async Task Each_check_is_a_test_case_and_a_failure_fails_the_run()
    {
        var report = new UiTestReport();

        await report.RunAsync("Board shows four columns", () => Task.CompletedTask);
        await report.RunAsync("Search narrows the board", () => throw new UiCheckFailed("Expected 1 card, found 3."), name => Task.FromResult<string?>($"shots/{name}.png"));

        report.ExitCode.Should().Be(1);
        var xml = XDocument.Parse(report.ToJUnit());
        var suite = xml.Root!.Element("testsuite")!;
        suite.Attribute("tests")!.Value.Should().Be("2");
        suite.Attribute("failures")!.Value.Should().Be("1");
        var failure = suite.Elements("testcase").Single(c => c.Attribute("name")!.Value == "Search narrows the board").Element("failure")!;
        failure.Attribute("message")!.Value.Should().Be("Expected 1 card, found 3.");
        failure.Value.Should().Contain("shots/Search narrows the board.png");
        report.Summary().Should().Contain("FAIL  Search narrows the board").And.EndWith("1 of 2 checks passed.");
    }

    [Test]
    public async Task All_passing_exits_with_zero()
    {
        var report = new UiTestReport();

        await report.RunAsync("One", () => Task.CompletedTask);

        report.ExitCode.Should().Be(0);
    }

    [Test]
    public async Task A_failed_check_recovers_after_its_screenshot_and_a_passing_one_never_does()
    {
        var report = new UiTestReport();
        var steps = new List<string>();
        Task Recover()
        {
            steps.Add("recover");
            return Task.CompletedTask;
        }

        await report.RunAsync("Passes", () => Task.CompletedTask, recover: Recover);
        await report.RunAsync("Fails", () => throw new UiCheckFailed("Waited 20 s for the inbox."), name =>
        {
            steps.Add("screenshot");
            return Task.FromResult<string?>(null);
        }, Recover);

        steps.Should().Equal("screenshot", "recover");
        report.Checks[1].Message.Should().Be("Waited 20 s for the inbox.");
    }

    [Test]
    public async Task A_recovery_that_fails_is_told_in_the_check_that_failed()
    {
        var report = new UiTestReport();

        await report.RunAsync("Fails", () => throw new UiCheckFailed("Waited 20 s for the inbox."),
            recover: () => throw new UiCheckFailed("No visible ButtonBase \u201CAutopilotBackButton\u201D."));

        report.Checks.Single().Message.Should().Be("Waited 20 s for the inbox. Then could not get back to the start: No visible ButtonBase \u201CAutopilotBackButton\u201D.");
    }

    [Test]
    public void No_checks_at_all_is_a_failure() => new UiTestReport().ExitCode.Should().Be(1);
}

/// <summary>Screenshots of failed checks, written as PNG.</summary>
public class PngWriterTests
{
    [Test]
    public void A_two_pixel_image_is_a_valid_png()
    {
        byte[] bgra = [255, 0, 0, 255, 0, 0, 255, 255]; // Blue, then red.

        var png = PngWriter.FromBgra(bgra, 2, 1);

        png[..8].Should().Equal(137, 80, 78, 71, 13, 10, 26, 10);
        System.Text.Encoding.ASCII.GetString(png, 12, 4).Should().Be("IHDR");
        System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4).Should().Be("IEND");
        // The CRC of an empty IEND chunk is fixed.
        png[^4..].Should().Equal(0xAE, 0x42, 0x60, 0x82);
    }
}
