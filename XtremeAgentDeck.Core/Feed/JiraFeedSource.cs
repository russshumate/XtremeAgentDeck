using System.Collections.Immutable;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>
/// Jira Cloud as a feed. In a scope with ticket keys (or a connection that names its projects) it reads every
/// open ticket in those projects, whoever has it, and the tickets you watch that changed lately; with no
/// project to go by, only the open tickets assigned to you and the watched ones that changed. Its one write:
/// when you start work on a ticket, it moves the ticket to In Progress.
/// </summary>
public sealed partial class JiraFeedSource(ConnectionService connections, JiraClient client) : IFeedSource, IWorkTracker, ITicketDirectory, IIssueFiler, IFeedActions, ITicketHistory
{
    /// <summary>A ticket can take a comment, be assigned to you, move along its workflow, or be closed.</summary>
    public async ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct)
    {
        if (await connections.GetJiraSignInAsync(ct) is not { } signIn || !TicketKey().IsMatch(item.Key))
        {
            return FeedItemActions.None;
        }

        try
        {
            var moves = await client.TransitionsAsync(signIn.Connection, signIn.Token, item.Key, ct);
            return new FeedItemActions("Comment", CanAssign: !item.IsMine, CanClose: moves.Any(m => m.IsDone), CanLabel: false,
                [.. moves.Select(m => m.Status).Where(s => !s.Equals(item.Status, StringComparison.OrdinalIgnoreCase)).Distinct()]);
        }
        catch (JiraException)
        {
            return new FeedItemActions("Comment", !item.IsMine, false, false, []);
        }
    }

    public async ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct)
    {
        if (await connections.GetJiraSignInAsync(ct) is not { } signIn)
        {
            return new FeedActionResult(false, "Jira isn't connected.");
        }

        if (!TicketKey().IsMatch(item.Key))
        {
            return new FeedActionResult(false, $"\u201C{item.Key}\u201D isn't a Jira ticket key.");
        }

        var (connection, token) = signIn;
        try
        {
            switch (request.Kind)
            {
                case FeedActionKind.Comment when !string.IsNullOrWhiteSpace(request.Text):
                    await client.CommentAsync(connection, token, item.Key, request.Text.Trim(), ct);
                    return new FeedActionResult(true, $"Commented on {item.Key}.");
                case FeedActionKind.AssignToMe:
                    await client.AssignAsync(connection, token, item.Key, connection.AccountId, ct);
                    return new FeedActionResult(true, $"{item.Key} is assigned to you.");
                case FeedActionKind.SetStatus or FeedActionKind.Close:
                    var moves = await client.TransitionsAsync(connection, token, item.Key, ct);
                    var move = request.Kind == FeedActionKind.Close
                        ? moves.FirstOrDefault(m => m.IsDone)
                        : moves.FirstOrDefault(m => m.Status.Equals(request.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (move is null)
                    {
                        return new FeedActionResult(false, $"{item.Key} can't move to {(request.Kind == FeedActionKind.Close ? "a finished status" : request.Text)} from where it is.");
                    }

                    await client.TransitionAsync(connection, token, item.Key, move.Id, ct);
                    return new FeedActionResult(true, $"Moved {item.Key} to {move.Status}.");
                default:
                    return new FeedActionResult(false, request.Kind == FeedActionKind.Comment ? "Write the comment first." : "Jira tickets can't do that from here.");
            }
        }
        catch (JiraException e)
        {
            return new FeedActionResult(false, $"Couldn't change {item.Key}: {e.Message}");
        }
    }

    /// <summary>
    /// Files a problem reported from the app as a Bug (or a Task, where the project has no Bug type) in the
    /// project chosen for reports, labelled so it can be found again. A ticket made from a session goes to the
    /// project it names (or the one for reports), as the issue type it names, with its own labels.
    /// </summary>
    public async ValueTask<IssueFiled> FileAsync(IssueReport report, CancellationToken ct)
    {
        if (await connections.GetJiraSignInAsync(ct) is not { } signIn)
        {
            return new IssueFiled(false, report.FromSession
                ? "Jira isn't connected. Connect it in Settings > Connections to create tickets."
                : "Connect Jira in Settings to report problems as tickets.");
        }

        var project = report.Project.Trim().ToUpperInvariant() is { Length: > 0 } chosen ? chosen : signIn.Connection.ReportProjectOrFirst;
        if (!ProjectKey().IsMatch(project))
        {
            return new IssueFiled(false, report.Project.Trim().Length > 0
                ? $"\u201C{report.Project.Trim()}\u201D isn't a Jira project key, such as SHOP."
                : report.FromSession
                    ? "Choose the project to create the ticket in."
                    : "Choose the project for reports in Settings > Connections > Jira.");
        }

        try
        {
            var key = await client.CreateIssueAsync(signIn.Connection, signIn.Token, project, report with { Project = project }, ct);
            return new IssueFiled(true, report.FromSession
                ? $"Created {key}."
                : $"Filed {key}. It shows in the feed, ready to start work on.", key, $"{signIn.Connection.Site}/browse/{key}");
        }
        catch (JiraException e)
        {
            return new IssueFiled(false, report.FromSession ? JiraIssues.Explain(e, project, report.IssueType) : $"Couldn't file the ticket: {e.Message}");
        }
    }

    /// <summary>
    /// How many tickets one fetch reads at most, newest change first, over as many pages as that takes: a guard
    /// against a large project costing Jira dozens of requests at every poll. The feed shows the most recently
    /// changed open tickets; the rest stay in Jira.
    /// </summary>
    public const int MaxTickets = 1_000;

    /// <summary>The clock, to tell which tickets changed lately.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    public string Id => "jira";

    public string Name => "Jira";

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How far back a watched ticket's change still shows.</summary>
    public int ChangedWithinDays { get; init; } = 7;

    public async ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        if (await connections.GetJiraSignInAsync(ct) is not { } signIn)
        {
            return FeedFetch.NotConnected;
        }

        try
        {
            var jql = Jql(ProjectsFor(query, signIn.Connection), ChangedWithinDays);
            var items = await client.SearchAsync(signIn.Connection, signIn.Token, jql, MaxTickets, ct);
            var now = Time.GetUtcNow();
            return new FeedFetch([.. items.Select(issue => ToItem(issue, signIn.Connection, now, ChangedWithinDays))]);
        }
        catch (JiraException e)
        {
            return FeedFetch.Failed(e.Message);
        }
    }

    /// <summary>The most tickets the history reads in one go.</summary>
    public int MaxHistoryTickets { get; init; } = 3000;

    public async ValueTask<IReadOnlyList<Dashboard.TicketFact>?> HistoryAsync(IReadOnlyList<Board.BoardScope> scopes, DateTimeOffset since, CancellationToken ct)
    {
        if (await connections.GetJiraSignInAsync(ct) is not { } signIn)
        {
            return null;
        }

        var named = JiraConnection.ParseProjects(string.Join(',', scopes.SelectMany(s => s.KeyPrefixes)));
        var projects = named.IsEmpty ? signIn.Connection.Projects : named;
        if (projects.IsEmpty)
        {
            return []; // With no project to go by, a whole site isn't read.
        }

        try
        {
            var issues = await client.SearchHistoryAsync(signIn.Connection, signIn.Token, HistoryJql(projects, since), MaxHistoryTickets, ct);
            return [.. issues.Select(i => i with { Url = $"{signIn.Connection.Site}/browse/{i.Key}" })];
        }
        catch (JiraException)
        {
            return null;
        }
    }

    /// <summary>The history's search: tickets opened or resolved since a day, and every one still open.</summary>
    public static string HistoryJql(IReadOnlyCollection<string> projects, DateTimeOffset since)
    {
        var day = since.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var safe = projects.Where(p => ProjectKey().IsMatch(p));
        return $"project in ({string.Join(", ", safe)}) AND (created >= \"{day}\" OR resolved >= \"{day}\" OR statusCategory != Done) ORDER BY created ASC";
    }

    /// <summary>
    /// Moves the ticket to In Progress: to the status named "In Progress" when a transition leads there,
    /// else to the first one in Jira's In Progress category. A ticket already in progress is left alone.
    /// </summary>
    public async ValueTask<WorkStarted> StartedAsync(FeedItem item, CancellationToken ct)
    {
        if (await connections.GetJiraSignInAsync(ct) is not { } signIn)
        {
            return new WorkStarted(false, $"Couldn't move {item.Key} to In Progress: Jira isn't connected.");
        }

        if (!TicketKey().IsMatch(item.Key))
        {
            return new WorkStarted(false, $"\u201C{item.Key}\u201D isn't a Jira ticket key.");
        }

        try
        {
            var result = await client.StartProgressAsync(signIn.Connection, signIn.Token, item.Key, ct);
            return new WorkStarted(true, result);
        }
        catch (JiraException e)
        {
            return new WorkStarted(false, $"Couldn't move {item.Key} to In Progress: {e.Message}");
        }
    }

    [GeneratedRegex("^[A-Z][A-Z0-9_]+-[0-9]+$")]
    private static partial Regex TicketKey();

    /// <summary>
    /// Looks the cards' tickets up: key, title, status, and the epic each belongs to (its parent when that is an
    /// epic, or its parent's parent, as for a sub-task). Keys of projects this site doesn't have are left out.
    /// </summary>
    public async ValueTask<IReadOnlyList<TicketRef>> LookupAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (await connections.GetJiraSignInAsync(ct) is not { } signIn)
        {
            return [];
        }

        var valid = keys.Select(k => k.ToUpperInvariant()).Where(k => TicketKey().IsMatch(k)).Distinct().ToList();
        var found = await LookupAllAsync(signIn.Connection, signIn.Token, valid, ct);

        // A ticket whose parent isn't an epic (a sub-task under a task): its epic is the parent's parent.
        var parents = found.Values.Where(t => t.ParentKey.Length > 0 && !t.ParentIsEpic).Select(t => t.ParentKey)
            .Where(k => !found.ContainsKey(k)).Distinct().ToList();
        var above = parents.Count > 0 ? await LookupAllAsync(signIn.Connection, signIn.Token, parents, ct) : [];

        return [.. found.Values.Select(t =>
        {
            var (epicKey, epicTitle) = t.ParentIsEpic
                ? (t.ParentKey, t.ParentTitle)
                : (above.TryGetValue(t.ParentKey, out var p) || found.TryGetValue(t.ParentKey, out p)) && p.ParentIsEpic
                    ? (p.ParentKey, p.ParentTitle)
                    : ("", "");
            return new TicketRef(t.Key)
            {
                Title = t.Summary,
                Status = t.Status,
                IsDone = t.IsDone,
                Url = $"{signIn.Connection.Site}/browse/{t.Key}",
                EpicKey = epicKey,
                EpicTitle = epicTitle,
            };
        })];
    }

    private async Task<Dictionary<string, JiraTicket>> LookupAllAsync(JiraConnection connection, string token, List<string> keys, CancellationToken ct)
    {
        var found = new Dictionary<string, JiraTicket>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in keys.Chunk(JiraSearch.PageSize))
        {
            try
            {
                foreach (var t in await client.LookupAsync(connection, token, batch, ct))
                {
                    found[t.Key] = t;
                }
            }
            catch (JiraException e) when (e.Status == System.Net.HttpStatusCode.BadRequest)
            {
                // Jira refuses the whole search when one key's project, or one key, doesn't exist: ask project by
                // project, and within a project that is refused, key by key, so one bad key costs only itself.
                foreach (var project in batch.GroupBy(k => k[..k.LastIndexOf('-')]))
                {
                    if (!await TryLookupAsync(connection, token, [.. project], found, ct) && project.Count() > 1)
                    {
                        foreach (var key in project)
                        {
                            await TryLookupAsync(connection, token, [key], found, ct);
                        }
                    }
                }
            }
            catch (JiraException)
            {
                // Jira is unreachable now: the cards keep their keys, and ask again later.
            }
        }

        return found;
    }

    /// <summary>Looks the keys up into <paramref name="found"/>; false when Jira refused them (no such project or ticket).</summary>
    private async Task<bool> TryLookupAsync(JiraConnection connection, string token, List<string> keys, Dictionary<string, JiraTicket> found, CancellationToken ct)
    {
        try
        {
            foreach (var t in await client.LookupAsync(connection, token, keys, ct))
            {
                found[t.Key] = t;
            }

            return true;
        }
        catch (JiraException)
        {
            return false;
        }
    }

    /// <summary>The projects to read: the scope's ticket keys when it has some, otherwise the connection's.</summary>
    public static ImmutableList<string> ProjectsFor(FeedQuery query, JiraConnection connection) =>
        query.Scope.KeyPrefixes.IsEmpty
            ? connection.Projects
            : JiraConnection.ParseProjects(string.Join(',', query.Scope.KeyPrefixes));

    /// <summary>
    /// The search. In projects: every open ticket, and the tickets you watch that changed in the last days.
    /// With no project: the open tickets assigned to you, and the watched ones that changed, so a site with
    /// many projects isn't read whole. Project keys are checked before they get here, so nothing typed can
    /// change the query.
    /// </summary>
    public static string Jql(IReadOnlyCollection<string> projects, int changedWithinDays)
    {
        var watched = $"(watcher = currentUser() AND updated >= -{changedWithinDays}d)";
        var safe = projects.Where(p => ProjectKey().IsMatch(p)).ToList();
        return safe.Count > 0
            ? $"project in ({string.Join(", ", safe)}) AND (statusCategory != Done OR {watched}) ORDER BY updated DESC"
            : $"((assignee = currentUser() AND statusCategory != Done) OR {watched}) ORDER BY updated DESC";
    }

    /// <summary>
    /// One ticket as a feed item. Why it is there: assigned to you; changed in the last days; or simply open.
    /// </summary>
    public static FeedItem ToItem(JiraIssue issue, JiraConnection connection, DateTimeOffset now, int changedWithinDays = 7)
    {
        var assignedToYou = connection.AccountId.Length > 0 && issue.AssigneeId == connection.AccountId;
        var changed = now - issue.Updated <= TimeSpan.FromDays(changedWithinDays);
        return new FeedItem(
            $"jira:{issue.Key}",
            "Jira",
            issue.Key,
            issue.Summary,
            issue.Assignee.Length > 0 ? issue.Assignee : issue.Reporter.Length > 0 ? issue.Reporter : "Unassigned",
            issue.Updated,
            assignedToYou ? FeedReasons.AssignedToYou : changed ? FeedReasons.Changed : FeedReasons.Open)
        {
            IsMine = assignedToYou,
            Url = $"{connection.Site}/browse/{issue.Key}",
            Status = issue.Status,
            IsDone = issue.IsDone,
            Body = issue.Description,
            Labels = issue.Labels,
        };
    }

    [GeneratedRegex("^[A-Z][A-Z0-9_]+$")]
    private static partial Regex ProjectKey();
}

