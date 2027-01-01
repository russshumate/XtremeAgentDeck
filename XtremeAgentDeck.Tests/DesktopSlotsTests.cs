using System.Collections.Immutable;
using System.Text.Json;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// The board and Claude Desktop share the archive; a session in a numbered slot is named for its slot; and its card shows
/// the slot as a tag.
/// </summary>
public class DesktopSlotsTests
{
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Path.Combine(Path.GetTempPath(), "agentdeck-desktop-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static string Worktree(string name) => $@"C:\code\shop\.claude\worktrees\{name}";

    private static SessionCard In(string id, string folder, SessionStatus status = SessionStatus.Working, string title = "Fix the login") =>
        new SessionCard(id, title, "shop", "main", "Claude Code", status, "", Now.AddMinutes(-5)) { Folder = folder, Origin = "claude-desktop" };

    private static DesktopRecord Record(string id = "local_1", string title = "Fix the login", bool archived = false, string source = "auto", string task = "") =>
        new(id, title, source, archived ? Now.AddMinutes(-1) : null, task);

    private string WriteRecord(string name, object record)
    {
        var dir = Path.Combine(_folder, "account", "org");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(record));
        return path;
    }

    // ── Reading Claude Desktop's records ─────────────────────────────────────────

    [Test]
    public void Claude_Desktops_records_are_read_by_Claude_Codes_session_id()
    {
        WriteRecord("local_a", new
        {
            sessionId = "local_a", cliSessionId = "cli-a", cwd = Worktree("start-2"), title = "start-2 · SHOP-12 Fix the login",
            titleSource = "tool", isArchived = true, archiveSetAtMs = Now.ToUnixTimeMilliseconds(), lastActivityAt = Now.AddHours(-1).ToUnixTimeMilliseconds(),
            priorCliSessionIds = new[] { "cli-a-old" }, scheduledTaskId = "start-slot-2", somethingElse = new { deep = 1 },
        });
        WriteRecord("local_b", new { sessionId = "local_b", cliSessionId = "cli-b", title = "Tidy the README", isArchived = false });
        WriteRecord("local_c", new { sessionId = "local_c" }); // No Claude Code session: nothing to match.
        File.WriteAllText(Path.Combine(_folder, "account", "org", "local_d.json"), "{\"sessionId\":\"local_d\",\"cli");

        var records = new ClaudeDesktopSessions(_folder).Read();

        records.Keys.Should().BeEquivalentTo("cli-a", "cli-a-old", "cli-b");
        records["cli-a"].Should().Be(new DesktopRecord("local_a", "start-2 · SHOP-12 Fix the login", "tool", Now, "start-slot-2"));
        records["cli-a-old"].Id.Should().Be("local_a", "a session picked up again under a new id is found by its earlier one too");
        records["cli-b"].IsArchived.Should().BeFalse();
        records["cli-b"].ArchivedAt.Should().BeNull();
    }

    [Test]
    public void An_archived_record_with_no_archive_time_is_dated_by_its_last_activity()
    {
        var parsed = ClaudeDesktopSessions.ParseRecord(JsonSerializer.SerializeToUtf8Bytes(new
        {
            sessionId = "local_a", cliSessionId = "cli-a", isArchived = true, lastActivityAt = Now.ToUnixTimeMilliseconds(),
        }));

        parsed!.Value.Record.ArchivedAt.Should().Be(Now);
    }

    [Test]
    public void A_changed_record_is_read_again_and_a_missing_folder_reads_nothing()
    {
        var path = WriteRecord("local_a", new { sessionId = "local_a", cliSessionId = "cli-a", isArchived = false, title = "One" });
        var reader = new ClaudeDesktopSessions(_folder);
        reader.Read()["cli-a"].IsArchived.Should().BeFalse();

        File.WriteAllText(path, JsonSerializer.Serialize(new { sessionId = "local_a", cliSessionId = "cli-a", isArchived = true, title = "One, archived" }));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        reader.Read()["cli-a"].IsArchived.Should().BeTrue();
        new ClaudeDesktopSessions(Path.Combine(_folder, "nowhere")).Read().Should().BeEmpty();
        new ClaudeDesktopSessions("").Read().Should().BeEmpty();
    }

