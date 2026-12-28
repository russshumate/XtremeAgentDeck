namespace XtremeAgentDeck.Tests;

/// <summary>The Shelf: long-running sessions off the board, without archiving them.</summary>
public class ShelfTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string id, SessionStatus status = SessionStatus.Working, int minutesAgo = 5) =>
        new(id, $"Session {id}", "deck", "main", "Claude Code", status, "", Now.AddMinutes(-minutesAgo));

    [Test]
    public void A_shelved_session_stays_off_the_board_through_new_activity()
    {
        var shelf = SessionShelf.Shelve(SessionShelf.Empty, "watcher", Now.AddDays(-3));
        var later = Card("watcher", minutesAgo: 0);

        SessionShelf.OffShelf([later, Card("other")], shelf).Select(c => c.Id).Should().Equal("other");
        SessionArchive.Mark([later], SessionArchive.Archive(SessionArchive.Empty, "watcher", Now.AddDays(-3)))
            .Single().IsArchived.Should().BeFalse("an archived one comes back when it does something; a shelved one doesn't");
    }

    [Test]
    public void The_shelf_lists_the_ones_that_need_you_first_and_says_so_on_its_button()
    {
        var shelf = SessionShelf.Empty;
        foreach (var id in new[] { "a", "b", "c" })
        {
            shelf = SessionShelf.Shelve(shelf, id, Now);
        }

        var on = SessionShelf.OnShelf([Card("a", minutesAgo: 1), Card("b", SessionStatus.NeedsYou, 60), Card("c", minutesAgo: 30), Card("d")], shelf);

        on.Select(c => c.Id).Should().Equal("b", "a", "c");
        SessionShelf.ButtonText(on).Should().Be("Shelf (3 · 1 needs you)");
        SessionShelf.ButtonText([]).Should().Be("Shelf (0)");
    }

    [Test]
    public void One_click_puts_it_back()
    {
        var shelf = SessionShelf.Shelve(SessionShelf.Empty, "watcher", Now);

        SessionShelf.OffShelf([Card("watcher")], SessionShelf.PutBack(shelf, "watcher")).Should().ContainSingle();
    }

    [Test]
    public async Task The_shelf_is_remembered_after_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), "agentdeck-shelf-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await new JsonFileShelfStore(path).SaveAsync(SessionShelf.Shelve(SessionShelf.Empty, "watcher", Now), CancellationToken.None);

            var read = await new JsonFileShelfStore(path).LoadAsync(CancellationToken.None);

            read.Should().ContainKey("WATCHER", "ids are matched without case");
            read["watcher"].Should().Be(Now);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Sessions_long_gone_are_forgotten()
    {
        var shelf = SessionShelf.Shelve(SessionShelf.Shelve(SessionShelf.Empty, "gone", Now.AddDays(-200)), "here", Now.AddDays(-200));

        SessionShelf.Prune(shelf, [Card("here")], Now).Keys.Should().Equal("here");
    }
}