/// <summary>A ticket as the feed needs it.</summary>
/// <param name="IsDone">True when the ticket's status is in Jira's Done category.</param>
public sealed record JiraIssue(
    string Key, string Summary, string Status, string AssigneeId, string Assignee, string Reporter, DateTimeOffset Updated, string Description,
    bool IsDone = false)
{
    /// <summary>The ticket's labels.</summary>
    public ImmutableList<string> Labels { get; init; } = [];
}

/// <summary>A ticket looked up for a card, with its parent.</summary>
public sealed record JiraTicket(string Key, string Summary, string Status, bool IsDone, string ParentKey, string ParentTitle, bool ParentIsEpic);

/// <summary>Jira's search, and reading its answer.</summary>
public static partial class JiraSearch
{
    /// <summary>The fields a search asks for.</summary>
    public static readonly string[] Fields = ["summary", "status", "assignee", "reporter", "updated", "description", "labels"];

    /// <summary>The most tickets one page of a search asks for; Jira returns at most 100 a page.</summary>
    public const int PageSize = 100;

    /// <summary>
    /// Searches with JQL (the enhanced search, POST /rest/api/3/search/jql) and reads the tickets, page by
    /// page, until Jira says it was the last page or <paramref name="max"/> tickets have been read.
    /// </summary>
    public static async Task<IReadOnlyList<JiraIssue>> SearchAsync(
        this JiraClient client, JiraConnection connection, string token, string jql, int max, CancellationToken ct)
    {
        var all = new List<JiraIssue>();
        string? pageToken = null;
        while (all.Count < max)
        {
            using var request = JiraClient.Request(HttpMethod.Post, connection, token, "/rest/api/3/search/jql");
            var maxResults = Math.Min(PageSize, max - all.Count);
            request.Content = pageToken is null
                ? JsonContent.Create(new { jql, fields = Fields, maxResults })
                : JsonContent.Create(new { jql, fields = Fields, maxResults, nextPageToken = pageToken });
            using var json = await client.SendAsync(request, connection, ct);

            var page = ReadIssues(json.RootElement);
            all.AddRange(page.Take(max - all.Count));
            pageToken = NextPage(json.RootElement);
            if (pageToken is null || page.Count == 0)
            {
                break;
            }
        }

        return all;
    }

