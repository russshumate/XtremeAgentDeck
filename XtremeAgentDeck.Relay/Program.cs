using XtremeAgentDeck.Core.Remote;

// The relay for XtremeAgentDeck. Hosts and companions both connect out to it; it joins them and passes frames that
// are sealed end to end, so it can read nothing and stores nothing.
//
//   XtremeAgentDeck.Relay [--port 8080] [--local]
//
// The port comes from --port, else the PORT environment variable (what most hosting services set), else 8080.
// --local listens on this computer only, for trying it out. Put it behind a TLS-terminating proxy for wss://.
var at = Array.IndexOf(args, "--port");
var port = at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out var p) ? p
    : int.TryParse(Environment.GetEnvironmentVariable("PORT"), out var e) ? e
    : 8080;
var scope = args.Contains("--local") ? ListenScope.ThisComputer : ListenScope.Anywhere;

await using var relay = new RelayServer(scope, port);
relay.Start();
Console.WriteLine($"Relay listening on port {relay.Port} ({(scope == ListenScope.ThisComputer ? "this computer only" : "any address")}).");

var stop = new TaskCompletionSource();
Console.CancelKeyPress += (_, a) =>
{
    a.Cancel = true;
    stop.TrySetResult();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult();
await stop.Task;
