using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>Outlook as a feed source: Microsoft's device code sign-in and Graph, against recorded answers. No live calls.</summary>
public class OutlookTests
{
    private const string ClientId = "11111111-2222-3333-4444-555555555555";

    private static string Recorded(string name) =>
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Recorded", name));

    // Made-up token values, built at runtime so nothing in the source looks like a real one.
    private static readonly string Access = string.Join("-", "fake", "access");
    private static readonly string Refresh = string.Join("-", "fake", "refresh");

    private sealed class Microsoft
    {
        public int Polls { get; set; }
        public int PendingPolls { get; init; } = 1;
        public List<string> Forms { get; } = [];
        public List<string> GraphUrls { get; } = [];

        public FakeHandler Handler => new(request =>
        {
            var url = request.RequestUri!.ToString();
            if (request.RequestUri.Host == "login.microsoftonline.com")
            {
                var form = request.Content!.ReadAsStringAsync().Result;
                Forms.Add(form);
                if (url.EndsWith("/devicecode"))
                {
                    return (HttpStatusCode.OK, """{ "user_code": "ABCD-EFGH", "verification_uri": "https://microsoft.com/devicelogin", "device_code": "dc-1", "interval": 0, "expires_in": 900 }""");
                }

                if (form.Contains("device_code") && Polls++ < PendingPolls)
                {
                    return (HttpStatusCode.BadRequest, """{ "error": "authorization_pending", "error_description": "AADSTS70016: pending" }""");
                }

                return (HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = Access, refresh_token = Refresh, expires_in = 3600 }));
            }

            GraphUrls.Add(url);
            if (url.Contains("/me?"))
            {
                return (HttpStatusCode.OK, """{ "mail": "ana@example.com", "userPrincipalName": "ana@example.com" }""");
            }