    /// <summary>The fields the history's search asks for.</summary>
    public static readonly string[] HistoryFields = ["summary", "status", "created", "resolutiondate", "statuscategorychangedate", "project"];

    /// <summary>Searches for the history, page by page, and reads when each ticket was opened and done.</summary>
    public static async Task<IReadOnlyList<Dashboard.TicketFact>> SearchHistoryAsync(
        this JiraClient client, JiraConnection connection, string token, string jql, int max, CancellationToken ct)
    {
        var all = new List<Dashboard.TicketFact>();
        string? pageToken = null;
        while (all.Count < max)
        {
            using var request = JiraClient.Request(HttpMethod.Post, connection, token, "/rest/api/3/search/jql");
            var maxResults = Math.Min(PageSize, max - all.Count);
            request.Content = pageToken is null
                ? JsonContent.Create(new { jql, fields = HistoryFields, maxResults })
                : JsonContent.Create(new { jql, fields = HistoryFields, maxResults, nextPageToken = pageToken });
            using var json = await client.SendAsync(request, connection, ct);
            var page = ReadHistory(json.RootElement);
            all.AddRange(page.Take(max - all.Count));
            pageToken = NextPage(json.RootElement);
            if (pageToken is null || page.Count == 0)
            {
                break;
            }
        }

        return all;
    }

