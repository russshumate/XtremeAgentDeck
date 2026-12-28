using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Connections;

/// <summary>
/// The Outlook connection as it is kept in the settings file: the app registration to sign in with, the account
/// signed in, and the rules for which mail needs you. The sign-in itself (a refresh token) goes to the secure store.
/// </summary>
/// <param name="ClientId">The application (client) ID of an app registration in Microsoft Entra, set up for public clients.</param>
/// <param name="Tenant">The directory to sign in to: "common" for any account, "organizations", "consumers", or a tenant ID.</param>
public sealed record OutlookSettings(string ClientId = "", string Tenant = "common")
{
    public const string Section = "outlook";

    /// <summary>The account signed in, as "name@example.com"; blank when not signed in.</summary>
    public string Account { get; init; } = "";

    /// <summary>Senders whose mail always needs you: addresses or domains ("boss@example.com", "@client.example").</summary>
    public ImmutableList<string> Senders { get; init; } = [];

    /// <summary>Words that make a subject need you ("urgent", "invoice").</summary>
    public ImmutableList<string> Keywords { get; init; } = [];

    /// <summary>True once an account is signed in.</summary>
    public bool IsSignedIn => Account.Length > 0;

    /// <summary>The name the sign-in is filed under in the secure store.</summary>
    public string SecretName => $"outlook:{ClientId}:{Account.ToLowerInvariant()}";

    /// <summary>A list typed with commas or one per line.</summary>
    public static ImmutableList<string> ParseList(string? text) =>
        [.. (text ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>What Microsoft's sign-in asks you to do: open a page and type a code there.</summary>
/// <param name="UserCode">The code to type.</param>
/// <param name="VerificationUri">The page to type it on.</param>
/// <param name="DeviceCode">The app's side of the code, to ask for the tokens with.</param>
/// <param name="Interval">How long to wait between asks.</param>
/// <param name="ExpiresAt">When the code stops working.</param>
public sealed record DeviceCodePrompt(string UserCode, string VerificationUri, string DeviceCode, TimeSpan Interval, DateTimeOffset ExpiresAt)
{
    public string Text => $"Open {VerificationUri} and enter the code {UserCode}.";
}

/// <summary>Tokens from Microsoft's sign-in.</summary>
public sealed record MicrosoftTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

/// <summary>Something went wrong with Microsoft's sign-in or with Graph, in words fit to show.</summary>
public sealed class OutlookException(string message, string? code = null, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The sign-in's error code, such as "authorization_pending".</summary>
    public string? Code { get; } = code;
}

/// <summary>
/// Signs in with Microsoft by the device code flow (OAuth 2.0 device authorization grant): the app shows a code,
/// you type it on Microsoft's page in any browser and sign in there. The app never sees your password.
/// </summary>
public sealed class MicrosoftSignIn(HttpClient http, TimeProvider? time = null)
{
    /// <summary>What the app asks to do: read your mail, know who you are, and stay signed in.</summary>
    public const string Scopes = "offline_access User.Read Mail.Read";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private static Uri Endpoint(OutlookSettings settings, string path) =>
        new($"https://login.microsoftonline.com/{Uri.EscapeDataString(settings.Tenant.Length > 0 ? settings.Tenant : "common")}/oauth2/v2.0/{path}");

    /// <summary>Starts a sign-in: the code to show.</summary>
    public async Task<DeviceCodePrompt> StartAsync(OutlookSettings settings, CancellationToken ct)
    {
        using var json = await PostAsync(Endpoint(settings, "devicecode"), new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientId,
            ["scope"] = Scopes,
        }, ct);
        var root = json.RootElement;
        return new DeviceCodePrompt(
            Text(root, "user_code"),
            Text(root, "verification_uri"),
            Text(root, "device_code"),
            TimeSpan.FromSeconds(Number(root, "interval", 5)),
            _time.GetUtcNow().AddSeconds(Number(root, "expires_in", 900)));
    }

    /// <summary>
    /// Waits for you to finish signing in on Microsoft's page, asking at the interval it set, and returns the
    /// tokens. Throws <see cref="OutlookException"/> when the code expires or the sign-in is refused.
    /// </summary>
    public async Task<MicrosoftTokens> WaitAsync(OutlookSettings settings, DeviceCodePrompt prompt, CancellationToken ct)
    {
        var interval = prompt.Interval;
        while (_time.GetUtcNow() < prompt.ExpiresAt)
        {
            await Task.Delay(interval, _time, ct);
            try
            {
                return await TokenAsync(settings, new Dictionary<string, string>
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["client_id"] = settings.ClientId,
                    ["device_code"] = prompt.DeviceCode,
                }, ct);
            }
            catch (OutlookException e) when (e.Code == "authorization_pending")
            {
                // Not yet: ask again.
            }
            catch (OutlookException e) when (e.Code == "slow_down")
            {
                interval += TimeSpan.FromSeconds(5);
            }
        }

        throw new OutlookException("The code expired before the sign-in finished. Start again.", "expired_token");
    }

    /// <summary>New tokens from a refresh token.</summary>
    public Task<MicrosoftTokens> RefreshAsync(OutlookSettings settings, string refreshToken, CancellationToken ct) =>
        TokenAsync(settings, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = settings.ClientId,
            ["refresh_token"] = refreshToken,
            ["scope"] = Scopes,
        }, ct);

