using System.Collections.Immutable;
using XtremeAgentDeck.Core.Remote;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>
/// Everything a companion shows about the host working on its own: the trigger rules and whether they run.
/// Sent whole: it is small.
/// </summary>
public sealed record AutopilotState
{
    /// <summary>Whether triggers run, their rules, and what paused them.</summary>
    public TriggerSettings Triggers { get; init; } = new();

    /// <summary>The names of the host's feed sources, for a rule's source ("Jira", "GitHub").</summary>
    public ImmutableList<string> Sources { get; init; } = [];
}

/// <summary>
/// The host working on its own: trigger rules that decide what happens to new work. It lives on the host, next to
/// the agents; its settings are kept in the host's settings, and every companion edits them through commands.
/// </summary>
public sealed class Autopilot : IHostAutomation
{
    private readonly HostEngine _engine;
    private readonly ISettingsStore _settings;
    private readonly object _gate = new();
    private TriggerSettings _triggers = new();

    public Autopilot(HostEngine engine, ISettingsStore settings, TimeProvider? time = null)
    {
        _engine = engine;
        _settings = settings;
        Time = time ?? engine.Time;
        engine.Automation = this;
    }

    public TimeProvider Time { get; }

    /// <summary>True when a repository folder is there to start work in; the sample host's made-up folders always are.</summary>
    public Func<string, bool> RepositoryExists { get; init; } = Directory.Exists;

    /// <summary>The names of the host's feed sources, for the rules' source choices.</summary>
    public ImmutableList<string> SourceNames { get; init; } = [];

    /// <summary>The trigger settings now.</summary>
    public TriggerSettings Triggers
    {
        get
        {
            lock (_gate)
            {
                return _triggers;
            }
        }
    }

    /// <summary>Raised after anything a companion shows changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Reads the host's saved settings.</summary>
    public async ValueTask LoadAsync(CancellationToken ct)
    {
        var triggers = await _settings.LoadAsync(TriggerSettings.Section, new TriggerSettings(), ct);
        lock (_gate)
        {
            _triggers = triggers;
        }

        Announce();
    }

    /// <summary>Where things stand, for every companion.</summary>
    public AutopilotState State()
    {
        lock (_gate)
        {
            return new AutopilotState { Triggers = _triggers, Sources = SourceNames };
        }
    }

    public AutopilotUpdate Update() => new(State());

    /// <summary>Does what a companion asks of the autopilot.</summary>
    public async ValueTask<CommandResult> ExecuteAsync(DeviceRef device, AutomationCommand command, CancellationToken ct) => command switch
    {
        SaveTriggersCommand save => await SaveTriggersAsync(save.Triggers, ct),
        _ => CommandResult.Failed("The host doesn't know that command."),
    };

    private async ValueTask<CommandResult> SaveTriggersAsync(TriggerSettings wanted, CancellationToken ct)
    {
        if (wanted.Rules.FirstOrDefault(r => r.Action != NewWorkAction.WaitForYou && r.Enabled && !IsUsableRepository(r.Repository)) is { } bad)
        {
            return CommandResult.Failed($"The rule \u201C{bad.Summary}\u201D needs a repository folder on the host to start work in.");
        }

        TriggerSettings saved;
        lock (_gate)
        {
            var now = Time.GetUtcNow();
            saved = wanted with
            {
                // Turning triggers on starts a new "since": what is in the feed already isn't new work.
                OnSince = wanted.IsOn ? (_triggers.IsOn ? _triggers.OnSince ?? now : now) : null,
                // Pauses are the host's to keep; only resuming clears them.
                PausedBy = _triggers.PausedBy,
                PausedAt = _triggers.PausedAt,
            };
            _triggers = saved;
        }

        await _settings.SaveAsync(TriggerSettings.Section, saved, ct);
        Announce();
        return CommandResult.Ok(saved.StateText);
    }

    /// <summary>A rule that starts work needs a folder: one given, or blank for the scope's own repository.</summary>
    private bool IsUsableRepository(string repository) =>
        repository.Trim().Length == 0 || RepositoryExists(repository.Trim());

    /// <summary>Tells every companion where things stand.</summary>
    private void Announce()
    {
        _engine.Broadcast(Update());
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
