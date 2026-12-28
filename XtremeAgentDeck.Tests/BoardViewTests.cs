using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace XtremeAgentDeck.Tests;

/// <summary>Applying board updates to the objects already on screen, touching only what changed.</summary>
public class BoardViewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(
        string id, string project = "shop", SessionStatus status = SessionStatus.Working, int minutesAgo = 5, string detail = "") =>
        new(id, $"Task {id}", project, $"feat/{id}", "Claude Code", status, detail, Now.AddMinutes(-minutesAgo));

    private static BoardView Applied(params SessionCard[] cards)
    {
        var board = new BoardView();
        board.Apply(BoardBuilder.BuildLanes(cards, Now));
        return board;
    }

    private static List<NotifyCollectionChangedAction> Record(INotifyCollectionChanged list)
    {
        var events = new List<NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => events.Add(e.Action);
        return events;
    }

    private static CardView CardIn(BoardView board, string id) =>
        board.Lanes.SelectMany(l => l.Columns).SelectMany(c => c.Cards).Single(c => c.Id == id);

    [Test]
    public void The_same_board_again_changes_nothing()
    {
        SessionCard[] cards = [Card("a"), Card("b", status: SessionStatus.NeedsYou), Card("c", project: "docs")];
        var board = Applied(cards);
        var lane = board.Lanes[0];
        var card = CardIn(board, "a");

        var laneEvents = Record(board.Lanes);
        var cardEvents = Record(lane.Columns.Single(c => c.Status == SessionStatus.Working).Cards);
        var propertyChanges = 0;
        card.PropertyChanged += (_, _) => propertyChanges++;

        board.Apply(BoardBuilder.BuildLanes(cards, Now));

        laneEvents.Should().BeEmpty();
        cardEvents.Should().BeEmpty();
        propertyChanges.Should().Be(0);
        board.Lanes[0].Should().BeSameAs(lane);
        CardIn(board, "a").Should().BeSameAs(card);
    }

    [Test]
    public void A_changed_card_updates_in_place()
    {
        var board = Applied(Card("a", detail: "Reading files"), Card("b"));
        var card = CardIn(board, "a");
        var column = board.Lanes[0].Columns.Single(c => c.Status == SessionStatus.Working);
        var events = Record(column.Cards);
        var changed = new List<string?>();
        card.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        board.Apply(BoardBuilder.BuildLanes([Card("a", detail: "Running the tests"), Card("b")], Now));

        CardIn(board, "a").Should().BeSameAs(card);
        card.Detail.Should().Be("Running the tests");
        changed.Should().ContainSingle().Which.Should().BeEmpty("one notice refreshes every binding on the card");
        events.Should().BeEmpty("the card kept its place, so its container stays");
    }

    [Test]
    public void Only_the_card_that_changes_place_moves()
    {
        // Working shows the most recent first: a, b, c.
        var board = Applied(Card("a", minutesAgo: 1), Card("b", minutesAgo: 2), Card("c", minutesAgo: 3));
        var column = board.Lanes[0].Columns.Single(c => c.Status == SessionStatus.Working);
        var b = CardIn(board, "b");
        var events = Record(column.Cards);

        // c becomes the most recent.
        board.Apply(BoardBuilder.BuildLanes([Card("a", minutesAgo: 1), Card("b", minutesAgo: 2), Card("c", minutesAgo: 0)], Now));

        column.Cards.Select(c => c.Id).Should().Equal("c", "a", "b");
        events.Should().Equal(NotifyCollectionChangedAction.Move);
        CardIn(board, "b").Should().BeSameAs(b);
    }

    [Test]
    public void A_card_that_changes_column_keeps_its_object_and_leaves_the_rest_alone()
    {
        var board = Applied(Card("a"), Card("b"), Card("c", status: SessionStatus.ReadyToArchive, minutesAgo: 60));
        var lane = board.Lanes[0];
        var working = lane.Columns.Single(c => c.Status == SessionStatus.Working);
        var needsYou = lane.Columns.Single(c => c.Status == SessionStatus.NeedsYou);
        var done = lane.Columns.Single(c => c.Status == SessionStatus.ReadyToArchive);
        var a = CardIn(board, "a");
        var b = CardIn(board, "b");
        var doneEvents = Record(done.Cards);

        board.Apply(BoardBuilder.BuildLanes(
            [Card("a", status: SessionStatus.NeedsYou), Card("b"), Card("c", status: SessionStatus.ReadyToArchive, minutesAgo: 60)], Now));

        working.Cards.Should().ContainSingle().Which.Should().BeSameAs(b);
        needsYou.Cards.Should().ContainSingle().Which.Should().BeSameAs(a);
        a.Status.Should().Be(SessionStatus.NeedsYou);
        doneEvents.Should().BeEmpty();
        lane.Columns.Should().HaveCount(5);
    }

    [Test]
    public void Column_counts_and_the_stacked_columns_follow_the_cards()
    {
        var board = Applied(Card("a"));
        var lane = board.Lanes[0];
        var working = lane.Columns.Single(c => c.Status == SessionStatus.Working);
        var counts = new List<string?>();
        working.PropertyChanged += (_, e) => counts.Add(e.PropertyName);
        lane.NonEmptyColumns.Should().Equal(working);

        board.Apply(BoardBuilder.BuildLanes([Card("a"), Card("b", status: SessionStatus.ReadyToArchive)], Now));

        working.Count.Should().Be(1);
        counts.Should().BeEmpty();
        lane.NonEmptyColumns.Select(c => c.Status).Should().Equal(SessionStatus.Working, SessionStatus.ReadyToArchive);
        lane.NonEmptyColumns[0].Should().BeSameAs(working);
        lane.CountsText.Should().Be("2 sessions");

        board.Apply(BoardBuilder.BuildLanes([Card("b", status: SessionStatus.ReadyToArchive)], Now));

        working.IsEmpty.Should().BeTrue();
        counts.Should().Contain(nameof(ColumnView.Count));
        lane.NonEmptyColumns.Select(c => c.Status).Should().Equal(SessionStatus.ReadyToArchive);
    }

    [Test]
    public void Lanes_come_and_go_and_reorder_without_touching_the_others()
    {
        var board = Applied(Card("a", project: "shop", minutesAgo: 1), Card("b", project: "docs", minutesAgo: 2));
        var shop = board.Lanes.Single(l => l.Project == "shop");
        var docs = board.Lanes.Single(l => l.Project == "docs");
        var shopCard = CardIn(board, "a");

        // docs gets a session that needs you, so its lane moves to the top; a new lane arrives.
        board.Apply(BoardBuilder.BuildLanes(
            [Card("a", project: "shop", minutesAgo: 1), Card("b", project: "docs", status: SessionStatus.NeedsYou, minutesAgo: 2),
             Card("c", project: "api", minutesAgo: 30)], Now));

        board.Lanes.Select(l => l.Project).Should().Equal("docs", "shop", "api");
        board.Lanes[0].Should().BeSameAs(docs);
        board.Lanes[1].Should().BeSameAs(shop);
        CardIn(board, "a").Should().BeSameAs(shopCard);
        docs.CountsText.Should().Be("1 session · 1 needs you");

        board.Apply(BoardBuilder.BuildLanes([Card("a", project: "shop", minutesAgo: 1)], Now));

        board.Lanes.Should().ContainSingle().Which.Should().BeSameAs(shop);
    }

    [Test]
    public void Folding_a_lane_announces_only_its_fold_state()
    {
        var board = Applied(Card("a"));
        var lane = board.Lanes[0];
        var changed = new List<string?>();
        lane.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        board.Apply(BoardBuilder.BuildLanes([Card("a")], Now, new HashSet<string> { "shop" }));

        lane.IsFolded.Should().BeTrue();
        lane.IsOpen.Should().BeFalse();
        changed.Should().BeEquivalentTo([nameof(LaneView.IsFolded), nameof(LaneView.IsOpen), nameof(LaneView.FoldGlyph)]);
    }

    [Test]
    public void A_session_that_leaves_and_returns_gets_a_fresh_card()
    {
        var board = Applied(Card("a"), Card("b"));
        var a = CardIn(board, "a");

        board.Apply(BoardBuilder.BuildLanes([Card("b")], Now));
        board.Apply(BoardBuilder.BuildLanes([Card("a"), Card("b")], Now));

        CardIn(board, "a").Should().NotBeSameAs(a, "the board forgets cards that left it");
    }

    [TestCase("abc", "abc")]
    [TestCase("abc", "cab")]
    [TestCase("abcde", "edcba")]
    [TestCase("abc", "")]
    [TestCase("", "abc")]
    [TestCase("abcd", "xbdy")]
    [TestCase("abcdef", "bdface")]
    public void The_reconciler_ends_with_the_new_order_and_keeps_every_surviving_item(string before, string after)
    {
        var target = new ObservableCollection<Item>(before.Select(c => new Item(c)));
        var originals = target.ToDictionary(i => i.Key);

        ListReconciler.Reconcile(target, after.ToList(), c => c, i => i.Key, c => new Item(c), (_, _) => { });

        target.Select(i => i.Key).Should().Equal(after.ToList());
        foreach (var item in target.Where(i => originals.ContainsKey(i.Key)))
        {
            item.Should().BeSameAs(originals[item.Key]);
        }
    }

    [Test]
    public void The_reconciler_raises_nothing_for_an_unchanged_list()
    {
        var target = new ObservableCollection<Item>("abc".Select(c => new Item(c)));
        var events = Record(target);
        var updated = 0;

        ListReconciler.Reconcile(target, "abc".ToList(), c => c, i => i.Key, c => new Item(c), (_, _) => updated++);

        events.Should().BeEmpty();
        updated.Should().Be(3);
    }

    private sealed record Item(char Key);
}
