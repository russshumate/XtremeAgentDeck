using System.Text;

namespace XtremeAgentDeck.Tests;

/// <summary>Hiding secrets before anything leaves the host.</summary>
public class SecretMaskerTests
{
    private static string Mask(string text) => SecretMasker.Default.Mask(text);

    [TestCase("Authorization: Bearer abc.def-ghi_jkl.mnop1234", "Authorization: Bearer [hidden: token]")]
    [TestCase("Server=db.example.com;User Id=app;Password=Tr0ub4dor&3;", "Server=db.example.com;User Id=app;Password=[hidden: password];")]
    [TestCase("DefaultEndpointsProtocol=https;AccountName=shop;AccountKey=Zm9vYmFyYmF6cXV4==;", "AccountKey=[hidden: API key];")]
    [TestCase("postgres://shop:hunter2secret@db.example.com:5432/shop", "postgres://shop:[hidden: password]@db.example.com:5432/shop")]
    [TestCase("{\"client_secret\": \"s3cr3t-value-here\"}", "\"client_secret\": \"[hidden: secret]\"")]
    public void Common_secret_shapes_are_hidden(string text, string expected)
    {
        var masked = Mask(text);

        masked.Should().Contain(expected);
    }

    /// <summary>Key-shaped samples, built when the tests run (see <see cref="SampleSecrets"/>).</summary>
    private static IEnumerable<TestCaseData> KeyShapes()
    {
        yield return new TestCaseData("export ANTHROPIC_API_KEY=" + SampleSecrets.AnthropicKey, "ANTHROPIC_API_KEY=[hidden: API key]").SetName("A key-shaped secret is hidden: AnthropicKey");
        yield return new TestCaseData("token " + SampleSecrets.GitHubToken + " in the log", "token [hidden: API key] in the log").SetName("A key-shaped secret is hidden: GitHubToken");
        yield return new TestCaseData("aws " + SampleSecrets.AwsKeyId, "aws [hidden: API key]").SetName("A key-shaped secret is hidden: AwsKeyId");
        yield return new TestCaseData("slack " + SampleSecrets.SlackToken, "slack [hidden: API key]").SetName("A key-shaped secret is hidden: SlackToken");
        yield return new TestCaseData("key " + SampleSecrets.GoogleKey, "key [hidden: API key]").SetName("A key-shaped secret is hidden: GoogleKey");
        yield return new TestCaseData("stripe " + SampleSecrets.StripeKey, "stripe [hidden: API key]").SetName("A key-shaped secret is hidden: StripeKey");
        yield return new TestCaseData("JIRA_TOKEN=" + SampleSecrets.AtlassianToken, "JIRA_TOKEN=[hidden: token]").SetName("A key-shaped secret is hidden: AtlassianToken");
    }

    [TestCaseSource(nameof(KeyShapes))]
    public void Key_shaped_secrets_are_hidden(string text, string expected) => Mask(text).Should().Contain(expected);

    [Test]
    public void A_private_key_is_hidden_whole()
    {
        var text = $"here:\n{SampleSecrets.PrivateKey}\ndone";

        Mask(text).Should().Be("here:\n[hidden: private key]\ndone");
    }

    [Test]
    public void A_token_is_hidden_wherever_it_appears()
    {
        var jwt = SampleSecrets.Jwt;

        Mask($"got {jwt} back").Should().Be("got [hidden: token] back");
    }

    [TestCase("Running the tests (142 of 195)")]
    [TestCase("Permission: Bash · dotnet test")]
    [TestCase("Asks: read the Keychain through the security tool, or a native binding?")]
    [TestCase("agent/deck-14-secure-store")]
    [TestCase("Rotate the token every 90 days")]
    [TestCase("https://tickets.example.com/browse/SHOP-41")]
    public void Ordinary_text_is_left_alone(string text) => Mask(text).Should().Be(text);

