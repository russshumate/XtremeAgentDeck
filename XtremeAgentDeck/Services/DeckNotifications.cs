namespace XtremeAgentDeck.Services;

/// <summary>
/// The notifications this device shows: it follows the host's board and approvals, and keeps what is on screen. On a
/// companion and on the host alike, every text is masked.
/// </summary>
public sealed class DeckNotifications
{
    private readonly HostRuntime _runtime;
    private readonly ISettingsStore _settings;
    private readonly NotificationPlanner _planner;

    public DeckNotifications(HostRuntime runtime, ISettingsStore settings, TimeProvider time, XtremeAgentDeck.Core.Sessions.ClaudeCode.ISessionOpener opener)
    {
        _runtime = runtime;
        _settings = settings;
        _planner = new NotificationPlanner(runtime.Engine?.Masker ?? SecretMasker.Default, time);
        Stack = new NotificationStack(time) { CanOpenSessions = opener.IsSupported };
        runtime.Board.BoardUpdated += (_, cards) =>
        {
            // What is on screen follows the board first: a session that no longer waits takes its notification with it.
            Stack.Follow(cards);
            Stack.Add(_planner.OnBoard(cards));
        };
        runtime.Board.ApprovalsChanged += (_, approvals) =>
        {
            Stack.Add(_planner.OnApprovals(approvals));
            var waiting = approvals.Select(a => a.Id).ToHashSet();
            Stack.Keep(n => n.ApprovalId is null || waiting.Contains(n.ApprovalId));
        };
        _ = LoadAsync();
    }

    /// <summary>What is on screen.</summary>
    public NotificationStack Stack { get; }

    public NotificationSettings Settings => _planner.Settings;

    public async Task SaveAsync(NotificationSettings settings, CancellationToken ct)
    {
        _planner.Settings = settings;
        await _settings.SaveAsync(NotificationSettings.Section, settings, ct);
    }

    private async Task LoadAsync() =>
        _planner.Settings = await _settings.LoadAsync(NotificationSettings.Section, new NotificationSettings(), CancellationToken.None);
}