            return url.Contains("flagStatus") ? (HttpStatusCode.OK, Recorded("graph-flagged.json")) : (HttpStatusCode.OK, Recorded("graph-inbox.json"));
        });
    }

    private static (OutlookConnection Connection, InMemorySecretStore Secrets, GraphMailClient Graph, Microsoft Fake) Make(int pendingPolls = 1)
    {
        var fake = new Microsoft { PendingPolls = pendingPolls };
        var handler = fake.Handler;
        var secrets = new InMemorySecretStore();
        var graph = new GraphMailClient(new HttpClient(handler));
        var connection = new OutlookConnection(new InMemorySettingsStore(), secrets, new MicrosoftSignIn(new HttpClient(handler)), graph);
        return (connection, secrets, graph, fake);
    }

    [Test]
    public async Task Signs_in_with_a_device_code_and_keeps_only_the_refresh_token_in_the_secure_store()
    {
        var (connection, secrets, _, fake) = Make(pendingPolls: 2);

        var (prompt, message) = await connection.StartSignInAsync(ClientId, "", CancellationToken.None);
        message.Should().Be("Open https://microsoft.com/devicelogin and enter the code ABCD-EFGH.");
        var result = await connection.FinishSignInAsync(prompt!, CancellationToken.None);

        result.Should().Be(new ConnectionResult(true, "Signed in as ana@example.com."));
        fake.Polls.Should().Be(3, "it kept asking while the sign-in was pending");
        var saved = await connection.LoadAsync(CancellationToken.None);
        saved.Account.Should().Be("ana@example.com");
        saved.Tenant.Should().Be("common");
        (await secrets.ReadAsync(saved.SecretName, CancellationToken.None)).Should().Be(Refresh);
        fake.Forms[0].Should().Contain("scope=offline_access+User.Read+Mail.Read");
    }

    [TestCase("")]
    [TestCase("not-a-guid")]
    public async Task Refuses_an_application_id_that_isnt_one(string clientId)
    {
        var (connection, _, _, fake) = Make();

        var (prompt, message) = await connection.StartSignInAsync(clientId, "common", CancellationToken.None);

        prompt.Should().BeNull();
        message.Should().StartWith("Enter the application (client) ID");
        fake.Forms.Should().BeEmpty();
    }

    [Test]
    public async Task Not_signed_in_fetches_nothing()
    {
        var (connection, _, graph, fake) = Make();

        var fetch = await new OutlookFeedSource(connection, graph).FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Should().Be(FeedFetch.NotConnected);
        fake.GraphUrls.Should().BeEmpty();
    }

    [Test]
    public async Task Shows_only_mail_that_needs_you()
    {
        var (connection, _, graph, fake) = Make(pendingPolls: 0);
        var (prompt, _) = await connection.StartSignInAsync(ClientId, "organizations", CancellationToken.None);
        await connection.FinishSignInAsync(prompt!, CancellationToken.None);
        await connection.SaveRulesAsync("@client.example", "urgent", CancellationToken.None);

        var fetch = await new OutlookFeedSource(connection, graph).FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Problem.Should().BeNull();
        fetch.Items.Select(i => (i.Title, i.Reason)).Should().BeEquivalentTo(new[]
        {
            ("Invoice 42", "Flagged"),
            ("Can you review the contract?", "Matches a rule"),
            ("URGENT: build is red", "Matches a rule"),
        });
        var contract = fetch.Items.Single(i => i.Title.StartsWith("Can you"));
        contract.Who.Should().Be("Kim Tan");
        contract.Key.Should().BeEmpty();
        contract.IsMine.Should().BeTrue();
        contract.Body.Should().Be("Please look at section 4 before Friday.");
        contract.Status.Should().Be("Unread");
        contract.Link!.Host.Should().Be("outlook.office365.com");
        fake.GraphUrls.Should().Contain(u => u.Contains("mailFolders/inbox/messages") && u.Contains("receivedDateTime ge "));
        fake.Forms.Should().Contain(f => f.Contains("grant_type=urn"));
    }

    [Test]
    public void Unread_mail_addressed_to_you_needs_you_but_mail_only_to_a_list_does_not()
    {
        var settings = new OutlookSettings(ClientId) { Account = "ana@example.com" };
        var mail = GraphMailClient.ReadMessages(JsonDocument.Parse(Recorded("graph-inbox.json")).RootElement);

        OutlookFeedSource.ReasonFor(mail.Single(m => m.Id == "AAMk1"), settings).Should().Be("To you");
        OutlookFeedSource.ReasonFor(mail.Single(m => m.Id == "AAMk2"), settings).Should().BeNull("it went to a list");
        OutlookFeedSource.ReasonFor(mail.Single(m => m.Id == "AAMk4"), settings).Should().BeNull("it was read already");
    }

    [Test]
    public async Task A_new_access_token_comes_from_the_stored_refresh_token()
    {
        var (connection, _, _, fake) = Make(pendingPolls: 0);
        var store = new InMemorySettingsStore();
        var secrets = new InMemorySecretStore();
        var saved = new OutlookSettings(ClientId) { Account = "ana@example.com" };
        await store.SaveAsync(OutlookSettings.Section, saved, CancellationToken.None);
        await secrets.WriteAsync(saved.SecretName, "old-" + Refresh, CancellationToken.None);
        var handler = fake.Handler;
        var later = new OutlookConnection(store, secrets, new MicrosoftSignIn(new HttpClient(handler)), new GraphMailClient(new HttpClient(handler)));

        var access = await later.GetAccessAsync(CancellationToken.None);

        access!.Value.AccessToken.Should().Be(Access);
        fake.Forms.Last().Should().Contain("grant_type=refresh_token");
        (await secrets.ReadAsync(saved.SecretName, CancellationToken.None)).Should().Be(Refresh, "a new refresh token replaces the old one");
    }

    [Test]
    public async Task Signing_out_removes_the_sign_in()
    {
        var (connection, secrets, _, _) = Make(pendingPolls: 0);
        var (prompt, _) = await connection.StartSignInAsync(ClientId, "", CancellationToken.None);
        await connection.FinishSignInAsync(prompt!, CancellationToken.None);
        var name = (await connection.LoadAsync(CancellationToken.None)).SecretName;

        await connection.DisconnectAsync(CancellationToken.None);

        (await secrets.ReadAsync(name, CancellationToken.None)).Should().BeNull();
        (await connection.GetAccessAsync(CancellationToken.None)).Should().BeNull();
    }

    [Test]
    public void A_mail_link_is_named_email_on_the_card() =>
        WorkLink.NameOf(new Uri("https://outlook.office365.com/owa/?ItemID=AAMk1")).Should().Be("Email");

    [Test]
    public void Mail_shows_in_a_scope_when_it_names_the_scope()
    {
        var query = new FeedQuery(new BoardScope("Storefront", [], ["SHOP-"]));
        FeedItem Mail(string subject) => new("outlook:1", "Outlook", "", subject, "Kim", DateTimeOffset.Now, "To you");

        query.Includes(Mail("Storefront launch date")).Should().BeTrue();
        query.Includes(Mail("About SHOP-12")).Should().BeTrue();
        query.Includes(Mail("Lunch menu")).Should().BeFalse();
    }

    [Test]
    public async Task The_sample_mail_needs_you()
    {
        var fetch = await new SampleMailSource(new FeedHubTests.SettableTime(DateTimeOffset.Now)).FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Items.Should().HaveCount(2).And.OnlyContain(i => i.IsMine && i.Url.StartsWith(SampleMailSource.MailSite) && i.Key.Length == 0);
    }
}
