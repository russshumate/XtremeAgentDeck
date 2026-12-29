using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>What Claude Code tells a hook: which event, in which session, and for a tool, which tool and what it asked.</summary>
public sealed record HookCall(string Event, string SessionId, string Cwd, string? ToolName = null, string ToolInput = "", string Message = "", bool StopHookActive = false)
{
    /// <summary>Reads the JSON Claude Code writes to a hook's standard input.</summary>
    public static HookCall? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o)
            {
                return null;
            }

            return new HookCall(
                o["hook_event_name"]?.GetValue<string>() ?? "",
                o["session_id"]?.GetValue<string>() ?? "",
                o["cwd"]?.GetValue<string>() ?? "",
                o["tool_name"]?.GetValue<string>(),
                o["tool_input"]?.ToJsonString() ?? "",
                o["message"]?.GetValue<string>() ?? "",
                o["stop_hook_active"]?.GetValue<bool>() ?? false);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The whole command a shell tool call runs; blank for any other tool.</summary>
    public string Command
    {
        get
        {
            try
            {
                return ToolInput.Length > 0 && JsonNode.Parse(ToolInput) is JsonObject input && input["command"]?.GetValue<string>() is { } command ? command : "";
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                return "";
            }
        }
    }

    /// <summary>One line on what a tool call wants to do: the command, the file, the address.</summary>
    public string Request
    {
        get
        {
            if (ToolInput.Length == 0)
            {
                return "";
            }

            try
            {
                if (JsonNode.Parse(ToolInput) is JsonObject input)
                {
                    foreach (var key in new[] { "command", "file_path", "url", "pattern", "path", "prompt", "description" })
                    {
                        if (input[key]?.GetValue<string>() is { Length: > 0 } value)
                        {
                            var line = value.ReplaceLineEndings(" ").Trim();
                            return line.Length > 200 ? line[..197] + "…" : line;
                        }
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
            }

            return ToolInput.Length > 200 ? ToolInput[..197] + "…" : ToolInput;
        }
    }
}

/// <summary>
/// The host's side of Claude Code's hooks: where replies, steering and approvals from companions wait for the agent.
/// Claude Code runs the deck's hook command at each stop, before each tool and at each permission prompt; the command
/// asks this broker what to answer.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A reply is delivered when the session stops: the hook tells Claude Code to carry on with it. In Away mode, a
/// session that stops waits (up to <see cref="MaxWait"/>) for a reply from a companion.</item>
/// <item>Steering is delivered at the agent's next tool call (the call is turned down, with the new instruction as
/// the reason) or when it stops, whichever comes first.</item>
/// <item>A permission prompt becomes an approval in the inbox; the hook waits for the decision, and when none comes in
/// time the agent's own prompt on the desktop takes over.</item>
/// </list>
/// </remarks>
public sealed class HookBroker(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, string> _replies = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _steers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _waitingStops = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PendingApproval> _approvals = new(StringComparer.Ordinal);
    private bool _away;

    /// <summary>How long a stopped session waits for a reply in Away mode.</summary>
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromMinutes(50);

    /// <summary>How long a permission prompt waits for a decision before the desktop's own prompt takes over.</summary>
    public TimeSpan ApprovalWait { get; init; } = TimeSpan.FromMinutes(50);

    /// <summary>
    /// The slots for heavy builds and test runs, shared by every agent: a heavy command waits here for its turn. None
    /// lets every command run at once.
    /// </summary>
    public Automation.HeavyJobGate? HeavyJobs { get; init; }

    /// <summary>
    /// Says whether a tool call is an action the agent never takes without you, and which ("Push"); null when it isn't.
    /// Such a call always stops for a decision from you, whatever the agent's own permissions say.
    /// </summary>
    public Func<HookCall, string?>? Guard { get; set; }

    /// <summary>True once any hook has called in: the hooks are in place.</summary>
    public bool HasHeardFromHooks { get; private set; }

    /// <summary>True while a session that stops waits for an answer from a companion.</summary>
    public bool Away
    {
        get => _away;
        set
        {
            if (_away == value)
            {
                return;
            }

            _away = value;
            if (!value)
            {
                // Sessions waiting for a remote answer stop waiting: the desktop is back.
                foreach (var id in _waitingStops.Keys)
                {
                    if (_waitingStops.TryRemove(id, out var waiting))
                    {
                        waiting.TrySetResult("");
                    }
                }
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The decisions waiting, oldest first.</summary>
    public IReadOnlyList<PendingApproval> Approvals => [.. _approvals.Values.OrderBy(a => a.AskedAt)];

    /// <summary>Raised when Away mode, a waiting session or the approvals change.</summary>
    public event EventHandler? Changed;

    /// <summary>True while the session is stopped and waiting for a reply from a companion.</summary>
    public bool IsWaiting(string sessionId) => _waitingStops.ContainsKey(sessionId);

    /// <summary>Gives a reply to a session that is waiting for one. False when it isn't waiting: the reply is not kept.</summary>
    public bool TryReplyNow(string sessionId, string text)
    {
        if (_waitingStops.TryRemove(sessionId, out var waiting) && waiting.TrySetResult(text))
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        return false;
    }

    /// <summary>Gives a session a reply. Returns true when it was waiting and has it now; false when it gets it at its next stop.</summary>
    public bool Reply(string sessionId, string text)
    {
        if (TryReplyNow(sessionId, text))
        {
            return true;
        }

        _replies[sessionId] = _replies.TryGetValue(sessionId, out var earlier) ? $"{earlier}\n\n{text}" : text;
        return false;
    }

    /// <summary>Redirects a session: delivered at its next tool call or stop.</summary>
    public bool Steer(string sessionId, string text)
    {
        if (TryReplyNow(sessionId, text))
        {
            return true;
        }

        _steers[sessionId] = text;
        return false;
    }

    /// <summary>Decides a waiting approval. Returns false when it isn't waiting any more.</summary>
    public bool Decide(string approvalId, bool allow, string? message)
    {
        if (!_approvals.TryRemove(approvalId, out var pending))
        {
            return false;
        }

        pending.Decision.TrySetResult((allow, message));
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Answers one hook call: the JSON for Claude Code, or "" to let it go on as it would have.</summary>
    public async Task<string> HandleAsync(HookCall call, CancellationToken ct)
    {
        HasHeardFromHooks = true;
        return call.Event switch
        {
            "Stop" => await OnStopAsync(call, ct),
            "PreToolUse" => await OnPreToolUseAsync(call, ct),
            "PostToolUse" => OnPostToolUse(call),
            "PermissionRequest" => await OnPermissionAsync(call, ct),
            _ => "",
        };
    }

    private async Task<string> OnStopAsync(HookCall call, CancellationToken ct)
    {
        HeavyJobs?.Leave(call.SessionId);
        var text = Take(_steers, call.SessionId) ?? Take(_replies, call.SessionId);
        if (text is null && Away)
        {
            var waiting = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waitingStops[call.SessionId] = waiting;
            Changed?.Invoke(this, EventArgs.Empty);
            try
            {
                text = await waiting.Task.WaitAsync(MaxWait, time, ct);
            }
            catch (TimeoutException)
            {
                text = null;
            }
            finally
            {
                if (_waitingStops.TryGetValue(call.SessionId, out var current) && current == waiting)
                {
                    _waitingStops.TryRemove(call.SessionId, out _);
                }

                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        return string.IsNullOrEmpty(text)
            ? ""
            : new JsonObject { ["decision"] = "block", ["reason"] = $"The user answered from another device: {text}" }.ToJsonString();
    }

    private async Task<string> OnPreToolUseAsync(HookCall call, CancellationToken ct)
    {
        if (Take(_steers, call.SessionId) is not { } steer)
        {
            if (Guard?.Invoke(call) is { } guarded)
            {
                return await OnGuardedAsync(call, guarded, ct);
            }

            // A heavy build or test run waits for a free slot, so they never all run at once.
            if (HeavyJobs is { } gate && call.ToolName == "Bash" && Automation.HeavyJobs.IsHeavy(call.Request))
            {
                Changed?.Invoke(this, EventArgs.Empty);
                await gate.EnterAsync(call.SessionId, call.Request, MaxWait, ct);
            }

            return "";
        }

        return new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = "PreToolUse",
                ["permissionDecision"] = "deny",
                ["permissionDecisionReason"] = $"The user redirected you from another device. Don't run this; do this instead: {steer}",
            },
        }.ToJsonString();
    }

    /// <summary>
    /// An action the agent never takes without you: it waits in the approvals inbox for your decision. Approved, it runs
    /// (your yes stands for the agent's own prompt too); denied, or with no answer in time, it doesn't.
    /// </summary>
    private async Task<string> OnGuardedAsync(HookCall call, string guarded, CancellationToken ct)
    {
        var pending = new PendingApproval(Guid.NewGuid().ToString("N")[..12], call, time.GetUtcNow()) { Guard = guarded };
        _approvals[pending.Id] = pending;
        Changed?.Invoke(this, EventArgs.Empty);
        (bool Allow, string? Message) decision;
        try
        {
            decision = await pending.Decision.Task.WaitAsync(ApprovalWait, time, ct);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            if (_approvals.TryRemove(pending.Id, out _))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }

            decision = (false, $"No one approved this ({guarded.ToLowerInvariant()}) in time, so it was not run. Leave it for the user and carry on with the rest.");
        }

        return new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = "PreToolUse",
                ["permissionDecision"] = decision.Allow ? "allow" : "deny",
                ["permissionDecisionReason"] = decision.Allow
                    ? $"The user approved this {guarded.ToLowerInvariant()}."
                    : string.IsNullOrWhiteSpace(decision.Message) ? $"The user said no to this {guarded.ToLowerInvariant()}. Don't try it another way." : decision.Message,
            },
        }.ToJsonString();
    }

    /// <summary>A tool call ended: a heavy job gives its slot back.</summary>
    private string OnPostToolUse(HookCall call)
    {
        if (HeavyJobs is { } gate && call.ToolName == "Bash")
        {
            gate.Leave(call.SessionId);
        }

        return "";
    }

    private async Task<string> OnPermissionAsync(HookCall call, CancellationToken ct)
    {
        var pending = new PendingApproval(Guid.NewGuid().ToString("N")[..12], call, time.GetUtcNow());
        _approvals[pending.Id] = pending;
        Changed?.Invoke(this, EventArgs.Empty);
        (bool Allow, string? Message) decision;
        try
        {
            decision = await pending.Decision.Task.WaitAsync(ApprovalWait, time, ct);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            if (_approvals.TryRemove(pending.Id, out _))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }

            return ""; // No answer from a companion: the desktop's own prompt takes over.
        }

        var answer = new JsonObject { ["behavior"] = decision.Allow ? "allow" : "deny" };
        if (!decision.Allow)
        {
            answer["message"] = string.IsNullOrWhiteSpace(decision.Message) ? "The user denied this from another device." : decision.Message;
        }

        return new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PermissionRequest", ["decision"] = answer },
        }.ToJsonString();
    }

    private static string? Take(ConcurrentDictionary<string, string> queue, string sessionId) =>
        queue.TryRemove(sessionId, out var text) ? text : null;
}