    /// <summary>
    /// The tickets in a history answer: opened when created, and closed when their status is in the Done category, at
    /// their resolution date (or, for a workflow that sets none, when the status last changed category).
    /// </summary>
    public static IReadOnlyList<Dashboard.TicketFact> ReadHistory(JsonElement root)
    {
        if (!root.TryGetProperty("issues", out var issues) || issues.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<Dashboard.TicketFact>();
        foreach (var issue in issues.EnumerateArray())
        {
            var key = JiraClient.Text(issue, "key");
            if (key.Length == 0 || !issue.TryGetProperty("fields", out var fields))
            {
                continue;
            }

            var created = ParseTime(JiraClient.Text(fields, "created"));
            if (created == DateTimeOffset.MinValue)
            {
                continue;
            }

            fields.TryGetProperty("status", out var status);
            var done = status.ValueKind == JsonValueKind.Object && status.TryGetProperty("statusCategory", out var category)
                && JiraClient.Text(category, "key") == "done";
            DateTimeOffset? closed = null;
            if (done)
            {
                var resolved = ParseTime(JiraClient.Text(fields, "resolutiondate"));
                var changed = ParseTime(JiraClient.Text(fields, "statuscategorychangedate"));
                closed = resolved != DateTimeOffset.MinValue ? resolved : changed != DateTimeOffset.MinValue ? changed : created;
            }

            var project = fields.TryGetProperty("project", out var p) ? JiraClient.Text(p, "key") : "";
            list.Add(new Dashboard.TicketFact(key, JiraClient.Text(fields, "summary"), "Jira", project.Length > 0 ? project : key.Split('-')[0], created)
            {
                ClosedAt = closed,
            });
        }

        return list;
    }

    /// <summary>The fields a lookup asks for.</summary>
    public static readonly string[] LookupFields = ["summary", "status", "parent", "issuetype"];

    /// <summary>Looks tickets up by key (checked before they get here), with their parents.</summary>
    public static async Task<IReadOnlyList<JiraTicket>> LookupAsync(
        this JiraClient client, JiraConnection connection, string token, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0)
        {
            return [];
        }

        using var request = JiraClient.Request(HttpMethod.Post, connection, token, "/rest/api/3/search/jql");
        request.Content = JsonContent.Create(new { jql = $"key in ({string.Join(", ", keys)})", fields = LookupFields, maxResults = keys.Count });
        using var json = await client.SendAsync(request, connection, ct);
        return ReadTickets(json.RootElement);
    }

