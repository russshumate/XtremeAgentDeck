using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>
/// One thing the board wants Claude Desktop to do about a session, which only Claude's own actions can do: archive it,
/// put it back, or rename it. The board never edits Claude Desktop's files; a helper session that has Claude Desktop's
/// session tools works through the list (see <see cref="DesktopRequests"/>).
/// </summary>
/// <param name="Action">"archive", "unarchive" or "rename".</param>
/// <param name="Session">Claude Desktop's id for the session ("local_…").</param>
/// <param name="CliSession">Claude Code's id for the session, as the board's card carries it.</param>
/// <param name="Title">For a rename: the new name.</param>
/// <param name="ScheduledTask">For a rename of a scheduled task's run: the task, which takes the same name; blank otherwise.</param>
/// <param name="Why">Why, in words, for the helper's report.</param>
public sealed record DesktopRequest(
    string Action,
    string Session,
    string CliSession,
    string Why,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScheduledTask = null)
{
    public const string Archive = "archive";
    public const string Unarchive = "unarchive";
    public const string Rename = "rename";
}

/// <summary>The list as it is written for a helper session to act on.</summary>
public sealed record DesktopRequestList(string About, DateTimeOffset Updated, ImmutableList<DesktopRequest> Requests);

/// <summary>
/// What the board and Claude Desktop disagree on, as requests for Claude's own actions:
/// <list type="bullet">
/// <item>archived on the board but not in Claude Desktop → archive it there;</item>
/// <item>put back on the board but still archived in Claude Desktop → put it back there;</item>
/// <item>working in a numbered slot under another name → its slot-first name (<see cref="SlotNames.Wanted"/>), and back
/// to the plain slot name once the slot is free. A name the person typed themselves is left alone.</item>
/// </list>
/// Once Claude Desktop's own records show a request done, it drops off the list by itself.
/// </summary>
public static class DesktopRequests
{
    /// <summary>The file's name in the app's data folder.</summary>
    public const string FileName = "desktop-requests.json";

    /// <summary>What the file says about itself, for whoever opens it.</summary>
    public const string About =
        "What the board asks Claude Desktop to do. The board only reads Claude Desktop's files; a Claude session with " +
        "Claude Desktop's session tools archives, puts back or renames each session listed here, by its 'session' id. " +
        "A request drops off this list once Claude Desktop shows it done.";