/// <summary>A permission prompt waiting for a decision from a companion.</summary>
public sealed record PendingApproval(string Id, HookCall Call, DateTimeOffset AskedAt)
{
    /// <summary>The action it is, when it is one an agent never takes without you ("Push"); blank for a plain prompt.</summary>
    public string Guard { get; init; } = "";

    internal TaskCompletionSource<(bool Allow, string? Message)> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// Where the hook command finds the host: a loopback port and a secret, in a small file in the app's data folder that
/// only this user can read. The secret changes each time the host starts.
/// </summary>
public sealed record HookEndpointInfo(int Port, string Token)
{
    public static string DefaultPath => Settings.AppData.PathOf("hooks.json");

    public static HookEndpointInfo? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<HookEndpointInfo>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>The host's door for the hook command: loopback only, and only with the current secret.</summary>
public sealed class HookEndpoint(HookBroker broker) : IAsyncDisposable
{
    private readonly WebSocketListener _listener = new(ListenScope.ThisComputer, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    private string? _infoPath;

    public int Port => _listener.Port;

    /// <summary>Starts listening and writes where to find it.</summary>
    public void Start(string infoPath)
    {
        _listener.Start();
        _infoPath = infoPath;
        Settings.PrivateFile.Write(infoPath, JsonSerializer.Serialize(new HookEndpointInfo(Port, _token), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        _ = _listener.RunAsync(async (socket, path, _, ct) =>
        {
            if (path != $"/hook/{_token}")
            {
                return;
            }

            var frames = new WebSocketFrameChannel(socket);
            if (await frames.ReceiveAsync(ct) is { } request && HookCall.Parse(Encoding.UTF8.GetString(request)) is { } call)
            {
                var answer = await broker.HandleAsync(call, ct);
                await frames.SendAsync(Encoding.UTF8.GetBytes(answer), ct);
            }
        }, _stop.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _listener.DisposeAsync();
        if (_infoPath is not null && HookEndpointInfo.Read(_infoPath)?.Token == _token)
        {
            File.Delete(_infoPath);
        }
    }
}

/// <summary>
/// The hook command Claude Code runs: it passes the call to the host and prints the host's answer. When the host isn't
/// running it prints nothing, and Claude Code goes on as it would without the deck.
/// </summary>
public static class HookClient
{
    public static async Task<int> RunAsync(TextReader input, TextWriter output, string infoPath, TimeSpan? timeout = null)
    {
        var json = await input.ReadToEndAsync();
        if (HookEndpointInfo.Read(infoPath) is not { } info || HookCall.Parse(json) is null)
        {
            return 0;
        }

        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromHours(1));
        try
        {
            await using var frames = await WebSocketFrameChannel.ConnectAsync(new Uri($"ws://127.0.0.1:{info.Port}/hook/{info.Token}"), cts.Token);
            await frames.SendAsync(Encoding.UTF8.GetBytes(json), cts.Token);
            if (await frames.ReceiveAsync(cts.Token) is { Length: > 0 } answer)
            {
                await output.WriteAsync(Encoding.UTF8.GetString(answer));
            }
        }
        catch (Exception e) when (e is IOException or System.Net.WebSockets.WebSocketException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            // The host is gone: no answer, so Claude Code carries on by itself.
        }

        return 0;
    }
}

/// <summary>
/// Puts the deck's hook command into a Claude Code settings file (and takes it out again), next to any hooks already
/// there. A copy of the file is kept the first time.
/// </summary>
public static class HookInstaller
{
    public const string Marker = "--agent-deck-hook";

    private static readonly string[] Events = ["Stop", "PreToolUse", "PostToolUse", "PermissionRequest"];

    /// <summary>The user's Claude Code settings file.</summary>
    public static string UserSettingsPath(string? claudeHome = null) => Path.Combine(claudeHome ?? ClaudeCodeOptions.DefaultHome(), "settings.json");

    /// <summary>The command for a program path: the program, quoted, and the marker.</summary>
    public static string CommandFor(string program) =>
        $"\"{program}\" {Marker}" + (Settings.AppData.IsCustom ? $" --data-dir \"{Settings.AppData.Folder}\"" : "");

    /// <summary>True when the file has the deck's hooks for every event.</summary>
    public static bool IsInstalled(string settingsPath)
    {
        var root = Load(settingsPath);
        return Events.All(e => (root["hooks"]?[e] as JsonArray)?.Any(IsOurs) == true);
    }

    /// <summary>Adds the deck's hooks, replacing any earlier ones of the deck's.</summary>
    public static void Install(string settingsPath, string command)
    {
        var root = Load(settingsPath);
        if (File.Exists(settingsPath) && !File.Exists(settingsPath + ".before-agent-deck"))
        {
            File.Copy(settingsPath, settingsPath + ".before-agent-deck");
        }

        var hooks = root["hooks"] as JsonObject ?? [];
        root["hooks"] = hooks;
        foreach (var name in Events)
        {
            var list = hooks[name] as JsonArray ?? [];
            hooks[name] = list;
            foreach (var ours in list.Where(IsOurs).ToList())
            {
                list.Remove(ours);
            }

            var entry = new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = command,
                    // Long enough for a remote answer; a stop or prompt with no answer gives up sooner on its own.
                    ["timeout"] = 3600,
                }),
            };
            if (name != "Stop")
            {
                entry["matcher"] = "*";
            }

            list.Add(entry);
        }

        Save(settingsPath, root);
    }

