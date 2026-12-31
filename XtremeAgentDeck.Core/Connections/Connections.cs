using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Connections;

/// <summary>A Jira Cloud site the app reads tickets from. The API token is not here: it lives in the secure store.</summary>
/// <param name="Site">The site's address, such as https://example.atlassian.net.</param>
/// <param name="Email">The email address the API token belongs to.</param>
public sealed partial record JiraConnection(string Site, string Email)
{
    /// <summary>The account the token signs in as.</summary>
    public string AccountId { get; init; } = "";

    /// <summary>The account's display name, shown as "Connected as …".</summary>
    public string AccountName { get; init; } = "";

    /// <summary>The projects (spaces) to watch, by key, such as "SHOP". Empty for every project.</summary>
    public ImmutableList<string> Projects { get; init; } = [];

    /// <summary>The project that problems reported from the app are filed in; blank for the first project watched.</summary>
    public string ReportProject { get; init; } = "";

    /// <summary>The project reports go to: the one chosen, or the first watched; blank when there is none.</summary>
    public string ReportProjectOrFirst => ReportProject.Length > 0 ? ReportProject : Projects.FirstOrDefault() ?? "";

    /// <summary>The name the token is filed under in the secure store.</summary>
    public string SecretName => $"jira:{new Uri(Site).Host}:{Email.ToLowerInvariant()}";

    /// <summary>
    /// A site address as Jira expects it: "acme", "acme.atlassian.net" and "https://acme.atlassian.net/jira/"
    /// all become "https://acme.atlassian.net". Null when it is not an address.
    /// </summary>
    public static string? NormalizeSite(string? text)
    {
        var site = (text ?? "").Trim();
        if (site.Length == 0)
        {
            return null;
        }

        if (!site.Contains('.', StringComparison.Ordinal) && !site.Contains(':', StringComparison.Ordinal) && SiteName().IsMatch(site))
        {
            site += ".atlassian.net";
        }

        if (!site.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !site.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            site = "https://" + site;
        }

        return Uri.TryCreate(site, UriKind.Absolute, out var uri) && uri.Host.Contains('.', StringComparison.Ordinal)
            ? $"{uri.Scheme}://{uri.Authority}".ToLowerInvariant()
            : null;
    }

    /// <summary>Project keys from a list typed as "SHOP, BILL" or "shop-  bill": upper case, no duplicates.</summary>
    public static ImmutableList<string> ParseProjects(string? text) =>
        [.. (text ?? "").Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim().TrimEnd('-').ToUpperInvariant())
            .Where(p => ProjectKey().IsMatch(p))
            .Distinct(StringComparer.Ordinal)];

    [GeneratedRegex("^[A-Za-z0-9-]+$")]
    private static partial Regex SiteName();

    [GeneratedRegex("^[A-Z][A-Z0-9_]+$")]
    private static partial Regex ProjectKey();
}

/// <summary>The Connections section of the settings: one entry per service, with no secrets.</summary>
public sealed record ConnectionSettings(JiraConnection? Jira = null)
{
    public const string Section = "connections";
}

/// <summary>The account a token signs in as.</summary>
public sealed record JiraAccount(string AccountId, string DisplayName);

/// <summary>A Jira request that failed, with a message fit to show.</summary>
public sealed class JiraException(string message, HttpStatusCode? status = null, Exception? inner = null) : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;

    /// <summary>What Jira said was wrong with each field it refused ("labels" → why), when it said; empty otherwise.</summary>
    public ImmutableDictionary<string, string> FieldErrors { get; init; } = ImmutableDictionary<string, string>.Empty;

    /// <summary>Jira's own words on a refused request that are not about one field.</summary>
    public ImmutableList<string> Reasons { get; init; } = [];
}

