using System.Net;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

public class SettingsStoreTests
{
    private string _folder = "";

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "settings-" + Guid.NewGuid())).FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public async Task A_section_reads_back_what_was_saved()
    {
        var store = new JsonFileSettingsStore(Path.Combine(_folder, "settings.json"));

        await store.SaveAsync(BoardSettings.Section, new BoardSettings(14), CancellationToken.None);

        (await store.LoadAsync(BoardSettings.Section, new BoardSettings(), CancellationToken.None)).HistoryDays.Should().Be(14);
    }

    [Test]
    public async Task Saving_one_section_keeps_the_others()
    {
        var path = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(path, """{ "someday": { "kept": true }, "board": { "historyDays": 3 } }""");
        var store = new JsonFileSettingsStore(path);

        await store.SaveAsync(ConnectionSettings.Section, new ConnectionSettings(new JiraConnection("https://example.atlassian.net", "a@example.com")), CancellationToken.None);

        var text = await File.ReadAllTextAsync(path);
        text.Should().Contain("\"someday\"").And.Contain("\"historyDays\": 3").And.Contain("example.atlassian.net");
    }

    [Test]
    public async Task A_missing_or_damaged_file_reads_as_the_defaults()
    {
        var path = Path.Combine(_folder, "settings.json");
        var store = new JsonFileSettingsStore(path);
        (await store.LoadAsync(BoardSettings.Section, new BoardSettings(), CancellationToken.None)).HistoryDays.Should().Be(7);

        await File.WriteAllTextAsync(path, "{ not json");
        (await store.LoadAsync(BoardSettings.Section, new BoardSettings(), CancellationToken.None)).HistoryDays.Should().Be(7);
    }

    [Test]
    public void The_history_window_stays_between_a_day_and_a_year()
    {
        new BoardSettings(0).HistoryWindow.Should().Be(TimeSpan.FromDays(1));
        new BoardSettings(5000).HistoryWindow.Should().Be(TimeSpan.FromDays(365));
    }
}

public class ConnectionServiceTests
{
    private const string Myself = """{ "accountId": "acc-1", "displayName": "Ana Ruiz", "emailAddress": "ana@example.com" }""";