    private async Task<MicrosoftTokens> TokenAsync(OutlookSettings settings, Dictionary<string, string> form, CancellationToken ct)
    {
        using var json = await PostAsync(Endpoint(settings, "token"), form, ct);
        var root = json.RootElement;
        return new MicrosoftTokens(Text(root, "access_token"), Text(root, "refresh_token"), _time.GetUtcNow().AddSeconds(Number(root, "expires_in", 3600)));
    }

    private async Task<JsonDocument> PostAsync(Uri uri, Dictionary<string, string> form, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(uri, new FormUrlEncodedContent(form), ct);
        }
        catch (HttpRequestException e)
        {
            throw new OutlookException("Could not reach Microsoft's sign-in. Check your connection.", null, e);
        }

        using (response)
        {
            JsonDocument json;
            try
            {
                json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            }
            catch (JsonException e)
            {
                throw new OutlookException("Microsoft's sign-in answered with something that isn't JSON.", null, e);
            }

            if (response.IsSuccessStatusCode)
            {
                return json;
            }

            using (json)
            {
                var code = Text(json.RootElement, "error");
                throw new OutlookException(code switch
                {
                    "authorization_pending" => "Waiting for you to sign in.",
                    "authorization_declined" => "The sign-in was declined.",
                    "expired_token" => "The code expired before the sign-in finished. Start again.",
                    "invalid_grant" => "The sign-in is no longer valid. Sign in again.",
                    "invalid_client" or "unauthorized_client" => "Microsoft doesn't know that application ID, or it isn't set up for public clients.",
                    _ => FirstLine(Text(json.RootElement, "error_description")) is { Length: > 0 } said ? said : $"Microsoft's sign-in answered {(int)response.StatusCode}.",
                }, code);
            }
        }
    }

    private static string FirstLine(string text) => text.Split(['\r', '\n'], 2)[0].Trim();

    internal static string Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Number(JsonElement o, string name, int fallback) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : fallback;
}

