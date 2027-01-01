using System.Runtime.InteropServices;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Remote;
using XtremeAgentDeck.Core.Sessions;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;
using XtremeAgentDeck.Core.Settings;

// The Hub for XtremeAgentDeck. It runs on the machine the agents run on and keeps their sessions reachable for your
// devices, whether or not a Deck is open. It has no window: hub.log in the data folder says what it does.
//
//   XtremeAgentDeck.Hub [--data-dir <folder>] [--claude-home <folder>] [--sample-sessions]
//   XtremeAgentDeck.Hub --stop [--data-dir <folder>] [--sample-sessions]
//   XtremeAgentDeck.Hub --desktop-helper wait|done|failed … [--data-dir <folder>]   (for the helper in Claude Desktop)
//
// One Hub runs per user and data folder. It uses the app's own data folder, so settings, paired devices, keys and
// history are the ones you have. Claude Code runs this program too, as its hook.
string? After(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;

if (After("--data-dir") is { } folder)
{
    AppData.UseFolder(folder);
}

if (args.Contains(HookInstaller.Marker))
{
    return await HookClient.RunAsync(Console.In, Console.Out, HookEndpointInfo.DefaultPath);
}

// The helper session in Claude Desktop runs this program to wait for the board's requests and to say how each went.
if (args.Contains(DesktopHelperClient.Marker))
{
    return await DesktopHelperClient.RunAsync(args, DesktopHelperClient.StandardOutput(), DesktopHelperFiles.ForCurrentUser(TimeProvider.System), TimeProvider.System, CancellationToken.None);
}

var isSample = args.Contains("--sample-sessions");
var door = LocalHubInfo.PathFor(isSample);
if (args.Contains("--stop"))
{
    var stopped = await LocalHubLink.QuitHubAsync(door, TimeSpan.FromSeconds(15), CancellationToken.None);
    for (var tries = 0; stopped && tries < 100; tries++)
    {
        // Its doors are closed; wait for the program to end too, so another can start right after this.
        using var free = HubLock.TryTake(HubLock.PathFor(isSample));
        if (free is not null)
        {
            break;
        }

        await Task.Delay(50);
    }

    Console.WriteLine(stopped ? "The Hub has stopped." : "No Hub to stop here. If the app is the host, close its window.");
    return stopped ? 0 : 1;
}

var time = TimeProvider.System;
var file = new LogFile(AppData.PathOf(isSample ? "sample-hub.log" : "hub.log"), time);
void Log(string line)
{
    file.Add(line);
    Console.WriteLine(line);
}

AppDomain.CurrentDomain.UnhandledException += (_, e) => Log($"The Hub crashed: {e.ExceptionObject}");
TaskScheduler.UnobservedTaskException += (_, e) => Log($"Error in the background: {e.Exception.InnerException?.GetType().Name}: {e.Exception.InnerException?.Message}");

using var one = HubLock.TryTake(HubLock.PathFor(isSample));
if (one is null)
{
    Log("Sessions on this computer already have a host: the Hub, or the app with its window open. This one closes.");
    return 0;
}

ISettingsStore settings = isSample ? new InMemorySettingsStore() : new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath);
ISecretStore secrets = isSample ? new InMemorySecretStore() : SecretStores.ForThisMachine();
ISessionSource sessions = isSample ? new SampleSessionSource(time) : HubHost.ClaudeSessions(settings, After("--claude-home"), time);
var sources = isSample ? HostSources.ForSamples(time) : HostSources.ForThisMachine(settings, secrets, time);

var stop = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
void OnSignal(PosixSignalContext signal)
{
    signal.Cancel = true;
    stop.TrySetResult(signal.Signal.ToString());
}

using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal);

await using (var hub = new HubHost(sessions, sources, settings, secrets, time, Log))
{
    hub.Start(door, () => stop.TrySetResult("asked to"));
    Log($"The Hub started (process {Environment.ProcessId}).");
    if (!isSample)
    {
        TakeOverHooks();
    }

    try
    {
        await hub.Remote.InitializeAsync(CancellationToken.None);
        Log($"Devices: {hub.Remote.View().StatusText}");
    }
    catch (Exception e)
    {
        // The Deck on this machine still works, so carry on; the log says why devices don't.
        Log($"Paired devices can't connect: {e.GetType().Name}: {e.Message}");
    }

    Log($"The Hub is stopping: {await stop.Task}.");
}

Log("The Hub stopped.");
return 0;

// Hooks put in by the app keep working through the Hub, even when the app is moved or updated.
void TakeOverHooks()
{
    var me = Environment.ProcessPath;
    if (me is null || Path.GetFileNameWithoutExtension(me).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
    {
        return;
    }

    try
    {
        if (HookInstaller.UpdateProgram(HookInstaller.UserSettingsPath(After("--claude-home")), me))
        {
            Log("Claude Code's hooks now call the Hub.");
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
    {
        Log($"Couldn't point Claude Code's hooks at the Hub: {e.Message}");
    }
}
