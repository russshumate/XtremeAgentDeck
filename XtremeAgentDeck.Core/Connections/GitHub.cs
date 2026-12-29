using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Connections;

/// <summary>The GitHub connection as kept in the settings file: the account and the repositories to watch. The token goes to the secure store.</summary>
public sealed partial record GitHubSettings
{
    public const string Section = "github";

    /// <summary>The account the token signs in as.</summary>
    public string Login { get; init; } = "";

    /// <summary>The repositories to watch, as "owner/name".</summary>
    public ImmutableList<string> Repositories { get; init; } = [];

    public bool IsConnected => Login.Length > 0;

    /// <summary>The name the token is filed under in the secure store.</summary>
    public string SecretName => $"github:{Login.ToLowerInvariant()}";

    /// <summary>Repositories as typed ("owner/name", or a github.com link), checked; anything else is left out.</summary>
    public static ImmutableList<string> ParseRepositories(string? text) =>
        [.. (text ?? "").Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Trim().Replace("https://github.com/", "", StringComparison.OrdinalIgnoreCase).TrimEnd('/'))
            .Select(r => r.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? r[..^4] : r)
            .Where(r => RepositoryName().IsMatch(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    [GeneratedRegex(@"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$")]
    public static partial Regex RepositoryName();
}

/// <summary>An issue (or pull request) as the feed needs it.</summary>
public sealed record GitHubIssue(
    string Repository, int Number, string Title, string Body, string State, string Author, ImmutableList<string> Assignees,
    ImmutableList<string> Labels, DateTimeOffset Updated, string Url, bool IsPullRequest)
{
    /// <summary>When it was opened.</summary>
    public DateTimeOffset? Created { get; init; }

    /// <summary>When it was closed; null while open.</summary>
    public DateTimeOffset? Closed { get; init; }
}

/// <summary>Something went wrong with GitHub, in words fit to show.</summary>
public sealed class GitHubException(string message, HttpStatusCode? status = null, Exception? inner = null) : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>Talks to GitHub's REST API with a token.</summary>
public sealed class GitHubClient(HttpClient http)
{
    public const string Api = "https://api.github.com";

    /// <summary>The account the token signs in as.</summary>
    public async Task<string> GetLoginAsync(string token, CancellationToken ct)
    {
        using var json = await SendAsync(HttpMethod.Get, "/user", token, null, ct);
        return Text(json.RootElement, "login");
    }

    /// <summary>Searches issues and pull requests (GET /search/issues), newest change first.</summary>
    public async Task<IReadOnlyList<GitHubIssue>> SearchAsync(string token, string query, int perPage, CancellationToken ct)
    {
        using var json = await SendAsync(HttpMethod.Get, $"/search/issues?q={Uri.EscapeDataString(query)}&sort=updated&order=desc&per_page={perPage}", token, null, ct);
        return ReadIssues(json.RootElement);
    }

    /// <summary>Adds a comment to an issue.</summary>
    public async Task CommentAsync(string token, string repository, int number, string body, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Post, $"/repos/{repository}/issues/{number}/comments", token, new { body }, ct);
    }

    /// <summary>Adds assignees to an issue, keeping the ones it has.</summary>
    public async Task AddAssigneesAsync(string token, string repository, int number, IReadOnlyList<string> assignees, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Post, $"/repos/{repository}/issues/{number}/assignees", token, new { assignees }, ct);
    }

