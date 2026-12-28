using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The host's log of every remote action.</summary>
public class AuditLogTests
{
    private static readonly DeviceRef Phone = new("p1", "Ana's phone");

    [Test]
    public async Task Every_command_is_logged_with_device_session_and_time()
    {
        var time = new ManualTime();
        var audit = new InMemoryAuditLog();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), audit: audit, time: time);
        engine.Publish([Card("s1")]);

        await engine.ExecuteAsync(Phone, new ReplyCommand("s1", "Use Postgres"), CancellationToken.None);
        await engine.ExecuteAsync(Phone, new StartCommand("/code/shop", "Show delivery dates"), CancellationToken.None);

        audit.Entries.Should().HaveCount(2);
        var reply = audit.Entries[0];
        reply.DeviceName.Should().Be("Ana's phone");
        reply.Action.Should().Be("Replied");
        reply.SessionId.Should().Be("s1");
        reply.SessionTitle.Should().Be("Task s1");
        reply.Detail.Should().Be("Use Postgres");
        reply.Succeeded.Should().BeFalse("no agent control was given, so the reply couldn't be delivered");
        reply.At.Should().Be(time.GetUtcNow());
        audit.Entries[1].Line.Should().Be("Ana's phone: Started a session · \u201CShow delivery dates in /code/shop\u201D");
    }

    [Test]
    public async Task A_command_for_a_missing_session_is_logged_as_failed()
    {
        var audit = new InMemoryAuditLog();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), audit: audit);

        await engine.ExecuteAsync(Phone, new InterruptCommand("gone"), CancellationToken.None);

        audit.Entries.Single().Succeeded.Should().BeFalse();
        audit.Entries.Single().Line.Should().EndWith("(failed)");
    }

    [Test]
    public async Task The_log_holds_no_secrets()
    {
        var audit = new InMemoryAuditLog();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), audit: audit);
        engine.Publish([Card("s1")]);

        await engine.ExecuteAsync(Phone, new ReplyCommand("s1", "the key is " + SampleSecrets.GitHubToken), CancellationToken.None);

        audit.Entries.Single().Detail.Should().Be("the key is [hidden: API key]");
    }

    [Test]
    public async Task Pairing_and_removing_a_device_are_logged()
    {
        var audit = new InMemoryAuditLog();
        await using var server = await PairingTests.StartHost(new HostEngine(new ListSource(), new FakeStarter(), audit: audit));

        var (host, _) = await PairingTests.Pair(server, "Laptop");
        await server.RevokeAsync(host.DeviceId, CancellationToken.None);

        audit.Entries.Select(e => (e.DeviceName, e.Action)).Should().Equal(("Laptop", "Paired"), ("Laptop", "Removed from the host"));
    }

    [Test]
    public async Task The_log_file_is_appended_to_and_read_back_newest_first()
    {
        var path = Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl");
        try
        {
            var log = new JsonLinesAuditLog(path);
            await log.AppendAsync(new AuditEntry(Now, "p1", "Phone", "Replied", "s1", "Task", "yes"), CancellationToken.None);
            await log.AppendAsync(new AuditEntry(Now.AddMinutes(1), "p1", "Phone", "Interrupted", "s1", "Task"), CancellationToken.None);
            await File.AppendAllTextAsync(path, "{\"at\":\"torn");

            var recent = await new JsonLinesAuditLog(path).RecentAsync(10, CancellationToken.None);

            recent.Select(e => e.Action).Should().Equal("Interrupted", "Replied");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task A_full_log_file_is_moved_aside()
    {
        var path = Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl");
        try
        {
            var log = new JsonLinesAuditLog(path, maxBytes: 200);
            for (var i = 0; i < 5; i++)
            {
                await log.AppendAsync(new AuditEntry(Now, "p1", "Phone", $"Action {i}"), CancellationToken.None);
            }

            File.Exists(path + ".1").Should().BeTrue();
            (await log.RecentAsync(1, CancellationToken.None)).Single().Action.Should().Be("Action 4");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".1");
        }
    }
}