    [Test]
    public async Task The_session_source_gives_each_card_what_Claude_Desktop_says_about_it()
    {
        var home = Path.Combine(_folder, "home");
        var projects = Path.Combine(home, "projects", ClaudeCodeSessionSource.EncodeFolder(@"C:\code\shop"));
        Directory.CreateDirectory(projects);
        Directory.CreateDirectory(Path.Combine(home, "sessions"));
        var stamp = DateTimeOffset.UtcNow.AddMinutes(-3).ToString("O");
        File.WriteAllLines(Path.Combine(projects, "cli-a.jsonl"),
        [
            $$$"""{"type":"user","cwd":"C:\\code\\shop","gitBranch":"main","timestamp":"{{{stamp}}}","message":{"role":"user","content":"Fix the login"}}""",
            $$$"""{"type":"assistant","cwd":"C:\\code\\shop","gitBranch":"main","timestamp":"{{{stamp}}}","message":{"role":"assistant","content":[{"type":"text","text":"Done."}]}}""",
        ]);
        WriteRecord("local_a", new { sessionId = "local_a", cliSessionId = "cli-a", isArchived = true, archiveSetAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });

        var source = new ClaudeCodeSessionSource(
            new ClaudeCodeOptions { Home = home, DesktopSessions = Path.Combine(_folder, "account") }, TimeProvider.System, _ => false);
        var card = (await source.GetSessionsAsync(CancellationToken.None)).Single();

        card.Desktop!.Id.Should().Be("local_a");
        card.IsArchivedInDesktop.Should().BeTrue();
        SessionArchive.Mark([card], SessionArchive.Empty).Single().IsArchived.Should().BeTrue();
        card.Title.Should().Be("Fix the login", "Claude Desktop has no name for it, so the transcript's first prompt names it");

        // Once Claude Desktop's sidebar names the session, the card takes that name.
        WriteRecord("local_a", new { sessionId = "local_a", cliSessionId = "cli-a", isArchived = false, title = "SHOP-18 Nightly price import", titleSource = "tool" });
        (await source.GetSessionsAsync(CancellationToken.None)).Single().Title.Should().Be("SHOP-18 Nightly price import");
    }

    // ── The name ─────────────────────────────────────────────────────────────────

    [TestCase(null, "Fix the login", TestName = "No record: the transcript's name")]
    [TestCase("", "Fix the login", TestName = "A record with no name: the transcript's name")]
    [TestCase("  ", "Fix the login", TestName = "A blank name: the transcript's name")]
    [TestCase("SHOP-18 Nightly price import", "SHOP-18 Nightly price import", TestName = "Claude Desktop's name wins")]
    [TestCase("auto-1 \u00B7 SHOP-18 Nightly price import (auto)", "SHOP-18 Nightly price import", TestName = "The board's slot-first name reads as its work")]
    [TestCase("start-2 \u00B7 SHOP-12 Fix the login", "SHOP-12 Fix the login", TestName = "A Start slot's name reads as its work")]
    [TestCase("Auto slot 1", "Fix the login", TestName = "A free slot's plain name doesn't name the session")]
    [TestCase("Start slot 12", "Fix the login", TestName = "A free Start slot's plain name doesn't either")]
    [TestCase("Start slot machine", "Start slot machine", TestName = "A name that only looks like a slot's is kept")]
    [TestCase("notes \u00B7 draft", "notes \u00B7 draft", TestName = "A dot that isn't after a slot is kept")]
    public void The_card_is_named_by_Claude_Desktop_first_then_the_transcript(string? desktopTitle, string expected)
    {
        var record = desktopTitle is null ? null : Record(title: desktopTitle);
        SessionRules.TitleOf(record, "Fix the login").Should().Be(expected);
    }

    [Test]
    public void A_slot_first_name_the_board_asked_for_reads_the_same_before_and_after_Claude_Desktop_applies_it()
    {
        // The session named itself; the board asks for its slot-first name from that.
        var before = In("a", Worktree("auto-1"), title: SessionRules.TitleOf(Record(title: "SHOP-18 Nightly price import"), "First prompt"))
            with { FolderPool = SlotPool.Auto, FolderSlot = 1 };
        var asked = SlotNames.Wanted(before);
        asked.Should().Be("auto-1 \u00B7 SHOP-18 Nightly price import (auto)");

        // Claude Desktop applies it: the card's name doesn't change, and the board asks for nothing more.
        var after = before with { Title = SessionRules.TitleOf(Record(title: asked!), "First prompt") };
        after.Title.Should().Be(before.Title);
        SlotNames.Wanted(after).Should().Be(asked);
    }

    // ── One archive for both ─────────────────────────────────────────────────────