    /// <summary>
    /// Points hooks that are already installed at another program, such as the Hub instead of the app. Leaves the file
    /// alone when there are none, or they belong to a copy with another data folder. True when something changed.
    /// </summary>
    public static bool UpdateProgram(string settingsPath, string program)
    {
        if (!File.Exists(settingsPath))
        {
            return false;
        }

        var root = Load(settingsPath);
        var command = CommandFor(program);
        var changed = false;
        foreach (var name in Events)
        {
            foreach (var entry in (root["hooks"]?[name] as JsonArray)?.Where(IsOurs).ToList() ?? [])
            {
                foreach (var hook in (JsonArray)entry!["hooks"]!)
                {
                    if (hook?["command"]?.GetValue<string>() is { } old && old != command && AfterMarker(old) == AfterMarker(command))
                    {
                        hook["command"] = command;
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            Save(settingsPath, root);
        }

        return changed;

        static string? AfterMarker(string text) => text.IndexOf(Marker, StringComparison.Ordinal) is >= 0 and var at ? text[(at + Marker.Length)..].Trim() : null;
    }

    /// <summary>
    /// Takes the deck's hooks out when they run this program, for its uninstall; hooks of another copy stay.
    /// True when something changed.
    /// </summary>
    public static bool UninstallProgram(string settingsPath, string program)
    {
        if (program.Length == 0 || !File.Exists(settingsPath))
        {
            return false;
        }

        var root = Load(settingsPath);
        var runsThis = Events.Any(name => (root["hooks"]?[name] as JsonArray)?.Where(IsOurs).Any(entry =>
            ((JsonArray)entry!["hooks"]!).Any(h => h?["command"]?.GetValue<string>()?.StartsWith($"\"{program}\" {Marker}", StringComparison.OrdinalIgnoreCase) == true)) == true);
        if (runsThis)
        {
            Uninstall(settingsPath);
        }

        return runsThis;
    }

    /// <summary>Takes the deck's hooks out, leaving everything else as it was.</summary>
    public static void Uninstall(string settingsPath)
    {
        if (!File.Exists(settingsPath))
        {
            return;
        }

        var root = Load(settingsPath);
        if (root["hooks"] is not JsonObject hooks)
        {
            return;
        }

        foreach (var name in Events)
        {
            if (hooks[name] is JsonArray list)
            {
                foreach (var ours in list.Where(IsOurs).ToList())
                {
                    list.Remove(ours);
                }

                if (list.Count == 0)
                {
                    hooks.Remove(name);
                }
            }
        }

        if (hooks.Count == 0)
        {
            root.Remove("hooks");
        }

        Save(settingsPath, root);
    }

    private static bool IsOurs(JsonNode? entry) =>
        (entry?["hooks"] as JsonArray)?.Any(h => h?["command"]?.GetValue<string>()?.Contains(Marker, StringComparison.Ordinal) == true) == true;

    private static JsonObject Load(string path)
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is JsonObject o ? o : [];
        }
        catch (JsonException)
        {
            throw new InvalidOperationException($"{path} isn't valid JSON; it was left as it is.");
        }
    }

    private static void Save(string path, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }
}