/// <summary>
/// Talks to Jira Cloud's REST API with an email and API token. It reads, and its one write moves a ticket to
/// In Progress when you start work on it.
/// </summary>
public sealed partial class JiraClient(HttpClient http)
{
    /// <summary>The account the token signs in as: proves the site, email and token work together.</summary>
    public async Task<JiraAccount> GetMyselfAsync(JiraConnection connection, string token, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, connection, token, "/rest/api/3/myself");
        using var json = await SendAsync(request, connection, ct);
        var root = json.RootElement;
        return new JiraAccount(Text(root, "accountId"), Text(root, "displayName"));
    }

    internal static HttpRequestMessage Request(HttpMethod method, JiraConnection connection, string token, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(new Uri(connection.Site), path));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{connection.Email}:{token}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    internal async Task<JsonDocument> SendAsync(HttpRequestMessage request, JiraConnection connection, CancellationToken ct)
    {
        using var response = await SendCheckedAsync(request, connection, ct);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
        catch (JsonException e)
        {
            throw new JiraException($"{connection.Site} did not answer like a Jira site.", response.StatusCode, e);
        }
    }

    /// <summary>Sends a request whose answer has no body, such as a transition.</summary>
    internal async Task SendNoContentAsync(HttpRequestMessage request, JiraConnection connection, CancellationToken ct)
    {
        using var response = await SendCheckedAsync(request, connection, ct);
    }

    /// <summary>Sends the request; a failure, or an answer that isn't a success, becomes a <see cref="JiraException"/>.</summary>
    private async Task<HttpResponseMessage> SendCheckedAsync(HttpRequestMessage request, JiraConnection connection, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            throw new JiraException($"Could not reach {connection.Site}. Check the address and your connection.", null, e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new JiraException($"{connection.Site} took too long to answer.", null, e);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var writing = request.Method != HttpMethod.Get;
            if (response.StatusCode == HttpStatusCode.BadRequest && writing)
            {
                var (fields, reasons) = await ReadErrorsAsync(response, ct);
                var said = string.Join(" ", reasons.Concat(fields.Select(f => $"{f.Key}: {f.Value}")));
                throw new JiraException(said.Length > 0 ? $"Jira refused it: {said}" : "Jira refused it.", response.StatusCode)
                {
                    FieldErrors = fields,
                    Reasons = reasons,
                };
            }

            throw new JiraException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Jira did not accept the email and API token.",
                HttpStatusCode.Forbidden => writing ? "This account may not change that ticket." : "This account may not read from Jira here.",
                HttpStatusCode.NotFound when request.RequestUri?.AbsolutePath.Contains("/issue/", StringComparison.Ordinal) == true
                    => "Jira has no such ticket, or this account can't see it.",
                HttpStatusCode.NotFound => $"There is no Jira site at {connection.Site}.",
                HttpStatusCode.TooManyRequests => "Jira asked to slow down. Trying again later.",
                _ => $"Jira answered {(int)response.StatusCode} {response.ReasonPhrase}.",
            }, response.StatusCode);
        }
    }

    /// <summary>The "errors" (by field) and "errorMessages" of a refused request; nothing when the answer has none.</summary>
    private static async Task<(ImmutableDictionary<string, string> Fields, ImmutableList<string> Reasons)> ReadErrorsAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;
            var fields = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in errors.EnumerateObject().Where(f => f.Value.ValueKind == JsonValueKind.String))
                {
                    fields[field.Name] = field.Value.GetString() ?? "";
                }
            }

            ImmutableList<string> reasons = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errorMessages", out var messages) && messages.ValueKind == JsonValueKind.Array
                ? [.. messages.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.String).Select(m => m.GetString() ?? "").Where(m => m.Length > 0)]
                : [];
            return (fields.ToImmutable(), reasons);
        }
        catch (JsonException)
        {
            return (ImmutableDictionary<string, string>.Empty, []);
        }
    }

    internal static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}

/// <summary>How connecting or testing went, in words fit to show.</summary>
public sealed record ConnectionResult(bool Succeeded, string Message);

/// <summary>
/// The services the app connects to. Each connection's settings go to the settings file, and its token to
/// the operating system's secure store, never anywhere else. Tokens are only read back here, to sign
/// requests; they are never shown again.
/// </summary>
public sealed class ConnectionService(ISettingsStore settings, ISecretStore secrets, JiraClient jira)
{
    /// <summary>Raised when a connection was added, changed or removed.</summary>
    public event EventHandler? Changed;

    /// <summary>True when tokens can be stored on this device.</summary>
    public bool CanStoreSecrets => secrets.IsAvailable;

