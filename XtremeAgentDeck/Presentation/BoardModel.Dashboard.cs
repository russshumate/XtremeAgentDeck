using System.Runtime.CompilerServices;
using XtremeAgentDeck.Core.Dashboard;

namespace XtremeAgentDeck.Presentation;

/// <summary>
/// The dashboard beside the board and the feed: how much work is getting done, and how, over a range of days, in the
/// board's scope. Drawn from the daily history the host keeps, which reaches a companion through the host protocol.
/// </summary>
public partial record BoardModel
{
    /// <summary>How often an open dashboard asks the host again.</summary>
    public static TimeSpan DashboardRefresh { get; } = TimeSpan.FromMinutes(1);

    /// <summary>True while the dashboard shows in the main window in place of the board.</summary>
    public IState<bool> DashboardOpen => State<bool>.Value(this, () => false);

    public IState<bool> DashboardPoppedOut => State<bool>.Value(this, () => false);

    /// <summary>The dashboard in the main window: open, and not in a window of its own.</summary>
    public IFeed<bool> DashboardInMain => Feed.Combine(DashboardOpen, DashboardPoppedOut).Select(x => x.Item1 && !x.Item2);

    /// <summary>The board in the main window: the dashboard isn't over it.</summary>
    public IFeed<bool> BoardInMain => DashboardInMain.Select(d => !d);

    /// <summary>The board's lanes on a phone: the Board tab, with the dashboard not over it.</summary>
    public IFeed<bool> PhoneBoardShown => Feed.Combine(PhoneBoardTab, BoardInMain).Select(x => x.Item1 && x.Item2);

    /// <summary>The dashboard is somewhere on screen: worth asking the host.</summary>
    private IFeed<bool> DashboardShown => Feed.Combine(DashboardOpen, DashboardPoppedOut).Select(x => x.Item1 || x.Item2);

    /// <summary>The dashboard's pop-out button.</summary>
    public IFeed<bool> ShowsDashboardPopOut => DashboardPoppedOut.Select(out_ => CanPopOut && !out_);

    /// <summary>"Dashboard" or "Board" on the header button.</summary>
    public IFeed<string> DashboardButtonText => DashboardInMain.Select(open => open ? "Board" : "Dashboard");

    public async ValueTask ToggleDashboard(CancellationToken ct)
    {
        if (await DashboardPoppedOut)
        {
            PopOutRequests.Ask("dashboard"); // Already in a window of its own: bring it to the front.
            return;
        }

        await DashboardOpen.UpdateAsync(open => !open, ct);
    }

    /// <summary>On a phone: the Dashboard tab, beside Board and Feed.</summary>
    public async ValueTask ShowDashboardTab(CancellationToken ct) => await DashboardOpen.UpdateAsync(_ => true, ct);

    public async ValueTask CloseDashboard(CancellationToken ct) => await DashboardOpen.UpdateAsync(_ => false, ct);

    // ── Range ─────────────────────────────────────────────────────────────────

    private IFeed<DashboardSettings> DashboardSettingsNow =>
        Feed.Async(async ct => await Settings.LoadAsync(DashboardSettings.Section, new DashboardSettings(), ct));

    /// <summary>The ranges to pick from: this week, the last 7 or 30 days, the period, or your own.</summary>
    public IFeed<IImmutableList<string>> DashboardRanges => DashboardSettingsNow.Select(s => (IImmutableList<string>)DashboardRange.Names(s));

    public IState<string> DashboardRangeName => State<string>.Value(this, () => "Last 7 days");

    public IState<DateTimeOffset> DashboardFrom => State<DateTimeOffset>.Value(this, () => Time.GetLocalNow().Date.AddDays(-13));

    public IState<DateTimeOffset> DashboardTo => State<DateTimeOffset>.Value(this, () => Time.GetLocalNow().Date);

    /// <summary>True when the range is your own: its two dates show.</summary>
    public IFeed<bool> DashboardIsCustom => DashboardRangeName.Select(n => n == "Custom");