    /// <summary>The tickets in a lookup answer, each with its parent and whether that parent is an epic.</summary>
    public static IReadOnlyList<JiraTicket> ReadTickets(JsonElement root)
    {
        if (!root.TryGetProperty("issues", out var issues) || issues.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<JiraTicket>();
        foreach (var issue in issues.EnumerateArray())
        {
            var key = JiraClient.Text(issue, "key");
            if (key.Length == 0 || !issue.TryGetProperty("fields", out var fields))
            {
                continue;
            }

            fields.TryGetProperty("status", out var status);
            fields.TryGetProperty("parent", out var parent);
            var parentFields = parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty("fields", out var pf) ? pf : default;
            var parentType = parentFields.ValueKind == JsonValueKind.Object && parentFields.TryGetProperty("issuetype", out var pt) ? pt : default;
            var parentIsEpic = parentType.ValueKind == JsonValueKind.Object
                && ((parentType.TryGetProperty("hierarchyLevel", out var level) && level.TryGetInt32(out var l) && l >= 1)
                    || JiraClient.Text(parentType, "name").Equals("Epic", StringComparison.OrdinalIgnoreCase));
            list.Add(new JiraTicket(
                key,
                JiraClient.Text(fields, "summary"),
                JiraClient.Text(status, "name"),
                status.ValueKind == JsonValueKind.Object && status.TryGetProperty("statusCategory", out var category)
                    && JiraClient.Text(category, "key") == "done",
                JiraClient.Text(parent, "key"),
                JiraClient.Text(parentFields, "summary"),
                parentIsEpic));
        }

        return list;
    }

    /// <summary>The token for the next page, or null when this was the last page.</summary>
    public static string? NextPage(JsonElement root)
    {
        if (root.TryGetProperty("isLast", out var isLast) && isLast.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var token = JiraClient.Text(root, "nextPageToken");
        return token.Length > 0 ? token : null;
    }

    /// <summary>The tickets in a search answer. Anything missing reads as blank.</summary>
    public static IReadOnlyList<JiraIssue> ReadIssues(JsonElement root)
    {
        if (!root.TryGetProperty("issues", out var issues) || issues.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<JiraIssue>();
        foreach (var issue in issues.EnumerateArray())
        {
            var key = JiraClient.Text(issue, "key");
            if (key.Length == 0 || !issue.TryGetProperty("fields", out var fields))
            {
                continue;
            }

            fields.TryGetProperty("assignee", out var assignee);
            fields.TryGetProperty("reporter", out var reporter);
            fields.TryGetProperty("status", out var status);
            list.Add(new JiraIssue(
                key,
                JiraClient.Text(fields, "summary"),
                JiraClient.Text(status, "name"),
                JiraClient.Text(assignee, "accountId"),
                JiraClient.Text(assignee, "displayName"),
                JiraClient.Text(reporter, "displayName"),
                ParseTime(JiraClient.Text(fields, "updated")),
                fields.TryGetProperty("description", out var description) ? AdfText(description) : "",
                status.ValueKind == JsonValueKind.Object && status.TryGetProperty("statusCategory", out var category)
                    && JiraClient.Text(category, "key") == "done")
            {
                Labels = fields.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Array
                    ? [.. labels.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()!)]
                    : [],
            });
        }

        return list;
    }

    /// <summary>Jira's times, such as "2026-05-01T09:30:00.000+0000".</summary>
    public static DateTimeOffset ParseTime(string text)
    {
        var withColon = OffsetWithoutColon().Replace(text, "$1:$2");
        return DateTimeOffset.TryParse(withColon, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : DateTimeOffset.MinValue;
    }

    /// <summary>
    /// The plain text of an Atlassian Document Format value (Jira's rich text): the words, with a line
    /// break after each paragraph, heading and list item. A plain string is returned as it is.
    /// </summary>
    public static string AdfText(JsonElement node, int max = 4000)
    {
        if (node.ValueKind == JsonValueKind.String)
        {
            return Cap(node.GetString() ?? "", max);
        }

        var text = new StringBuilder();
        Walk(node, text);
        return Cap(MultipleBlankLines().Replace(text.ToString(), "\n\n").Trim(), max);
    }

    private static void Walk(JsonElement node, StringBuilder text)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var type = JiraClient.Text(node, "type");
        switch (type)
        {
            case "text":
                text.Append(JiraClient.Text(node, "text"));
                return;
            case "hardBreak":
                text.Append('\n');
                return;
            case "mention":
            case "emoji":
                if (node.TryGetProperty("attrs", out var attrs))
                {
                    text.Append(JiraClient.Text(attrs, "text"));
                }

                return;
            case "listItem":
                text.Append("- ");
                break;
        }

        if (node.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in content.EnumerateArray())
            {
                Walk(child, text);
            }
        }

        if (type is "paragraph" or "heading" or "codeBlock" or "blockquote")
        {
            text.Append("\n\n");
        }
        else if (type == "listItem")
        {
            // A list item holds a paragraph, which already ended the line.
            while (text.Length > 0 && text[^1] == '\n')
            {
                text.Length--;
            }

            text.Append('\n');
        }
    }

    private static string Cap(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + "…";

    [GeneratedRegex(@"([+-]\d{2})(\d{2})$")]
    private static partial Regex OffsetWithoutColon();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultipleBlankLines();
}

/// <summary>Creating a ticket.</summary>
public static class JiraIssues
{
    /// <summary>The label on tickets filed from the app.</summary>
    public const string ReportLabel = "reported-from-app";

    /// <summary>
    /// Creates the ticket for a report and returns its key: as the issue type it names, else a Bug, or a Task where
    /// Jira refuses a Bug.
    /// </summary>
    public static async Task<string> CreateIssueAsync(
        this JiraClient client, JiraConnection connection, string token, string project, IssueReport report, CancellationToken ct)
    {
        if (report.IssueType.Trim() is { Length: > 0 } chosen)
        {
            return await CreateAsync(client, connection, token, project, report, chosen, ct);
        }

        try
        {
            return await CreateAsync(client, connection, token, project, report, "Bug", ct);
        }
        catch (JiraException e) when (e.Status == System.Net.HttpStatusCode.BadRequest)
        {
            return await CreateAsync(client, connection, token, project, report, "Task", ct);
        }
    }

    private static async Task<string> CreateAsync(
        JiraClient client, JiraConnection connection, string token, string project, IssueReport report, string type, CancellationToken ct)
    {
        using var post = JiraClient.Request(HttpMethod.Post, connection, token, "/rest/api/3/issue");
        post.Content = JsonContent.Create(new
        {
            fields = new
            {
                project = new { key = project },
                summary = report.Title.Length > 250 ? report.Title[..250] : report.Title,
                issuetype = new { name = type },
                labels = report.Labels is { } labels ? labels.ToArray() : [ReportLabel],
                description = Description(report),
            },
        });
        using var json = await client.SendAsync(post, connection, ct);
        return JiraClient.Text(json.RootElement, "key") is { Length: > 0 } key ? key : throw new JiraException("Jira didn't say which ticket it made.");
    }

    /// <summary>
    /// What went wrong when Jira refused a ticket made from a session, in words fit for the form: no permission, a
    /// label or issue type it won't take, or what it said.
    /// </summary>
    public static string Explain(JiraException e, string project, string issueType)
    {
        string? Field(string name) => e.FieldErrors.TryGetValue(name, out var why) ? why : null;
        return e.Status switch
        {
            System.Net.HttpStatusCode.Unauthorized => "Jira did not accept the email and API token. Check the connection in Settings > Connections.",
            System.Net.HttpStatusCode.Forbidden => $"This Jira account may not create tickets in {project}.",
            _ when Field("labels") is { } why => $"Jira refused the labels: {why}",
            _ when Field("issuetype") is { } why => $"Jira won't take the issue type \u201C{issueType}\u201D in {project}: {why}",
            _ when Field("project") is { } why => $"Jira won't create tickets in {project}: {why}",
            _ when e.Reasons.FirstOrDefault(r => r.Contains("permission", StringComparison.OrdinalIgnoreCase)) is { } why
                => $"This Jira account may not create tickets in {project}: {why}",
            _ => $"Couldn't create the ticket: {e.Message}",
        };
    }

    /// <summary>The ticket's text, in Atlassian Document Format: what happened, then the app's version, the screen and the log.</summary>
    public static object Description(IssueReport report)
    {
        static object Paragraph(string text) => new { type = "paragraph", content = new object[] { new { type = "text", text } } };
        var blocks = new List<object>();
        foreach (var para in report.WhatHappened.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            blocks.Add(Paragraph(para));
        }

        if (!report.FromSession)
        {
            blocks.Add(new { type = "heading", attrs = new { level = 3 }, content = new object[] { new { type = "text", text = "Where" } } });
            blocks.Add(Paragraph($"Version {report.AppVersion}. Screen: {report.Screen}."));
        }

        if (!report.LogLines.IsEmpty)
        {
            blocks.Add(new { type = "heading", attrs = new { level = 3 }, content = new object[] { new { type = "text", text = "Recent log (masked)" } } });
            blocks.Add(new { type = "codeBlock", content = new object[] { new { type = "text", text = string.Join("\n", report.LogLines) } } });
        }

        blocks.Add(Paragraph(report.FromSession ? "Created from an agent session in XtremeAgentDeck." : "Reported from inside XtremeAgentDeck."));
        return new { type = "doc", version = 1, content = blocks };
    }
}

/// <summary>Moving a ticket through its workflow.</summary>
public static class JiraTransitions
{
    /// <summary>Jira's key for the In Progress status category.</summary>
    public const string InProgressCategory = "indeterminate";

    /// <summary>
    /// Moves the ticket to In Progress unless it is there already, and says what happened. Throws
    /// <see cref="JiraException"/> when Jira refuses or no transition leads to In Progress.
    /// </summary>
    public static async Task<string> StartProgressAsync(
        this JiraClient client, JiraConnection connection, string token, string key, CancellationToken ct)
    {
        using (var get = JiraClient.Request(HttpMethod.Get, connection, token, $"/rest/api/3/issue/{key}?fields=status"))
        using (var issue = await client.SendAsync(get, connection, ct))
        {
            if (issue.RootElement.TryGetProperty("fields", out var fields) && fields.TryGetProperty("status", out var status)
                && status.TryGetProperty("statusCategory", out var category) && JiraClient.Text(category, "key") == InProgressCategory)
            {
                return $"{key} is already {JiraClient.Text(status, "name")}.";
            }
        }

        string id, name;
        using (var list = JiraClient.Request(HttpMethod.Get, connection, token, $"/rest/api/3/issue/{key}/transitions"))
        using (var transitions = await client.SendAsync(list, connection, ct))
        {
            (id, name) = PickInProgress(transitions.RootElement)
                ?? throw new JiraException("no transition leads to In Progress from where the ticket is.");
        }

        using var post = JiraClient.Request(HttpMethod.Post, connection, token, $"/rest/api/3/issue/{key}/transitions");
        post.Content = JsonContent.Create(new { transition = new { id } });
        await client.SendNoContentAsync(post, connection, ct);
        return $"Moved {key} to {name}.";
    }

    /// <summary>One way a ticket can move from where it is: the transition and the status it leads to.</summary>
    public sealed record Move(string Id, string Status, bool IsDone);

    /// <summary>The ways the ticket can move from where it is.</summary>
    public static async Task<IReadOnlyList<Move>> TransitionsAsync(this JiraClient client, JiraConnection connection, string token, string key, CancellationToken ct)
    {
        using var list = JiraClient.Request(HttpMethod.Get, connection, token, $"/rest/api/3/issue/{key}/transitions");
        using var json = await client.SendAsync(list, connection, ct);
        return ReadMoves(json.RootElement);
    }

    /// <summary>The moves in a transitions answer.</summary>
    public static IReadOnlyList<Move> ReadMoves(JsonElement root) =>
        !root.TryGetProperty("transitions", out var transitions) || transitions.ValueKind != JsonValueKind.Array
            ? []
            : [.. transitions.EnumerateArray().Select(t =>
            {
                t.TryGetProperty("to", out var to);
                to.TryGetProperty("statusCategory", out var category);
                return new Move(JiraClient.Text(t, "id"), JiraClient.Text(to, "name"), JiraClient.Text(category, "key") == "done");
            }).Where(m => m.Id.Length > 0 && m.Status.Length > 0)];

    /// <summary>Takes a transition.</summary>
    public static async Task TransitionAsync(this JiraClient client, JiraConnection connection, string token, string key, string transitionId, CancellationToken ct)
    {
        using var post = JiraClient.Request(HttpMethod.Post, connection, token, $"/rest/api/3/issue/{key}/transitions");
        post.Content = JsonContent.Create(new { transition = new { id = transitionId } });
        await client.SendNoContentAsync(post, connection, ct);
    }

    /// <summary>Adds a comment, as plain paragraphs.</summary>
    public static async Task CommentAsync(this JiraClient client, JiraConnection connection, string token, string key, string text, CancellationToken ct)
    {
        using var post = JiraClient.Request(HttpMethod.Post, connection, token, $"/rest/api/3/issue/{key}/comment");
        var paragraphs = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => (object)new { type = "paragraph", content = new object[] { new { type = "text", text = p } } });
        post.Content = JsonContent.Create(new { body = new { type = "doc", version = 1, content = paragraphs.ToArray() } });
        using var _ = await client.SendAsync(post, connection, ct);
    }

    /// <summary>Assigns the ticket to an account.</summary>
    public static async Task AssignAsync(this JiraClient client, JiraConnection connection, string token, string key, string accountId, CancellationToken ct)
    {
        using var put = JiraClient.Request(HttpMethod.Put, connection, token, $"/rest/api/3/issue/{key}/assignee");
        put.Content = JsonContent.Create(new { accountId });
        await client.SendNoContentAsync(put, connection, ct);
    }

    /// <summary>
    /// The transition to take: one to a status named "In Progress" first, else the first to a status in the
    /// In Progress category. Null when there is none.
    /// </summary>
    public static (string Id, string Name)? PickInProgress(JsonElement root)
    {
        if (!root.TryGetProperty("transitions", out var transitions) || transitions.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var options = transitions.EnumerateArray()
            .Select(t =>
            {
                t.TryGetProperty("to", out var to);
                to.TryGetProperty("statusCategory", out var category);
                return (Id: JiraClient.Text(t, "id"), Name: JiraClient.Text(to, "name"), Category: JiraClient.Text(category, "key"));
            })
            .Where(t => t.Id.Length > 0 && t.Category == InProgressCategory)
            .ToList();

        var pick = options.FirstOrDefault(t => t.Name.Equals("In Progress", StringComparison.OrdinalIgnoreCase));
        pick = pick.Id is null ? options.FirstOrDefault() : pick;
        return pick.Id is null ? null : (pick.Id, pick.Name);
    }
}
