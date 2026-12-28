namespace XtremeAgentDeck.Tests;

/// <summary>Taking finished sessions off the board, and putting them back.</summary>
public class ArchiveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string id, int minutesAgo, SessionStatus status = SessionStatus.ReadyToArchive) =>
        new(id, "Task", "shop", "feat/x", "Claude Code", status, "", Now.AddMinutes(-minutesAgo));

    [Test]
    public void Archived_cards_leave_the_board_until_shown()
    {
        var archive = SessionArchive.Archive(SessionArchive.Empty, "a", Now);
        var marked = SessionArchive.Mark([Card("a", 30), Card("b", 30)], archive);

        marked.Single(c => c.Id == "a").IsArchived.Should().BeTrue();
        marked.Single(c => c.Id == "b").IsArchived.Should().BeFalse();
        SessionArchive.Visible(marked, showArchived: false).Select(c => c.Id).Should().Equal("b");
        SessionArchive.Visible(marked, showArchived: true).Should().HaveCount(2);
    }

    [Test]
    public void A_session_that_does_something_new_comes_back()
    {
        var archive = SessionArchive.Archive(SessionArchive.Empty, "a", Now.AddMinutes(-20));

        SessionArchive.IsArchived(Card("a", 30), archive).Should().BeTrue();
        SessionArchive.IsArchived(Card("a", 5), archive).Should().BeFalse("it was active after it was archived");
    }

    [Test]
    public void Restoring_puts_it_back_and_old_entries_are_forgotten()
    {
        var archive = SessionArchive.Archive(SessionArchive.Empty, "a", Now);
        SessionArchive.Restore(archive, "a").Should().BeEmpty();

        var old = SessionArchive.Archive(archive, "old", Now.AddDays(-100));
        SessionArchive.Prune(old, Now).Keys.Should().Equal("a");
    }

    [Test]
    public void Only_sessions_not_at_work_can_be_archived()
    {
        SessionDetails.FromCard(Card("a", 1, SessionStatus.Working)).CanArchive.Should().BeFalse();
        SessionDetails.FromCard(Card("a", 1, SessionStatus.ReadyToReview)).CanArchive.Should().BeTrue();
        var archived = SessionDetails.FromCard(Card("a", 1) with { IsArchived = true });
        archived.CanArchive.Should().BeFalse();
        archived.CanRestore.Should().BeTrue();
    }

    [Test]
    public async Task The_store_keeps_the_archive_in_its_own_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), "agentdeck-archive-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonFileArchiveStore(Path.Combine(folder, "archive.json"));
            (await store.LoadAsync(CancellationToken.None)).Should().BeEmpty("nothing is saved yet");

            await store.SaveAsync(SessionArchive.Archive(SessionArchive.Empty, "a", Now), CancellationToken.None);
            var loaded = await new JsonFileArchiveStore(store.Path).LoadAsync(CancellationToken.None);

            loaded.Should().ContainKey("A", "ids are matched without case");
            loaded["a"].Should().Be(Now);
            Directory.GetFiles(folder).Should().Equal(store.Path);

            await File.WriteAllTextAsync(store.Path, "{ not json");
            (await store.LoadAsync(CancellationToken.None)).Should().BeEmpty("a damaged file shows everything");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