    private IFeed<int> DashboardTicks => Feed.AsyncEnumerable(Ticks);

    private async IAsyncEnumerable<int> Ticks([EnumeratorCancellation] CancellationToken ct)
    {
        for (var tick = 0; !ct.IsCancellationRequested; tick++)
        {
            yield return tick;
            try
            {
                await Task.Delay(DashboardRefresh, Time, ct);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    private sealed record DashboardData(DailyHistory? History, DashboardRange Range, string RangeName);

    /// <summary>The history from the host for the picked range, asked again every minute while the dashboard shows.</summary>
    private IFeed<DashboardData> DashboardHistory =>
        Feed.Combine(DashboardRangeName, DashboardFrom, DashboardTo, DashboardSettingsNow, DashboardShown, DashboardTicks)
            .SelectAsync(async (x, ct) =>
            {
                var (name, from, to, settings, shown, _) = x;
                var today = DateOnly.FromDateTime(Time.GetLocalNow().DateTime);
                var kind = DashboardRange.KindOf(name, settings);
                var first = DashboardRange.For(kind, today, settings, today.AddDays(-(DashboardRange.MaxDays - 1)),
                    DateOnly.FromDateTime(from.Date), DateOnly.FromDateTime(to.Date));
                if (!shown)
                {
                    return new DashboardData(null, first, name ?? "");
                }

                var history = await Runtime.Link.GetHistoryAsync(HistoryDays.StartOf(first.From, TimeZoneInfo.Local).AddDays(-1), ct);
                var firstDay = history is null ? (DateOnly?)null : FirstDay(history);
                var range = DashboardRange.For(kind, today, settings, firstDay, DateOnly.FromDateTime(from.Date), DateOnly.FromDateTime(to.Date));
                return new DashboardData(history, range, name ?? "");
            });

    private static DateOnly? FirstDay(DailyHistory history)
    {
        var moments = history.Sessions.Select(s => s.StartedAt)
            .Concat(history.PullRequests.Select(p => p.OpenedAt))
            .Concat(history.Tickets.Select(t => t.ClosedAt ?? DateTimeOffset.MaxValue))
            .Where(m => m != DateTimeOffset.MaxValue)
            .ToList();
        return moments.Count == 0 ? null : HistoryDays.DayOf(moments.Min(), TimeZoneInfo.Local);
    }

    // ── The report ────────────────────────────────────────────────────────────

    /// <summary>Everything the dashboard shows, in the board's scope.</summary>
    public IFeed<DashboardReport> Dashboard => Feed.Combine(DashboardHistory, Scope, AutopilotNow).Select(x =>
    {
        var (data, scope, autopilot) = x;
        return DashboardBuilder.Build(new DashboardInput(
            data.History ?? DailyHistory.Empty, scope, data.Range, data.RangeName, Time.GetUtcNow(), TimeZoneInfo.Local, autopilot.Limits.DailySpendLimit));
    });

    /// <summary>What Copy summary last said.</summary>
    public IState<string> SummaryMessage => State<string>.Value(this, () => "");

    /// <summary>Copies the summary of the range as text, for a weekly check-in.</summary>
    public async ValueTask CopySummary(CancellationToken ct)
    {
        var report = await Dashboard;
        if (report is not { Summary.Length: > 0 })
        {
            return;
        }

        await Dispatcher.ExecuteAsync(_ => TextClipboard.Copy(report.Summary), ct);
        await SummaryMessage.UpdateAsync(_ => "Copied. Paste it into your check-in.", ct);
    }

    public IListFeed<KeyFigure> DashboardFigures => Dashboard.Select(d => (IImmutableList<KeyFigure>)d.Figures).AsListFeed();

    /// <summary>Said when the host keeps no history (an older host): there is nothing to draw.</summary>
    public IFeed<string> DashboardProblem => DashboardHistory.Select(d => d.History is null
        ? "The host keeps no history yet, so there is nothing to draw. Update the app on the host to see the dashboard."
        : "");

    public IFeed<bool> HasDashboardProblem => DashboardProblem.Select(p => p.Length > 0);
}
