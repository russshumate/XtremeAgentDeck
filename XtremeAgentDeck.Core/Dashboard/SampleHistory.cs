using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Dashboard;

/// <summary>
/// Made-up history for the sample sessions: six weeks of tickets, sessions and pull requests in the three sample
/// projects, so the dashboard looks lived-in for screenshots, demos and the UI checks. The same every time for the
/// same day: it is drawn from a fixed seed.
/// </summary>
public static class SampleHistory
{
    /// <summary>How many days back the made-up history goes.</summary>
    public const int Days = 42;

    private static readonly (string Project, int Weight)[] Projects = [("agent-deck", 60), ("agent-deck-relay", 25), ("agent-deck-site", 15)];

    private static readonly string[] Titles =
    [
        "Show the feed beside the board", "Keep tokens in the secure store", "Arrow keys move between cards", "Settings page with Connections",
        "Pair a phone with the host", "Turn a ticket into agent work", "Encrypt messages end to end", "Keep cards on screen when the board updates",
        "Publish the roadmap page", "Focus the board on one scope", "Archive finished sessions", "Pause a session with a note",
        "Search the board and the feed", "Approvals inbox on the phone", "Kill switch for every agent", "Notifications with quick replies",
        "Read-only view for a teammate", "Start work from a GitHub issue", "Follow a pull request to the merge", "Daily spend limit",
        "Clean up merged worktrees", "Digest of what happened while away", "High contrast colours", "Screen reader names for cards",
        "Welcome on first run", "Pop the feed out into a window", "Relay reconnects after sleep", "Shrink the relay image",
        "Docs: run a second copy as a companion", "Release builds for every platform", "Web demo on the project site", "Card borders in the dark theme",
        "Summary before a triggered start", "Limit builds running at once", "Show why a card needs you", "Group cards by project",
        "Hide secrets in remote views", "Faster board on slow links", "Report an issue from the app", "Outlook mail that needs you",
    ];

