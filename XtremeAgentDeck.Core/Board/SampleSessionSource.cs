namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// Made-up sessions for the first board screen, until real session discovery arrives.
/// The projects, branches and tasks are fictional.
/// </summary>
public sealed class SampleSessionSource(TimeProvider time) : ISessionSource
{
    public SampleSessionSource() : this(TimeProvider.System) { }

    public ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        DateTimeOffset Ago(int minutes) => now.AddMinutes(-minutes);

        IReadOnlyList<SessionCard> sessions =
        [
            new("s1", "Add rate limiting to the public API", "storefront-api", "feat/rate-limits", "Claude Code",
                SessionStatus.NeedsYou, "Permission: Bash · run the database migration", Ago(42)) { Wait = WaitKind.Permission },
            new("s2", "Fix flaky checkout test", "storefront-web", "fix/checkout-flake", "Claude Code",
                SessionStatus.NeedsYou, "Asks: keep the retry or remove the test?", Ago(18)) { Wait = WaitKind.Question },
            new("s3", "Release notes for 2.4", "docs-site", "docs/release-2.4", "Claude Code",
                SessionStatus.NeedsYou, "The release notes are drafted in docs/releases/2.4.md.", Ago(5)) { Wait = WaitKind.TurnEnded },

            new("s4", "Migrate image uploads to streaming", "storefront-api", "feat/stream-uploads", "Claude Code",
                SessionStatus.Working, "Running the test suite (212 of 480)", Ago(1)),
            new("s5", "Dark mode for the settings page", "storefront-web", "feat/settings-dark", "Claude Code",
                SessionStatus.Working, "Editing SettingsPage.xaml", Ago(3)),
            new("s6", "Upgrade the logging library", "billing-worker", "chore/logging-upgrade", "Claude Code",
                SessionStatus.Working, "Queued: waiting for a free slot", Ago(9)),

            new("s7", "Paginate the orders endpoint", "storefront-api", "feat/orders-paging", "Claude Code",
                SessionStatus.ReadyToReview, "Pull request #318 opened, checks passed", Ago(55)),
            new("s8", "Tidy up the onboarding copy", "docs-site", "docs/onboarding-copy", "Claude Code",
                SessionStatus.ReadyToReview, "Pull request #77 opened, checks running", Ago(130)),

            new("s9", "Retry failed webhook deliveries", "billing-worker", "feat/webhook-retry", "Claude Code",
                SessionStatus.Done, "Merged and deployed", Ago(60 * 5)),
            new("s10", "Remove the legacy search page", "storefront-web", "chore/remove-legacy-search", "Claude Code",
                SessionStatus.Done, "Merged, ticket closed", Ago(60 * 26)),
            new("s11", "Export reports as CSV", "billing-worker", "feat/csv-export", "Claude Code",
                SessionStatus.Done, "Branch merged into main", Ago(60 * 3)),
        ];

        // Made-up folders, one per project, so the details panel has one to show.
        sessions = [.. sessions.Select(s => s with { Folder = Path.Combine("~", "code", s.Project) })];
        return ValueTask.FromResult(sessions);
    }

    /// <summary>A made-up timeline that fits the card: a prompt, some work, and where it stands now.</summary>
    public ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct)
    {
        var end = card.LastActivity;
        DateTimeOffset Before(int minutes) => end.AddMinutes(-minutes);

        var prompt = $"{card.Title}. Work in {card.Branch} and keep the tests green.";
        var plan = $"I'll start by reading how {card.Project} is laid out, then make the change in small steps.";
        var timeline = new List<TimelineEntry>
        {
            new(Before(48), TimelineKind.Prompt, prompt),
            new(Before(47), TimelineKind.Reply, plan),
            new(Before(46), TimelineKind.ToolRun, "Grep: find the code that handles it"),
            new(Before(41), TimelineKind.ToolRun, "Read: the files it touches"),
            new(Before(30), TimelineKind.ToolRun, "Edit: make the change"),
            new(Before(22), TimelineKind.ToolRun, "Bash: run the tests"),
        };
        var messages = new List<SessionMessage>
        {
            new(Before(48), MessageRole.You, prompt),
            new(Before(47), MessageRole.Agent, plan),
        };

        if (card.IsUrgent)
        {
            timeline.Add(new(end, TimelineKind.Wait, card.Detail));
            messages.Add(new(end, MessageRole.Agent, $"The change is ready, but I need you before I go on.\n\n{card.Detail}"));
        }
        else
        {
            timeline.Add(new(end, TimelineKind.Reply, card.Detail));
            messages.Add(new(end, MessageRole.Agent, card.Detail));
        }

        timeline.Reverse();
        messages.Reverse();
        return ValueTask.FromResult(new SessionDetails(card, [.. timeline], [.. messages]) { StartedAt = Before(48) });
    }
}