    [Test]
    public void A_session_archived_in_Claude_Desktop_leaves_the_board()
    {
        var card = In("a", Worktree("start-2")) with { Desktop = Record(archived: true) };

        var marked = SessionArchive.Mark([card, In("b", "/code/shop")], SessionArchive.Empty);

        marked[0].IsArchived.Should().BeTrue();
        marked[0].DesktopNote.Should().BeEmpty("both agree");
        marked[1].IsArchived.Should().BeFalse();
        SessionArchive.Visible(marked, showArchived: false).Select(c => c.Id).Should().Equal("b");
    }

    [Test]
    public void Archived_in_Claude_Desktop_frees_its_numbered_slot_on_the_board_and_on_the_host()
    {
        var limits = new LimitSettings { MaxStart = 4 };
        var held = In("a", Worktree("start-2"), SessionStatus.ReadyToArchive) with { Desktop = Record() };
        var marked = FolderPools.Mark(SessionArchive.Mark([held], SessionArchive.Empty), limits);
        AgentSlots.AssignPools(marked, limits).Mark(marked).Single().Slot.Should().Be(2, "a numbered folder holds its slot until archived");

        var archived = held with { Desktop = Record(archived: true) };
        marked = FolderPools.Mark(SessionArchive.Mark([archived], SessionArchive.Empty), limits);
        AgentSlots.AssignPools(marked, limits).Mark(marked).Single().Slot.Should().Be(0);

        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore());
        engine.Publish([held with { Id = "held" }, archived with { Folder = Worktree("start-3") }]);
        autopilot.RunningCount(SlotPool.Start).Should().Be(1, "only the session not archived in Claude Desktop holds a slot");
    }

    [Test]
    public void Archived_on_the_board_waits_for_Claude_Desktop_and_says_Archiving()
    {
        // The host says what the card waits on: here, that the helper archives it.
        var card = In("a", "/code/shop", SessionStatus.ReadyToArchive) with { Desktop = Record(), DesktopAsk = DesktopRequests.ArchivingNote };
        var archive = SessionArchive.Archive(SessionArchive.Empty, "a", Now);

        SessionArchive.Mark([card with { DesktopAsk = "" }], archive).Single().DesktopNote.Should().BeEmpty("no request: archiving stays the board's own");
        var marked = SessionArchive.Mark([card], archive).Single();

        marked.IsArchived.Should().BeTrue("the board's own archive works without Claude Desktop");
        marked.DesktopNote.Should().Be("Archiving in Claude Desktop\u2026");
        marked.ArchivedText.Should().Be("Archiving\u2026");

        var done = SessionArchive.Mark([card with { Desktop = Record(archived: true) }], archive).Single();
        done.DesktopNote.Should().BeEmpty();
        done.ArchivedText.Should().Be("Archived");

        var notDesktops = SessionArchive.Mark([card with { Desktop = null }], archive).Single();
        notDesktops.DesktopNote.Should().BeEmpty("Claude Desktop doesn't know a terminal's session");
    }

    [Test]
    public void Put_back_on_the_board_stays_on_it_until_Claude_Desktop_archives_it_again()
    {
        var card = In("a", "/code/shop", SessionStatus.ReadyToArchive) with { Desktop = Record(archived: true), DesktopAsk = DesktopRequests.PuttingBackNote };
        var archive = SessionArchive.Restore(SessionArchive.Empty, "a", Now);

        var marked = SessionArchive.Mark([card], archive).Single();
        marked.IsArchived.Should().BeFalse();
        marked.DesktopNote.Should().Be("Putting back in Claude Desktop\u2026");

        SessionArchive.Mark([card with { Desktop = Record() }], archive).Single().DesktopNote.Should().BeEmpty("Claude Desktop put it back");

        var again = card with { Desktop = Record() with { ArchivedAt = Now.AddMinutes(5) } };
        SessionArchive.Mark([again], archive).Single().IsArchived.Should().BeTrue("archived there again after it was put back");

        SessionArchive.Archive(archive, "a", Now).ContainsKey(SessionArchive.PutBackKey("a")).Should().BeFalse("archiving here forgets the put back");
        SessionArchive.IsArchived(card, new HashSet<string> { SessionArchive.PutBackKey("a") }).Should().BeFalse();
        SessionArchive.IsArchived(card, new HashSet<string>()).Should().BeTrue();
    }

    [Test]
    public void What_Claude_Desktop_says_travels_to_a_companion()
    {
        var card = In("a", Worktree("start-2")) with { Desktop = Record(archived: true, task: "start-slot-2") };

        var json = JsonSerializer.Serialize(CardData.From(card), ProtocolJson.Default.CardData);
        var back = JsonSerializer.Deserialize(json, ProtocolJson.Default.CardData)!.ToCard();

        back.Desktop.Should().Be(card.Desktop);
        json.Should().NotContain("NamedByPerson", "the worked-out flags don't travel");
    }

    // ── Requests for Claude's own actions ────────────────────────────────────────

    [Test]
    public void The_board_asks_Claude_Desktop_to_archive_put_back_and_rename()
    {
        var cards = new[]
        {
            In("archived-here", "/code/shop", SessionStatus.ReadyToArchive) with { Desktop = Record("local_1") },
            In("put-back", "/code/shop", SessionStatus.ReadyToArchive) with { Desktop = Record("local_2", archived: true) },
            In("in-slot", Worktree("start-2"), title: "Fix the login on SHOP-12") with { Branch = "shop-12-login", Desktop = Record("local_3", "Fix the login") },
            In("slot-free", Worktree("auto-3"), SessionStatus.ReadyToArchive) with { Desktop = Record("local_4", "auto-3 · SHOP-7 Nightly import (auto)", archived: true, task: "auto-slot-3") },
            In("named-by-you", Worktree("long-1")) with { Desktop = Record("local_5", "My own name", source: "user") },
            In("agrees", Worktree("start-1"), title: "Tidy the README") with { Desktop = Record("local_6", "start-1 · Tidy the README") },
            In("terminal", Worktree("start-3")),
        };
        var archive = SessionArchive.Restore(SessionArchive.Archive(SessionArchive.Empty, "archived-here", Now), "put-back", Now);

        var requests = DesktopRequests.Plan(cards, archive, key => key == "SHOP-12" ? "Fix the login page" : null);

        requests.Should().BeEquivalentTo(new[]
        {
            new DesktopRequest(DesktopRequest.Archive, "local_1", "archived-here", "Archived on the board: \u201CFix the login\u201D."),
            new DesktopRequest(DesktopRequest.Rename, "local_3", "in-slot", "Works in slot start-2.", "start-2 \u00B7 SHOP-12 Fix the login page"),
            new DesktopRequest(DesktopRequest.Unarchive, "local_2", "put-back", "Put back on the board: \u201CFix the login\u201D."),
            new DesktopRequest(DesktopRequest.Rename, "local_4", "slot-free", "Slot auto-3 is free again.", "Auto slot 3", "auto-slot-3"),
        });

        // Once Claude Desktop shows them done, nothing is left to ask.
        var done = new[]
        {
            cards[0] with { Desktop = Record("local_1", archived: true) },
            cards[1] with { Desktop = Record("local_2") },
            cards[2] with { Desktop = Record("local_3", "start-2 \u00B7 SHOP-12 Fix the login page") },
            cards[3] with { Desktop = Record("local_4", "Auto slot 3", archived: true) },
        };
        DesktopRequests.Plan(done, archive, key => key == "SHOP-12" ? "Fix the login page" : null).Should().BeEmpty();
    }

    [Test]
    public void The_requests_file_is_written_only_when_the_requests_change()
    {
        var file = new DesktopRequestFile(Path.Combine(_folder, DesktopRequests.FileName), new FixedTime(Now));
        file.Write([]).Should().BeFalse("nothing to ask and never asked: no file");
        File.Exists(file.Path).Should().BeFalse();

        ImmutableList<DesktopRequest> one = [new(DesktopRequest.Archive, "local_1", "a", "Archived on the board.")];
        file.Write(one).Should().BeTrue();
        file.Write([.. one]).Should().BeFalse();
        file.Read().Should().Equal(one);
        File.ReadAllText(file.Path).Should().Contain("\"action\": \"archive\"").And.Contain("\"session\": \"local_1\"").And.NotContain("\"title\"");

        file.Write([]).Should().BeTrue("done: the list empties");
        file.Read().Should().BeEmpty();
    }

    // ── Slot-first names ─────────────────────────────────────────────────────────

    [Test]
    public void A_working_name_starts_with_the_slot_then_the_ticket()
    {
        SlotNames.Working(SlotPool.Start, 2, "SHOP-12", "Fix the login").Should().Be("start-2 \u00B7 SHOP-12 Fix the login");
        SlotNames.Working(SlotPool.Auto, 1, "SHOP-7", "Nightly price import").Should().Be("auto-1 \u00B7 SHOP-7 Nightly price import (auto)");
        SlotNames.Working(SlotPool.Long, 1, null, "Watch the deploy").Should().Be("long-1 \u00B7 Watch the deploy");
        SlotNames.Working(SlotPool.Start, 2, "SHOP-12", "SHOP-12: Fix the login").Should().Be("start-2 \u00B7 SHOP-12 Fix the login", "the key isn't said twice");
        SlotNames.Working(SlotPool.Start, 2, "SHOP-12", "start-1 \u00B7 SHOP-12 Fix the login").Should().Be("start-2 \u00B7 SHOP-12 Fix the login", "an older slot name isn't kept");
        SlotNames.Working(SlotPool.Start, 2, null, "").Should().Be("start-2");
    }

    [Test]
    public void A_long_name_is_cut_to_about_55_characters_with_an_ellipsis()
    {
        var name = SlotNames.Working(SlotPool.Start, 12, "SHOP-1234", "Make the checkout page remember the delivery address across visits and devices");

        name.Length.Should().BeLessThanOrEqualTo(SlotNames.MaxLength);
        name.Should().StartWith("start-12 \u00B7 SHOP-1234 Make the checkout page").And.EndWith("\u2026");
        name.Should().NotContain(" \u2026", "it is cut at a word");

        var auto = SlotNames.Working(SlotPool.Auto, 1, "SHOP-1234", "Make the checkout page remember the delivery address across visits and devices");
        auto.Should().EndWith("\u2026 (auto)");
        auto.Length.Should().BeLessThanOrEqualTo(SlotNames.MaxLength + SlotNames.AutoMark.Length);

        SlotNames.Cut(new string('x', 80), 55).Should().Be(new string('x', 54) + "\u2026", "no word to cut at");
    }

    [Test]
    public void The_name_goes_back_to_plain_when_the_slot_frees_up()
    {
        SlotNames.Plain(SlotPool.Start, 2).Should().Be("Start slot 2");
        SlotNames.Plain(SlotPool.Auto, 3).Should().Be("Auto slot 3");
        SlotNames.Plain(SlotPool.Long, 1).Should().Be("Long slot 1");

        var card = FolderPools.Mark([In("a", Worktree("long-1"), title: "Watch the deploy")], null).Single();
        SlotNames.Wanted(card).Should().Be("long-1 \u00B7 Watch the deploy");
        SlotNames.Wanted(card with { IsArchived = true }).Should().Be("Long slot 1");
        SlotNames.Wanted(FolderPools.Mark([In("b", "/code/shop")], null).Single()).Should().BeNull("not a numbered slot");
    }

    // ── The slot tag ─────────────────────────────────────────────────────────────

    [Test]
    public void A_card_in_a_numbered_slot_shows_the_slot_as_a_tag_in_its_pools_colour()
    {
        var cards = FolderPools.Mark([In("a", Worktree("start-2")), In("b", Worktree("AUTO-3")), In("c", "/code/shop"), In("d", Worktree("bot-1"))],
            new LimitSettings { AutoFolders = "bot-*" });

        cards.Select(c => c.FolderSlotName).Should().Equal("start-2", "auto-3", "", "");
        cards.Select(c => c.FolderSlotKind).Should().Equal("Start", "Auto", SessionCard.NoSlot, SessionCard.NoSlot);
        cards[0].FolderSlotTip.Should().Be("Works in slot start-2 (the start-2 folder)");
        cards[0].HasFolderSlot.Should().BeTrue();
        cards[3].HasFolderSlot.Should().BeFalse("a pattern counts in a pool but names no slot");

        var view = new CardView(cards[0] with { Status = SessionStatus.ReadyToArchive });
        view.FolderSlotName.Should().Be("start-2");
        view.SpokenName.Should().Contain("works in slot start-2");
    }

    [Test]
    public void Search_finds_a_card_by_its_slot()
    {
        var cards = FolderPools.Mark([In("a", Worktree("start-2")), In("b", Worktree("start-12")), In("c", "/code/shop")], null);

        cards.Where(c => BoardBuilder.Matches(c, "start-2")).Select(c => c.Id).Should().Equal("a");
        cards.Where(c => BoardBuilder.Matches(c, "start-1")).Select(c => c.Id).Should().Equal("b");
    }
}