    /// <summary>The made-up history up to <paramref name="now"/>, with days counted in <paramref name="zone"/>.</summary>
    public static DailyHistory Make(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var today = HistoryDays.DayOf(now, zone);
        var random = new Random(today.DayNumber);
        var number = 100;
        var titled = 0;
        var order = Enumerable.Range(0, Titles.Length).OrderBy(_ => random.Next()).ToArray();
        string NextTitle() => Titles[order[titled++ % order.Length]];
        var tickets = new List<TicketFact>();
        var sessions = new List<SessionFact>();
        var pullRequests = new List<PullRequestFact>();

        string ProjectPick()
        {
            var roll = random.Next(100);
            foreach (var (project, weight) in Projects)
            {
                if ((roll -= weight) < 0)
                {
                    return project;
                }
            }

            return Projects[0].Project;
        }

        TicketFact NewTicket(DateTimeOffset at)
        {
            var key = $"DECK-{number++}";
            return new TicketFact(key, NextTitle(), "Jira", ProjectPick(), at) { Url = SampleSessionSource.TicketSite + key };
        }

        // A backlog already there when the history starts.
        var first = today.AddDays(-Days);
        for (var i = 0; i < 16; i++)
        {
            tickets.Add(NewTicket(HistoryDays.StartOf(first.AddDays(-random.Next(3, 30)), zone).AddHours(random.Next(9, 18))));
        }

        for (var day = first; day < today; day = day.AddDays(1))
        {
            var start = HistoryDays.StartOf(day, zone);
            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

            // The work picks up over the weeks: more sessions, and more of them land.
            var ramp = (day.DayNumber - first.DayNumber) / (double)Days;
            for (var i = weekend ? random.Next(0, 2) : random.Next(1, 4); i > 0; i--)
            {
                tickets.Add(NewTicket(start.AddMinutes(random.Next(8 * 60, 19 * 60))));
            }

            var count = weekend ? random.Next(0, 2) : random.Next(2, 4) + (int)Math.Round(ramp * 3);
            for (var i = 0; i < count; i++)
            {
                var begins = start.AddMinutes(random.Next(8 * 60, 20 * 60));
                var minutes = random.Next(25, 300);
                var ends = begins.AddMinutes(minutes);
                if (ends > now)
                {
                    continue;
                }

                var ticket = tickets.Where(t => t.ClosedAt is null && t.OpenedAt < begins && !sessions.Any(s => s.Tickets.Contains(t.Key)))
                    .OrderBy(_ => random.Next()).FirstOrDefault();
                var project = ticket?.Project ?? ProjectPick();
                var title = ticket?.Title ?? NextTitle();
                var slug = string.Join('-', title.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3)).Replace(":", "");
                var branch = ticket is null ? $"agent/{slug}" : $"agent/{ticket.Key.ToLowerInvariant()}-{slug}";
                var roll = random.Next(100);
                var ending = roll < 64 + (int)(ramp * 12) ? SessionEnding.Merged : roll < 86 ? SessionEnding.Reviewed : SessionEnding.Abandoned;

                // Waits on you: one to three, mostly short, now and then an hour or more.
                var waits = ImmutableList.CreateBuilder<WaitSpan>();
                var waited = 0.0;
                for (var w = random.Next(1, 4); w > 0; w--)
                {
                    var at = begins.AddMinutes(random.Next(5, Math.Max(6, minutes - 5)));
                    var length = random.Next(10) == 0 ? random.Next(60, 200) : random.Next(2, 35 - (int)(ramp * 15));
                    waits.Add(new WaitSpan(at, at.AddMinutes(length)));
                    waited += length;
                }

                var working = Math.Max(10, (minutes - waited) * 0.85);
                var rate = 0.8 + (random.NextDouble() * 1.4);
                var cost = Math.Round((decimal)(working / 60 * rate), 2);
                var days = HistoryDays.Split(begins, ends, zone).ToList();
                var total = days.Sum(d => d.Minutes);
                var fact = new SessionFact($"h{sessions.Count + 1}", title, project, begins)
                {
                    EndedAt = ends,
                    Ending = ending,
                    Folder = Path.Combine("~", "code", project),
                    Branch = branch,
                    Tickets = ticket is null ? [] : [ticket.Key],
                    Waits = [.. waits.OrderBy(w => w.From)],
                    Days = [.. days.Select(d => new SessionDay(d.Day, Math.Round(cost * (decimal)(d.Minutes / total), 2), working * d.Minutes / total))],
                    Columns =
                    [
                        new ColumnTime(SessionStatus.Working, working),
                        new ColumnTime(SessionStatus.NeedsYou, waited),
                        new ColumnTime(SessionStatus.ReadyToReview, random.Next(10, 120)),
                    ],
                };
                sessions.Add(fact);

                if (ending == SessionEnding.Abandoned)
                {
                    continue;
                }

                // Its pull request: opened near the end, merged hours later.
                var opened = ends.AddMinutes(-random.Next(5, 30));
                var merged = ending == SessionEnding.Merged ? ends.AddMinutes(random.Next(20, 18 * 60)) : (DateTimeOffset?)null;
                if (merged > now)
                {
                    merged = null;
                }

                var prNumber = 200 + pullRequests.Count;
                pullRequests.Add(new PullRequestFact("example/" + project, prNumber, title, project, opened)
                {
                    MergedAt = merged,
                    FirstChecks = random.Next(100) < 72 + (int)(ramp * 16) ? ChecksState.Passed : ChecksState.Failed,
                    SessionId = fact.Id,
                    Folder = fact.Folder,
                    Branch = branch,
                    Url = $"https://github.example.com/example/{project}/pull/{prNumber}",
                });

                if (ticket is not null && merged is { } landed && landed.AddMinutes(30) < now)
                {
                    tickets[tickets.IndexOf(ticket)] = ticket with { ClosedAt = landed.AddMinutes(random.Next(2, 30)) };
                }
            }

            // Some tickets are closed by hand: duplicates, questions answered, small fixes.
            if (!weekend && random.Next(3) == 0)
            {
                var stale = tickets.Where(t => t.ClosedAt is null && t.OpenedAt < start && !sessions.Any(s => s.Tickets.Contains(t.Key)))
                    .OrderBy(t => t.OpenedAt).FirstOrDefault();
                if (stale is not null)
                {
                    tickets[tickets.IndexOf(stale)] = stale with { ClosedAt = start.AddHours(random.Next(9, 18)) };
                }
            }
        }

        // Today's new tickets, before now.
        for (var i = 0; i < 2; i++)
        {
            var at = HistoryDays.StartOf(today, zone).AddMinutes(random.Next(8 * 60, 12 * 60));
            if (at < now)
            {
                tickets.Add(NewTicket(at));
            }
        }

        return new DailyHistory { Tickets = [.. tickets], Sessions = [.. sessions], PullRequests = [.. pullRequests] };
    }
}
