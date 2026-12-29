namespace XtremeAgentDeck.Services;

/// <summary>
/// The "Restart to update" button, on the board and in Settings: it restarts at once, unless agents are at work on
/// their own, whose steps only this app stops. Then the first click says so and the second one restarts.
/// </summary>
public sealed class UpdateRestart(AppUpdater updater, HostRuntime runtime)
{
    private string? _warned;

    /// <summary>A click on the button. Returns what to say when the app stays open.</summary>
    public async Task<string> ClickAsync()
    {
        // With the Hub running beside this app, the agents' steps are the Hub's to stop, and it stays open.
        var warning = runtime.Engine is { } engine ? AppUpdater.RestartWarning(engine.Cards) : null;
        if (warning is not null && warning != _warned)
        {
            _warned = warning;
            return warning;
        }

        _warned = null;
        try
        {
            await updater.RestartAsync();
            return "The samples stay open: there is nothing to put in place."; // An installed copy has ended by now.
        }
        catch (Exception e)
        {
            return $"The update couldn't start: {e.Message}";
        }
    }
}