    /// <summary>The requests for the cards as they are now.</summary>
    /// <param name="cards">The host's cards, with what Claude Desktop says about each (<see cref="SessionCard.Desktop"/>).</param>
    /// <param name="archive">The board's archive.</param>
    /// <param name="ticketTitle">A ticket's summary by its key, when the feed knows it.</param>
    /// <param name="archiveInDesktop">
    /// True when archiving on the board archives in Claude Desktop too (a setting, off by default). Off, only renames are asked.
    /// </param>
    public static ImmutableList<DesktopRequest> Plan(
        IEnumerable<SessionCard> cards, IImmutableDictionary<string, DateTimeOffset> archive, Func<string, string?>? ticketTitle = null,
        bool archiveInDesktop = true)
    {
        var requests = ImmutableList.CreateBuilder<DesktopRequest>();
        var marked = FolderPools.Mark(SessionArchive.Mark(cards, archive), null);
        foreach (var card in marked.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (card.Desktop is not { } desktop)
            {
                continue;
            }

            var here = SessionArchive.IsArchivedHere(card, archive);
            if (!archiveInDesktop)
            {
                // Archiving stays the board's own.
            }
            else if (here && !desktop.IsArchived)
            {
                requests.Add(new DesktopRequest(DesktopRequest.Archive, desktop.Id, card.Id, $"Archived on the board: \u201C{card.Title}\u201D."));
            }
            else if (desktop.IsArchived && !card.IsArchived)
            {
                requests.Add(new DesktopRequest(DesktopRequest.Unarchive, desktop.Id, card.Id, $"Put back on the board: \u201C{card.Title}\u201D."));
            }

        }

        // One name per slot: the session holding it gets its working name; once it is free, the session that held it
        // last goes back to the plain name, if the board had named it for the slot. Older sessions there are left alone,
        // so several runs of one scheduled task never pull its name back and forth.
        foreach (var slot in marked.Where(c => c.Desktop is not null && c.HasFolderSlot).GroupBy(c => c.FolderSlotName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var holder = slot.Where(c => !c.IsArchived).OrderByDescending(c => c.LastActivity).FirstOrDefault();
            var card = holder ?? slot.OrderByDescending(c => c.LastActivity).First();
            var desktop = card.Desktop!;
            if (desktop.NamedByPerson || SlotNames.Wanted(card, ticketTitle) is not { } name || name == desktop.Title)
            {
                continue;
            }

            if (holder is null && !SlotNames.IsSlotName(desktop.Title, card.FolderSlotName))
            {
                continue; // Free, and not named for the slot by the board: nothing to put back.
            }

            requests.Add(new DesktopRequest(DesktopRequest.Rename, desktop.Id, card.Id,
                holder is null ? $"Slot {card.FolderSlotName} is free again." : $"Works in slot {card.FolderSlotName}.",
                name, desktop.ScheduledTask.Length > 0 ? desktop.ScheduledTask : null));
        }

        return requests.ToImmutable();
    }

    /// <summary>
    /// The list as written for the helper: requests it reported done lately are left off while Claude Desktop's records
    /// catch up, so a request is done once; one still not shown done after <see cref="DesktopHelperFiles.DoneFor"/> comes back.
    /// </summary>
    public static ImmutableList<DesktopRequest> WithoutDone(ImmutableList<DesktopRequest> requests, IEnumerable<DesktopHelperResult> results, DateTimeOffset now)
    {
        var done = results.Where(r => r.Done && now - r.At < DesktopHelperFiles.DoneFor).ToList();
        return [.. requests.Where(q => !done.Any(r => r.Answers(q)))];
    }

    /// <summary>
    /// What each card waiting on Claude Desktop should say, by Claude Code's session id: that the helper works on it,
    /// that no helper is running, or why Claude Desktop refused. Only archive and put back show on a card.
    /// </summary>
    public static ImmutableDictionary<string, string> Asks(
        IEnumerable<DesktopRequest> requests, IEnumerable<DesktopHelperResult> results, bool listening)
    {
        var said = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        var latest = results.ToList();
        foreach (var request in requests.Where(r => r.Action is DesktopRequest.Archive or DesktopRequest.Unarchive))
        {
            var archive = request.Action == DesktopRequest.Archive;
            var refused = latest.LastOrDefault(r => !r.Done && r.Answers(request));
            said[request.CliSession] = refused is not null
                ? $"Claude Desktop didn't {(archive ? "archive" : "put back")} it: {refused.Reason}"
                : listening
                    ? (archive ? ArchivingNote : PuttingBackNote)
                    : archive ? "Not archived in Claude Desktop: no helper is running." : "Still archived in Claude Desktop: no helper is running.";
        }

        return said.ToImmutable();
    }

    /// <summary>What a card says while the helper archives its session.</summary>
    public const string ArchivingNote = "Archiving in Claude Desktop\u2026";

    /// <summary>What a card says while the helper puts its session back.</summary>
    public const string PuttingBackNote = "Putting back in Claude Desktop\u2026";
}

/// <summary>How a request is written on one line for the helper.</summary>
public static class DesktopRequestJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>Writes the requests where a helper session finds them; rewritten only when they change.</summary>
public sealed class DesktopRequestFile(string path, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private ImmutableList<DesktopRequest>? _written;

    /// <summary>The file in the app's data folder for this user.</summary>
    public static DesktopRequestFile ForCurrentUser(TimeProvider time) => new(Settings.AppData.PathOf(DesktopRequests.FileName), time);

    public string Path { get; } = path;

    /// <summary>Writes the list when it differs from what was written last; true when it wrote.</summary>
    public bool Write(ImmutableList<DesktopRequest> requests)
    {
        if (_written is { } last && last.SequenceEqual(requests))
        {
            return false;
        }

        if (_written is null && requests.IsEmpty && !File.Exists(Path))
        {
            _written = requests;
            return false; // Nothing to ask, and never asked: no file at all.
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new DesktopRequestList(DesktopRequests.About, time.GetUtcNow(), requests), Json));
        File.Move(temp, Path, overwrite: true);
        _written = requests;
        return true;
    }

    /// <summary>Reads the list back; empty when there is none.</summary>
    public ImmutableList<DesktopRequest> Read()
    {
        try
        {
            return File.Exists(Path) ? JsonSerializer.Deserialize<DesktopRequestList>(File.ReadAllText(Path), Json)?.Requests ?? [] : [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