    /// <summary>Adds labels to an issue, keeping the ones it has.</summary>
    public async Task AddLabelsAsync(string token, string repository, int number, IReadOnlyList<string> labels, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Post, $"/repos/{repository}/issues/{number}/labels", token, new { labels }, ct);
    }

    /// <summary>Changes an issue: its state ("closed"), assignees or labels; null leaves a part as it is.</summary>
    public async Task UpdateAsync(string token, string repository, int number, string? state, IReadOnlyList<string>? assignees, IReadOnlyList<string>? labels, CancellationToken ct)
    {
        var body = new Dictionary<string, object>();
        if (state is not null)
        {
            body["state"] = state;
        }

        if (assignees is not null)
        {
            body["assignees"] = assignees;
        }

        if (labels is not null)
        {
            body["labels"] = labels;
        }

        using var _ = await SendAsync(HttpMethod.Patch, $"/repos/{repository}/issues/{number}", token, body, ct);
    }

    /// <summary>Reads anything from GitHub's REST API (a GET), as JSON.</summary>
    public Task<JsonDocument> GetAsync(string token, string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, token, null, ct);

    /// <summary>Merges a pull request (PUT /repos/{repository}/pulls/{number}/merge).</summary>
    public async Task MergeAsync(string token, string repository, int number, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Put, $"/repos/{repository}/pulls/{number}/merge", token, new { }, ct);
    }

    /// <summary>The issues in a search answer. Anything missing reads as blank.</summary>
    public static IReadOnlyList<GitHubIssue> ReadIssues(JsonElement root)
    {
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<GitHubIssue>();
        foreach (var i in items.EnumerateArray())
        {
            var url = Text(i, "html_url");
            var repository = Text(i, "repository_url").Replace(Api + "/repos/", "", StringComparison.OrdinalIgnoreCase);
            if (url.Length == 0 || !i.TryGetProperty("number", out var n) || !n.TryGetInt32(out var number))
            {
                continue;
            }

            static ImmutableList<string> Names(JsonElement o, string property, string field) =>
                o.TryGetProperty(property, out var a) && a.ValueKind == JsonValueKind.Array
                    ? [.. a.EnumerateArray().Select(x => Text(x, field)).Where(x => x.Length > 0)]
                    : [];

            list.Add(new GitHubIssue(
                repository,
                number,
                Text(i, "title"),
                Text(i, "body"),
                Text(i, "state"),
                i.TryGetProperty("user", out var user) ? Text(user, "login") : "",
                Names(i, "assignees", "login"),
                Names(i, "labels", "name"),
                DateTimeOffset.TryParse(Text(i, "updated_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue,
                url,
                i.TryGetProperty("pull_request", out var pr) && pr.ValueKind == JsonValueKind.Object)
            {
                Created = DateTimeOffset.TryParse(Text(i, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created) ? created : null,
                Closed = DateTimeOffset.TryParse(Text(i, "closed_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var closed) ? closed : null,
            });
        }

        return list;
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, string token, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Api + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("XtremeAgentDeck", "1.0"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            throw new GitHubException("Could not reach GitHub. Check your connection.", null, e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new GitHubException("GitHub took too long to answer.", null, e);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new GitHubException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "GitHub did not accept the token.",
                    HttpStatusCode.Forbidden => "GitHub refused: the token may lack the access, or the rate limit was reached.",
                    HttpStatusCode.NotFound => "GitHub has no such repository or issue, or the token can't see it.",
                    HttpStatusCode.UnprocessableEntity => "GitHub couldn't do that with what was sent.",
                    _ => $"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}.",
                }, response.StatusCode);
            }

            var text = await response.Content.ReadAsStringAsync(ct);
            try
            {
                return JsonDocument.Parse(text.Length > 0 ? text : "{}");
            }
            catch (JsonException e)
            {
                throw new GitHubException("GitHub answered with something that isn't JSON.", response.StatusCode, e);
            }
        }
    }

    internal static string Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

/// <summary>
/// The GitHub connection: a token (kept in the secure store, never sent to companions) and the repositories to
/// watch. The token is only read back here, to sign requests.
/// </summary>
public sealed class GitHubConnection(ISettingsStore settings, ISecretStore secrets, GitHubClient client)
{
    public event EventHandler? Changed;

    public async ValueTask<GitHubSettings> LoadAsync(CancellationToken ct) =>
        await settings.LoadAsync(GitHubSettings.Section, new GitHubSettings(), ct);

    /// <summary>The settings and token to sign requests with; null when not connected.</summary>
    public async ValueTask<(GitHubSettings Settings, string Token)?> GetSignInAsync(CancellationToken ct)
    {
        var saved = await LoadAsync(ct);
        return saved.IsConnected && await secrets.ReadAsync(saved.SecretName, ct) is { Length: > 0 } token ? (saved, token) : null;
    }

    /// <summary>Checks the token with GitHub, then keeps it in the secure store, with the repositories to watch.</summary>
    public async ValueTask<ConnectionResult> ConnectAsync(string? token, string? repositories, CancellationToken ct)
    {
        if (!secrets.IsAvailable)
        {
            return new(false, "This device has no secure store for the token, so GitHub cannot be connected here.");
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return new(false, "Paste a token. Create a fine-grained one at github.com, under Settings, Developer settings.");
        }

        string login;
        try
        {
            login = await client.GetLoginAsync(token.Trim(), ct);
        }
        catch (GitHubException e)
        {
            return new(false, e.Message);
        }

        var earlier = await LoadAsync(ct);
        if (earlier.IsConnected && !earlier.Login.Equals(login, StringComparison.OrdinalIgnoreCase))
        {
            await secrets.DeleteAsync(earlier.SecretName, ct);
        }

        var saved = new GitHubSettings { Login = login, Repositories = GitHubSettings.ParseRepositories(repositories) };
        await secrets.WriteAsync(saved.SecretName, token.Trim(), ct);
        await settings.SaveAsync(GitHubSettings.Section, saved, ct);
        Changed?.Invoke(this, EventArgs.Empty);
        return new(true, $"Connected as {login}.");
    }

    /// <summary>Changes the repositories to watch.</summary>
    public async ValueTask SaveRepositoriesAsync(string? repositories, CancellationToken ct)
    {
        var saved = await LoadAsync(ct);
        await settings.SaveAsync(GitHubSettings.Section, saved with { Repositories = GitHubSettings.ParseRepositories(repositories) }, ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets the account and removes the token from the secure store.</summary>
    public async ValueTask DisconnectAsync(CancellationToken ct)
    {
        var saved = await LoadAsync(ct);
        if (saved.IsConnected)
        {
            await secrets.DeleteAsync(saved.SecretName, ct);
        }

        await settings.SaveAsync(GitHubSettings.Section, new GitHubSettings { Repositories = saved.Repositories }, ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