    [TestCase("acme", "https://acme.atlassian.net")]
    [TestCase("acme.atlassian.net", "https://acme.atlassian.net")]
    [TestCase(" https://Acme.atlassian.net/jira/your-work ", "https://acme.atlassian.net")]
    [TestCase("jira.example.com:8443", "https://jira.example.com:8443")]
    public void Normalizes_the_site(string typed, string expected) =>
        JiraConnection.NormalizeSite(typed).Should().Be(expected);

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("not a site")]
    public void Refuses_what_is_not_a_site(string typed) =>
        JiraConnection.NormalizeSite(typed).Should().BeNull();

    [Test]
    public void Reads_project_keys_however_they_are_typed() =>
        JiraConnection.ParseProjects("shop, BILL-;shop  ops\n9x").Should().Equal("SHOP", "BILL", "OPS");

    [Test]
    public async Task Connecting_checks_the_token_then_keeps_it_only_in_the_secure_store()
    {
        var (service, settings, secrets, handler) = Make(Myself);

        var result = await service.ConnectJiraAsync("example", "ana@example.com", " secret-token ", "shop", CancellationToken.None);

        result.Should().Be(new ConnectionResult(true, "Connected as Ana Ruiz."));
        handler.Requests.Single().RequestUri!.ToString().Should().Be("https://example.atlassian.net/rest/api/3/myself");
        handler.Requests.Single().Headers.Authorization!.Parameter.Should().Be(
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("ana@example.com:secret-token")));
        var connection = (await service.GetJiraAsync(CancellationToken.None))!;
        connection.AccountName.Should().Be("Ana Ruiz");
        connection.Projects.Should().Equal("SHOP");
        (await secrets.ReadAsync(connection.SecretName, CancellationToken.None)).Should().Be("secret-token");
        System.Text.Json.JsonSerializer.Serialize(await settings.LoadAsync(ConnectionSettings.Section, new ConnectionSettings(), CancellationToken.None))
            .Should().NotContain("secret-token");
    }

    [Test]
    public async Task A_token_Jira_refuses_is_not_kept()
    {
        var (service, _, secrets, _) = Make(Myself, HttpStatusCode.Unauthorized);

        var result = await service.ConnectJiraAsync("example", "ana@example.com", "wrong", "", CancellationToken.None);

        result.Should().Be(new ConnectionResult(false, "Jira did not accept the email and API token."));
        (await service.GetJiraAsync(CancellationToken.None)).Should().BeNull();
        (await secrets.ReadAsync("jira:example.atlassian.net:ana@example.com", CancellationToken.None)).Should().BeNull();
    }

    [TestCase("", "ana@example.com", "t", "Enter your Jira site")]
    [TestCase("example", "", "t", "Enter the email")]
    [TestCase("example", "ana@example.com", "", "Paste an API token")]
    public async Task Says_what_is_missing(string site, string email, string token, string message)
    {
        var (service, _, _, handler) = Make(Myself);

        var result = await service.ConnectJiraAsync(site, email, token, "", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().StartWith(message);
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task Testing_signs_in_with_the_stored_token()
    {
        var (service, _, _, handler) = Make(Myself);
        await service.ConnectJiraAsync("example", "ana@example.com", "secret-token", "", CancellationToken.None);

        var result = await service.TestJiraAsync(CancellationToken.None);

        result.Should().Be(new ConnectionResult(true, "Jira works: signed in as Ana Ruiz."));
        handler.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task Disconnecting_removes_the_token_and_the_connection()
    {
        var (service, _, secrets, _) = Make(Myself);
        await service.ConnectJiraAsync("example", "ana@example.com", "secret-token", "", CancellationToken.None);
        var name = (await service.GetJiraAsync(CancellationToken.None))!.SecretName;
        var changes = 0;
        service.Changed += (_, _) => changes++;

        await service.DisconnectJiraAsync(CancellationToken.None);

        (await service.GetJiraAsync(CancellationToken.None)).Should().BeNull();
        (await secrets.ReadAsync(name, CancellationToken.None)).Should().BeNull();
        (await service.TestJiraAsync(CancellationToken.None)).Message.Should().Be("Jira is not connected.");
        changes.Should().Be(1);
    }

    [Test]
    public async Task Without_a_secure_store_nothing_can_be_connected()
    {
        var service = new ConnectionService(new InMemorySettingsStore(), new UnavailableSecretStore(),
            new JiraClient(new HttpClient(new FakeHandler(Myself))));

        var result = await service.ConnectJiraAsync("example", "ana@example.com", "t", "", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("no secure store");
    }

    [Test]
    public void The_keychain_command_quotes_the_secret()
    {
        MacKeychainStore.Quote("a \"b\" \\c").Should().Be("\"a \\\"b\\\" \\\\c\"");
    }

    [Test]
    public async Task Windows_credential_manager_keeps_and_removes_a_secret()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows only.");
        }

        var store = new WindowsCredentialStore();
        var name = "test-" + Guid.NewGuid();
        try
        {
            await store.WriteAsync(name, "not-a-real-token", CancellationToken.None);
            (await store.ReadAsync(name, CancellationToken.None)).Should().Be("not-a-real-token");
        }
        finally
        {
            await store.DeleteAsync(name, CancellationToken.None);
        }

        (await store.ReadAsync(name, CancellationToken.None)).Should().BeNull();
    }

    private static (ConnectionService, InMemorySettingsStore, InMemorySecretStore, FakeHandler) Make(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var settings = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var handler = new FakeHandler(body, status);
        return (new ConnectionService(settings, secrets, new JiraClient(new HttpClient(handler))), settings, secrets, handler);
    }
}

/// <summary>Answers every request with recorded JSON, and remembers the requests. Never touches the network.</summary>
internal sealed class FakeHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, (HttpStatusCode, string)>? _route;

    public FakeHandler(Func<HttpRequestMessage, (HttpStatusCode, string)> route) : this("", HttpStatusCode.OK) => _route = route;

    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string> Bodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        var (code, text) = _route?.Invoke(request) ?? (status, body);
        return new HttpResponseMessage(code) { Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json") };
    }
}
