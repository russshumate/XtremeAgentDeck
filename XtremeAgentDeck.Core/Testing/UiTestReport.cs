using System.Diagnostics;
using System.Xml.Linq;

namespace XtremeAgentDeck.Core.Testing;

/// <summary>One check of the running app, and how it went.</summary>
public sealed record UiCheck(string Name, bool Passed, string Message, TimeSpan Took, string? Screenshot = null);

/// <summary>
/// The results of the app's own UI checks (run with --ui-test): written as JUnit XML so CI shows each check, with the
/// exit code saying whether all passed.
/// </summary>
public sealed class UiTestReport
{
    private readonly List<UiCheck> _checks = [];

    public IReadOnlyList<UiCheck> Checks => _checks;

    public bool AllPassed => _checks.Count > 0 && _checks.All(c => c.Passed);

    /// <summary>0 when every check passed, 1 otherwise (none run counts as a failure).</summary>
    public int ExitCode => AllPassed ? 0 : 1;

    /// <summary>How many checks have run.</summary>
    public int Count => _checks.Count;

    /// <summary>
    /// Runs one check: it passes unless it throws. A failing check can leave a screenshot, taken first, and then
    /// <paramref name="recover"/> puts the app back where the next check starts, so one failure doesn't fail the rest.
    /// </summary>
    public async Task RunAsync(string name, Func<Task> check, Func<string, Task<string?>>? screenshot = null, Func<Task>? recover = null)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            await check();
            _checks.Add(new UiCheck(name, true, "", watch.Elapsed));
        }
        catch (Exception e)
        {
            var shot = screenshot is null ? null : await screenshot(name);
            var message = e.Message;
            if (recover is not null)
            {
                try
                {
                    await recover();
                }
                catch (Exception lost)
                {
                    message += $" Then could not get back to the start: {lost.Message}";
                }
            }

            _checks.Add(new UiCheck(name, false, message, watch.Elapsed, shot));
        }
    }

    /// <summary>The report as JUnit XML.</summary>
    public string ToJUnit(string suite = "UI")
    {
        var failures = _checks.Count(c => !c.Passed);
        var cases = _checks.Select(c =>
        {
            var element = new XElement("testcase",
                new XAttribute("classname", suite),
                new XAttribute("name", c.Name),
                new XAttribute("time", c.Took.TotalSeconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)));
            if (!c.Passed)
            {
                element.Add(new XElement("failure", new XAttribute("message", c.Message), c.Screenshot is null ? c.Message : $"{c.Message}\nScreenshot: {c.Screenshot}"));
            }

            return element;
        });
        return new XDocument(new XElement("testsuites",
            new XElement("testsuite",
                new XAttribute("name", suite),
                new XAttribute("tests", _checks.Count),
                new XAttribute("failures", failures),
                cases))).ToString();
    }

    /// <summary>One line per check, for the console.</summary>
    public string Summary() =>
        string.Join("\n", _checks.Select(c => $"{(c.Passed ? "PASS" : "FAIL")}  {c.Name}{(c.Passed ? "" : $": {c.Message}")}"))
        + $"\n{_checks.Count(c => c.Passed)} of {_checks.Count} checks passed.";
}

/// <summary>Thrown by a UI check that finds the app not as expected.</summary>
public sealed class UiCheckFailed(string message) : Exception(message);