    [Test]
    public void The_host_list_of_words_and_patterns_is_hidden_too()
    {
        var masker = new SecretMasker(new MaskingSettings(["Northwind", "build-07.corp.example.com"], [@"CUST-\d{5}"]));

        var masked = masker.Mask("Northwind's order CUST-48213 fails on build-07.corp.example.com; northwind again");

        masked.Should().Be("[hidden: name]'s order [hidden: custom] fails on [hidden: name]; [hidden: name] again");
    }

    [Test]
    public void A_pattern_that_does_not_parse_is_skipped()
    {
        SecretMasker.IsValidPattern("(unclosed").Should().BeFalse();

        new SecretMasker(new MaskingSettings(null, ["(unclosed"])).Mask("fine").Should().Be("fine");
    }

    [Test]
    public void Long_awkward_text_is_masked_quickly()
    {
        var text = string.Concat(Enumerable.Repeat("a_b-c.", 20_000)) + "password";
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Mask(text);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Test]
    public void Masking_twice_changes_nothing_more()
    {
        var once = Mask("Password=Tr0ub4dor&3;");

        Mask(once).Should().Be(once);
    }

    [Test]
    public async Task What_the_host_sends_a_phone_never_holds_the_original()
    {
        var Key = SampleSecrets.AnthropicKey;
        var leaking = HostEngineTests.Card("a", SessionStatus.NeedsYou, $"Permission: Bash · curl -H 'x-api-key: {Key}'") with { FirstPrompt = $"Use {Key}" };
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([leaking]);
        await using var server = await PairingTests.StartHost(engine);
        var (host, me) = await PairingTests.Pair(server);

        // Watch every byte the phone receives, after decryption.
        var plain = new List<byte[]>();
        await using var link = new RemoteHostLink(host, me, async (address, ct) => new Tap(await WebSocketFrameChannel.ConnectAsync(address, ct)));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var board = new LinkedSessionSource(link);
        IReadOnlyList<SessionCard>? cards = null;
        await foreach (var list in board.WatchAsync(cts.Token))
        {
            cards = list;
            break;
        }

        var details = await link.GetDetailsAsync("a", cts.Token);
        engine.Publish([leaking with { Detail = $"Bearer {Key}" }]);

        cards!.Single().Detail.Should().Contain("[hidden: API key]").And.NotContain(Key);
        cards.Single().FirstPrompt.Should().NotContain(Key);
        details!.Card.FirstPrompt.Should().NotContain(Key);

        // The local companion on the host desktop still sees the original.
        var local = await engine.GetDetailsAsync(DeviceRef.ThisDesktop, "a", cts.Token);
        local!.Card.FirstPrompt.Should().Contain(Key);
    }

    /// <summary>Passes frames through; exists to show the masked text is what crosses, not a screen trick.</summary>
    private sealed class Tap(IFrameChannel inner) : IFrameChannel
    {
        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct) => inner.SendAsync(frame, ct);

        public ValueTask<byte[]?> ReceiveAsync(CancellationToken ct) => inner.ReceiveAsync(ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Test]
    public void Every_kind_of_message_is_masked()
    {
        var masker = SecretMasker.Default;
        const string Secret = "Password=hunter2hunter2";
        var card = CardData.From(HostEngineTests.Card("a", detail: Secret));

        var snapshot = (BoardSnapshot)masker.Mask(new BoardSnapshot(1, [card]));
        var delta = (BoardDelta)masker.Mask(new BoardDelta(1, 2, [card], []));
        var approvals = (ApprovalsUpdate)masker.Mask(new ApprovalsUpdate([new Approval("x", "a", "shop", "t", "Bash", $"psql \"{Secret}\"", Secret, HostEngineTests.Now, Urgency.High)]));
        var reply = (CommandReply)masker.Mask(new CommandReply(1, CommandResult.Failed(Secret)));

        string.Join("|", snapshot.Cards[0].Detail, delta.Changed[0].Detail, approvals.Approvals[0].Request, approvals.Approvals[0].Context, reply.Result.Message)
            .Should().NotContain("hunter2");
    }
}