    /// <summary>The Jira connection, if there is one.</summary>
    public async ValueTask<JiraConnection?> GetJiraAsync(CancellationToken ct) =>
        (await settings.LoadAsync(ConnectionSettings.Section, new ConnectionSettings(), ct)).Jira;

    /// <summary>The Jira connection and its token, to sign requests with; null when not connected.</summary>
    public async ValueTask<(JiraConnection Connection, string Token)?> GetJiraSignInAsync(CancellationToken ct)
    {
        if (await GetJiraAsync(ct) is not { } connection)
        {
            return null;
        }

        return await secrets.ReadAsync(connection.SecretName, ct) is { Length: > 0 } token ? (connection, token) : null;
    }

    /// <summary>Checks the site, email and token with Jira, then keeps them: the token in the secure store.</summary>
    public async ValueTask<ConnectionResult> ConnectJiraAsync(string? site, string? email, string? token, string? projects, CancellationToken ct)
    {
        if (!secrets.IsAvailable)
        {
            return new(false, "This device has no secure store for the token, so Jira cannot be connected here.");
        }

        if (JiraConnection.NormalizeSite(site) is not { } address)
        {
            return new(false, "Enter your Jira site, such as example.atlassian.net.");
        }

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
        {
            return new(false, "Enter the email address of your Atlassian account.");
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return new(false, "Paste an API token. Create one at id.atlassian.com, under Security.");
        }

        var connection = new JiraConnection(address, email.Trim()) { Projects = JiraConnection.ParseProjects(projects) };
        JiraAccount account;
        try
        {
            account = await jira.GetMyselfAsync(connection, token.Trim(), ct);
        }
        catch (JiraException e)
        {
            return new(false, e.Message);
        }

        if (await GetJiraAsync(ct) is { } earlier && earlier.SecretName != connection.SecretName)
        {
            await secrets.DeleteAsync(earlier.SecretName, ct);
        }

        await secrets.WriteAsync(connection.SecretName, token.Trim(), ct);
        connection = connection with { AccountId = account.AccountId, AccountName = account.DisplayName };
        await settings.SaveAsync(ConnectionSettings.Section, new ConnectionSettings(connection), ct);
        Changed?.Invoke(this, EventArgs.Empty);
        return new(true, $"Connected as {account.DisplayName}.");
    }

    /// <summary>Signs in with the stored token to check it still works.</summary>
    public async ValueTask<ConnectionResult> TestJiraAsync(CancellationToken ct)
    {
        if (await GetJiraAsync(ct) is not { } connection)
        {
            return new(false, "Jira is not connected.");
        }

        if (await secrets.ReadAsync(connection.SecretName, ct) is not { Length: > 0 } token)
        {
            return new(false, "The token is no longer in the secure store. Connect again.");
        }

        try
        {
            var account = await jira.GetMyselfAsync(connection, token, ct);
            return new(true, $"Jira works: signed in as {account.DisplayName}.");
        }
        catch (JiraException e)
        {
            return new(false, e.Message);
        }
    }

    /// <summary>Changes which projects to watch.</summary>
    public async ValueTask SaveJiraProjectsAsync(string? projects, CancellationToken ct)
    {
        if (await GetJiraAsync(ct) is { } connection)
        {
            await settings.SaveAsync(ConnectionSettings.Section,
                new ConnectionSettings(connection with { Projects = JiraConnection.ParseProjects(projects) }), ct);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Changes the project that problems reported from the app are filed in.</summary>
    public async ValueTask SaveJiraReportProjectAsync(string? project, CancellationToken ct)
    {
        if (await GetJiraAsync(ct) is { } connection)
        {
            var key = JiraConnection.ParseProjects(project).FirstOrDefault() ?? "";
            await settings.SaveAsync(ConnectionSettings.Section, new ConnectionSettings(connection with { ReportProject = key }), ct);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Forgets the Jira connection and removes its token from the secure store.</summary>
    public async ValueTask DisconnectJiraAsync(CancellationToken ct)
    {
        if (await GetJiraAsync(ct) is { } connection)
        {
            await secrets.DeleteAsync(connection.SecretName, ct);
        }

        await settings.SaveAsync(ConnectionSettings.Section, new ConnectionSettings(), ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