/// <summary>One message, as the feed needs it.</summary>
public sealed record MailMessage(
    string Id, string Subject, string FromName, string FromAddress, ImmutableList<string> To, DateTimeOffset Received,
    bool IsRead, string Flag, string WebLink, string Preview)
{
    /// <summary>True when the message is flagged for follow-up and not yet done.</summary>
    public bool IsFlagged => Flag.Equals("flagged", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when its follow-up flag was marked done.</summary>
    public bool IsFlagDone => Flag.Equals("complete", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads mail through Microsoft Graph.</summary>
public sealed class GraphMailClient(HttpClient http)
{
    public const string Base = "https://graph.microsoft.com/v1.0";

    private const string Select = "id,subject,from,toRecipients,receivedDateTime,isRead,flag,webLink,bodyPreview";

    /// <summary>The signed-in account's address.</summary>
    public async Task<string> GetAccountAsync(string accessToken, CancellationToken ct)
    {
        using var json = await GetAsync($"{Base}/me?$select=mail,userPrincipalName", accessToken, ct);
        var mail = MicrosoftSignIn.Text(json.RootElement, "mail");
        return mail.Length > 0 ? mail : MicrosoftSignIn.Text(json.RootElement, "userPrincipalName");
    }

    /// <summary>The inbox's messages received since a time, newest first.</summary>
    public Task<IReadOnlyList<MailMessage>> InboxSinceAsync(string accessToken, DateTimeOffset since, int top, CancellationToken ct) =>
        ListAsync($"{Base}/me/mailFolders/inbox/messages?$select={Select}&$top={top}"
            + $"&$filter=receivedDateTime ge {since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}&$orderby=receivedDateTime desc", accessToken, ct);

    /// <summary>The messages flagged for follow-up, in any folder.</summary>
    public Task<IReadOnlyList<MailMessage>> FlaggedAsync(string accessToken, int top, CancellationToken ct) =>
        ListAsync($"{Base}/me/messages?$select={Select}&$top={top}&$filter=flag/flagStatus eq 'flagged'", accessToken, ct);

    private async Task<IReadOnlyList<MailMessage>> ListAsync(string url, string accessToken, CancellationToken ct)
    {
        using var json = await GetAsync(url, accessToken, ct);
        return ReadMessages(json.RootElement);
    }

    /// <summary>The messages in a Graph answer. Anything missing reads as blank.</summary>
    public static IReadOnlyList<MailMessage> ReadMessages(JsonElement root)
    {
        if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        static JsonElement Address(JsonElement recipient) =>
            recipient.ValueKind == JsonValueKind.Object && recipient.TryGetProperty("emailAddress", out var a) ? a : default;

        var list = new List<MailMessage>();
        foreach (var m in value.EnumerateArray())
        {
            var id = MicrosoftSignIn.Text(m, "id");
            if (id.Length == 0)
            {
                continue;
            }

            var from = Address(m.TryGetProperty("from", out var f) ? f : default);
            var to = m.TryGetProperty("toRecipients", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Select(r => MicrosoftSignIn.Text(Address(r), "address")).Where(a => a.Length > 0).ToImmutableList()
                : [];
            var flag = m.TryGetProperty("flag", out var fl) ? MicrosoftSignIn.Text(fl, "flagStatus") : "";
            list.Add(new MailMessage(
                id,
                MicrosoftSignIn.Text(m, "subject"),
                MicrosoftSignIn.Text(from, "name"),
                MicrosoftSignIn.Text(from, "address"),
                to,
                DateTimeOffset.TryParse(MicrosoftSignIn.Text(m, "receivedDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue,
                m.TryGetProperty("isRead", out var read) && read.ValueKind == JsonValueKind.True,
                flag,
                MicrosoftSignIn.Text(m, "webLink"),
                MicrosoftSignIn.Text(m, "bodyPreview")));
        }

        return list;
    }

    private async Task<JsonDocument> GetAsync(string url, string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            throw new OutlookException("Could not reach Microsoft Graph. Check your connection.", null, e);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new OutlookException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Outlook's sign-in expired. Sign in again in Settings.",
                    HttpStatusCode.Forbidden => "This account didn't allow the app to read its mail.",
                    HttpStatusCode.TooManyRequests => "Outlook asked to slow down. Trying again later.",
                    _ => $"Outlook answered {(int)response.StatusCode} {response.ReasonPhrase}.",
                }, ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
            }

            try
            {
                return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            }
            catch (JsonException e)
            {
                throw new OutlookException("Outlook answered with something that isn't JSON.", null, e);
            }
        }
    }
}

/// <summary>
/// The Outlook connection: signing in with Microsoft, keeping the sign-in in the secure store, and handing out
/// an access token to read mail with. The refresh token is never shown, and never leaves this desktop.
/// </summary>
public sealed class OutlookConnection(ISettingsStore settings, ISecretStore secrets, MicrosoftSignIn signIn, GraphMailClient graph, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private MicrosoftTokens? _current;

    /// <summary>Raised when the connection was added, changed or removed.</summary>
    public event EventHandler? Changed;

    public async ValueTask<OutlookSettings> LoadAsync(CancellationToken ct) =>
        await settings.LoadAsync(OutlookSettings.Section, new OutlookSettings(), ct);

    /// <summary>Starts signing in with the application ID typed: the code to show.</summary>
    public async ValueTask<(DeviceCodePrompt? Prompt, string Message)> StartSignInAsync(string? clientId, string? tenant, CancellationToken ct)
    {
        if (!secrets.IsAvailable)
        {
            return (null, "This device has no secure store for the sign-in, so Outlook cannot be connected here.");
        }

        if (!Guid.TryParse(clientId?.Trim(), out var id))
        {
            return (null, "Enter the application (client) ID of your app registration: a GUID, from the Microsoft Entra admin center.");
        }

        var saved = (await LoadAsync(ct)) with { ClientId = id.ToString(), Tenant = string.IsNullOrWhiteSpace(tenant) ? "common" : tenant.Trim() };
        try
        {
            var prompt = await signIn.StartAsync(saved, ct);
            await settings.SaveAsync(OutlookSettings.Section, saved with { Account = "" }, ct);
            return (prompt, prompt.Text);
        }
        catch (OutlookException e)
        {
            return (null, e.Message);
        }
    }

    /// <summary>Waits for the sign-in to finish, then keeps it: the refresh token in the secure store.</summary>
    public async ValueTask<ConnectionResult> FinishSignInAsync(DeviceCodePrompt prompt, CancellationToken ct)
    {
        var saved = await LoadAsync(ct);
        try
        {
            var tokens = await signIn.WaitAsync(saved, prompt, ct);
            var account = await graph.GetAccountAsync(tokens.AccessToken, ct);
            saved = saved with { Account = account };
            await secrets.WriteAsync(saved.SecretName, tokens.RefreshToken, ct);
            await settings.SaveAsync(OutlookSettings.Section, saved, ct);
            _current = tokens;
            Changed?.Invoke(this, EventArgs.Empty);
            return new(true, $"Signed in as {account}.");
        }
        catch (OutlookException e)
        {
            return new(false, e.Message);
        }
    }

    /// <summary>Saves which senders and words make mail need you.</summary>
    public async ValueTask SaveRulesAsync(string? senders, string? keywords, CancellationToken ct)
    {
        var saved = await LoadAsync(ct);
        await settings.SaveAsync(OutlookSettings.Section, saved with
        {
            Senders = OutlookSettings.ParseList(senders),
            Keywords = OutlookSettings.ParseList(keywords),
        }, ct);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Signs out: forgets the account and removes the sign-in from the secure store.</summary>
    public async ValueTask DisconnectAsync(CancellationToken ct)
    {
        var saved = await LoadAsync(ct);
        if (saved.IsSignedIn)
        {
            await secrets.DeleteAsync(saved.SecretName, ct);
        }

        await settings.SaveAsync(OutlookSettings.Section, saved with { Account = "" }, ct);
        _current = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// An access token to read mail with, renewed from the stored sign-in when it is about to expire; null when
    /// not signed in. Throws <see cref="OutlookException"/> when the sign-in no longer works.
    /// </summary>
    public async ValueTask<(OutlookSettings Settings, string AccessToken)?> GetAccessAsync(CancellationToken ct)
    {
        var saved = await LoadAsync(ct);
        if (!saved.IsSignedIn || saved.ClientId.Length == 0)
        {
            return null;
        }

        if (_current is { } current && current.ExpiresAt - _time.GetUtcNow() > TimeSpan.FromMinutes(2))
        {
            return (saved, current.AccessToken);
        }

        if (await secrets.ReadAsync(saved.SecretName, ct) is not { Length: > 0 } refresh)
        {
            return null;
        }

        var tokens = await signIn.RefreshAsync(saved, refresh, ct);
        if (tokens.RefreshToken.Length > 0 && tokens.RefreshToken != refresh)
        {
            await secrets.WriteAsync(saved.SecretName, tokens.RefreshToken, ct);
        }

        _current = tokens;
        return (saved, tokens.AccessToken);
    }
}
