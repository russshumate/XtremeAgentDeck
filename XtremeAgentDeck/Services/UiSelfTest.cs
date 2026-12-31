using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using XtremeAgentDeck.Core.Testing;

namespace XtremeAgentDeck.Services;

/// <summary>
/// The app's own UI checks, run with <c>--sample-sessions --ui-test &lt;report.xml&gt;</c>: they drive the running board
/// the way a person would (by the controls' automation ids), write a JUnit report, keep a screenshot of each failure,
/// and end the app with exit code 0 or 1. CI runs them on every push.
/// </summary>
public sealed class UiSelfTest(Window window, string reportPath)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private readonly UiTestReport _report = new();
    private readonly string _shots = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "ui-test-screenshots");

    /// <summary>The value after --ui-test, when the app was started to run its checks.</summary>
    public static string? ReportPathFromArgs()
    {
        var args = Environment.GetCommandLineArgs();
        var at = Array.FindIndex(args, a => a.Equals("--ui-test", StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    public async Task<int> RunAsync()
    {
        await Check("The board loads with the sample sessions", async () =>
        {
            await WaitFor(() => Text("BoardSummary").Contains("needs you"), "the board summary");
            await WaitFor(() => VisibleCards().Count == 12, "the twelve sample cards");
            Expect(Text("BoardSummary"), "4 needs you", "3 working", "2 ready to review", "3 ready to archive");
            var asks = VisibleCards().Select(b => (CardView)b.DataContext).Single(c => c.Title == "Publish the roadmap page");
            Same((asks.Status, asks.HasWait), (SessionStatus.ReadyToArchive, false),
                "a shipped session that only asks to be archived: ready to archive, with no question");
        });

        await Check("Five columns, with their counts", () =>
        {
            var headers = One<ItemsControl>("ColumnHeaders");
            Same(headers.Items.Count, 5, "columns");
            Same(VisibleCards().Count, 12, "cards on the board");
            return Task.CompletedTask;
        });

        await Check("A session whose turn ended while its own tests run in the background is Working, says so, keeps its slot and raises no notification; once the run ends and the agent stops, it needs you", async () =>
        {
            const string Title = "Arrow keys move between cards";
            var samples = SampleSessions();
            await ClearNotificationsAsync();
            CardView Arrow() => VisibleCards().Select(b => (CardView)b.DataContext).Single(c => c.Title == Title);
            bool Notified() => Notices().Any(n => n.SessionId == "s4");

            await WaitFor(() => Arrow().Status == SessionStatus.Working, "the session in Working");
            Same(Arrow().Detail, "Running in the background: tests", "the card's detail line");
            Same(Arrow().Card.Background, "tests", "what it runs in the background");
            Same(DotName("Start", 0), "Start slot 1 of 6: running, " + Title, "the session keeping its slot");

            // Its agent writes again (the board updates) while the run goes on: still at work, and nothing tells you it waits.
            samples.Change("s4", c => c with { LastActivity = DateTimeOffset.Now });
            await WaitFor(() => Arrow().Card.LastActivity > DateTimeOffset.Now.AddSeconds(-30), "the card to update");
            await Task.Delay(1500);
            Same(Notified(), false, "a notification for a session waiting only on its own background work");
            Same(Arrow().Status, SessionStatus.Working, "the session after the update");
            await Shot("background-work-working");

            // The run reports back and the agent stops without picking up again: now it waits for you, and says so.
            samples.Change("s4", c => c with
            {
                Status = SessionStatus.NeedsYou,
                Wait = WaitKind.TurnEnded,
                Background = "",
                Detail = "All 195 tests passed. The arrow keys move between cards in every lane.",
                LastActivity = DateTimeOffset.Now,
            });
            await WaitFor(() => Arrow().Status == SessionStatus.NeedsYou, "the session in Needs you");
            await WaitFor(Notified, "a waits-for-you notification once the background run has ended");
            await Shot("background-work-finished");

            // Back as it was, for the checks after this one.
            samples.Change("s4", c => c with
            {
                Status = SessionStatus.Working,
                Wait = WaitKind.None,
                Background = "tests",
                Detail = "Running in the background: tests",
            });
            await WaitFor(() => Arrow().Status == SessionStatus.Working && Arrow().Card.IsInBackground, "the session back at work");
            await ClearNotificationsAsync();
        });

        await Check("Lanes fold and unfold", async () =>
        {
            Invoke("FoldAllButton");
            await WaitFor(() => VisibleCards().Count == 0, "every lane to fold");
            Invoke("UnfoldAllButton");
            await WaitFor(() => VisibleCards().Count == 12, "every lane to open again");
        });

        await Check("Search narrows the board", async () =>
        {
            One<TextBox>("SearchBox").Text = "secure store";
            await WaitFor(() => VisibleCards().Count == 1, "one matching card");
            Expect(Text("BoardSummary"), "Matching");
            One<TextBox>("SearchBox").Text = "";
            await WaitFor(() => VisibleCards().Count == 12, "the whole board again");
        });

        await Check("Cards show their tickets, and search finds them by key and status", async () =>
        {
            await WaitFor(() => Find("CardTicketLink").Count() == 10, "a ticket on each of the ten cards with one");
            One<TextBox>("SearchBox").Text = "in review";
            await WaitFor(() => VisibleCards().Count == 2, "the two cards whose tickets are in review");
            One<TextBox>("SearchBox").Text = "DECK-29";
            await WaitFor(() => VisibleCards().Count == 1, "the card for DECK-29");
            One<TextBox>("SearchBox").Text = "";
            await WaitFor(() => VisibleCards().Count == 12, "the whole board again");
        });

        await Check("Finished work is followed to the finish: pull request, checks, review, merge, deployment and ticket", async () =>
        {
            await WaitFor(() => Find("CardProgress").Any(e => e.DataContext is CardView { ProgressText: "PR #26 · checks passed · approved" }), "PR #26 on its card");
            await WaitFor(() => Find("CardProgress").Any(e => e.DataContext is CardView { ProgressText: "PR #31 · checks running · review asked" }), "PR #31 on its card");
            await WaitFor(() => Find("CardProgress").Any(e => e.DataContext is CardView { ProgressText: "PR #33 · checks passed · approved · merged · deployed to production · DECK-33 closed" }),
                "PR #33 merged, deployed and its ticket closed");
            await Shot("work-followed-to-the-finish");
            Expect(Text("BoardSummary"), "2 ready to review", "3 ready to archive");
        });

        await Check("A card's details open beside the board, with a reply box", async () =>
        {
            InvokeCard("Keep tokens in the system's secure store");
            await WaitFor(() => IsShown("DetailsPanel"), "the details panel");
            One<TextBox>("ReplyBox");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("The agent slots show three pools, Auto, Start and Long, each pill matching the sessions that hold its slots", async () =>
        {
            // The samples: Start 2 of 6 (the one at work, and one waiting for its review in a worktree named start-4; the
            // three stopped on you hold none), Long 2 of 4 (the two on the Shelf), Auto 2 of 3 (one the Autopilot started,
            // and one in a worktree named auto-2).
            await ResizeAsync(1440, 900);
            await WaitFor(() => PillFree("Start") == "4 free" && PillFree("Long") == "2 free" && PillFree("Auto") == "1 free"
                && Dots("Start").Count == 6 && Dots("Long").Count == 4 && Dots("Auto").Count == 3, "three pills: Start 2 of 6, Long 2 of 4, Auto 2 of 3");
            Same(string.Join(", ", Pills().Select(p => ((CapacityStrip)p.DataContext).Title)), "Auto, Start, Long", "the pills in order");
            var holders = VisibleCards().Select(b => (CardView)b.DataContext).Where(c => c.Status == SessionStatus.Working).ToList();
            var held = VisibleCards().Select(b => (CardView)b.DataContext).Where(c => c.ShowsSlot).ToList();
            Same(Dots("Start").Count(d => d.IsEnabled), held.Count(c => c.SlotKind == "Start"), "taken Start slots, against the Start cards that hold one");
            Same(held.Count(c => c.SlotKind == "Start") - holders.Count(c => c.SlotKind == "Start"), 1, "Start cards holding a slot with no agent at work: the one in a start-4 worktree");
            Same(Dots("Auto").Count(d => d.IsEnabled), holders.Count(c => c.SlotKind == "Auto"), "taken Auto slots, against the Auto cards at work");
            Same(holders.Count(c => c.SlotKind == "Auto"), 2, "Auto cards at work: the one the Autopilot started and the one in an auto-2 worktree");
            Same(VisibleCards().Select(b => (CardView)b.DataContext).Count(c => c.IsUrgent && c.ShowsSlot), 0, "cards stopped on you that still show a slot");
            Expect(Text("ShelfText"), "Shelf (2)");
            Same(Dots("Long").Count(d => d.IsEnabled), 2, "taken Long slots, against the two sessions on the Shelf");
            Same(AutomationProperties.GetName(One<FrameworkElement>("CapacityStrip")), "Agent slots: Auto 2 of 3, Start 2 of 6, Long 2 of 4", "the pills' name");
            Same(AutomationProperties.GetName(Pill("Auto")), "Auto slots: 2 of 3 in use, 1 free (no agent at work in them now)", "the Auto pill's name");
            await WaitFor(() => DotName("Start", 0) == "Start slot 1 of 6: running, Arrow keys move between cards", "the first Start dot's name: " + "Start slot 1 of 6: running, Arrow keys move between cards");
            await WaitFor(() => DotName("Start", 1) == "Start slot 2 of 6: free", "the second Start dot free: the sessions stopped on you hold none");
            await WaitFor(() => DotName("Start", 3) == "Start slot 4 of 6: held, waiting, Encrypt messages end to end", "the fourth Start dot held by its start-4 worktree: " + "Start slot 4 of 6: held, waiting, Encrypt messages end to end");
            Same(VisibleCards().Select(b => (CardView)b.DataContext).Single(c => c.Title == "Encrypt messages end to end").SlotText, "Start 4 of 6 · waiting", "the slot on a card waiting for its review in start-4");
            await WaitFor(() => DotName("Start", 5) == "Start slot 6 of 6: free", "a free dot's name: " + "Start slot 6 of 6: free");
            await WaitFor(() => DotName("Auto", 0) == "Auto slot 1 of 3: running, Settings page with Connections", "the first Auto dot's name: " + "Auto slot 1 of 3: running, Settings page with Connections");
            await WaitFor(() => DotName("Auto", 1) == "Auto slot 2 of 3: running, Pair a phone with the host", "the second Auto dot's name: " + "Auto slot 2 of 3: running, Pair a phone with the host");
            await WaitFor(() => DotName("Long", 0) == "Long slot 1 of 4: running, Keep the docs in step with main", "the first Long dot's name: " + "Long slot 1 of 4: running, Keep the docs in step with main");
            await WaitFor(() => !DotTaken("Start", 5), "a free dot leads nowhere");
            Same(IsShown("CapacityOverflow"), false, "an overflow while every pool has room");
            var tops = Pills().Select(p => Math.Round(p.TransformToVisual(window.Content!).TransformPoint(default).Y)).Distinct().Count();
            Same(tops, 1, "the three pills on one row on a wide screen");
            await Shot("slot-pools", "CapacityStrip");
        });

        await Check("A card's edge shows its pool in the pool's own colour, the same as its dot, and is faint when it holds no slot", async () =>
        {
            await WaitFor(() => Find("CardEdge").Count() == VisibleCards().Count && VisibleCards().Count == 12, "an edge on every card");
            var edges = VisibleCards().Select(b => ((CardView)b.DataContext, All(b).OfType<Controls.PoolAccent>().First(e => AutomationProperties.GetAutomationId(e) == "CardEdge"))).ToList();
            Same(string.Join(", ", edges.Where(e => e.Item2.Pool != e.Item1.SlotKind).Select(e => e.Item1.Title)), "", "cards whose edge isn't their pool");
            Same(string.Join(", ", edges.Where(e => e.Item1.SlotKind == SessionCard.NoSlot && e.Item1.ShowsSlot).Select(e => e.Item1.Title)), "", "cards in a slot with a quiet edge");
            Same(edges.Count(e => e.Item2.Pool == "Start"), 2, "cards with a Start edge: the one at work and the one held by its start-4 worktree");
            Same(edges.Count(e => e.Item2.Pool == "Auto"), 2, "cards with an Auto edge");
            Same(edges.Count(e => e.Item2.Pool == SessionCard.NoSlot), 8, "cards with a quiet edge: those that hold no slot, the three stopped on you included");
            if (!SystemDisplay.Current.HighContrast)
            {
                Windows.UI.Color ColorOf(Controls.PoolAccent a) => a.FillBrush is SolidColorBrush b ? b.Color : default;
                var edgeOf = edges.ToDictionary(e => e.Item1.Title, e => ColorOf(e.Item2));
                var start = edgeOf["Arrow keys move between cards"];
                Same(edgeOf["Feed panel beside the board"].A < 0x40, true, "the edge of a card stopped on your permission, faint: it holds no slot");
                var auto = edgeOf["Settings page with Connections"];
                var none = edgeOf["Turn a ticket into agent work"];
                Same(start != auto && start.A == 255 && auto.A == 255, true, "Start and Auto in colours of their own, solid");
                Same(none.A < 0x40, true, $"the edge of a card that holds no slot, faint (alpha {none.A})");
                string[] statuses = ["StatusNeedsYouBrush", "StatusWorkingBrush", "StatusPausedBrush", "StatusReadyToReviewBrush", "StatusReadyToArchiveBrush"];
                var dictionary = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[((FrameworkElement)window.Content!).ActualTheme == ElementTheme.Dark ? "Dark" : "Light"];
                var statusColors = statuses.Select(k => ((SolidColorBrush)dictionary[k]).Color).ToList();
                Same(statusColors.Contains(start) || statusColors.Contains(auto), false, "a pool coloured like a status");
                // The dot in the header is the same colour as its card's edge.
                var dot = Dots("Auto").First(d => AutomationProperties.GetName(d).EndsWith(", Settings page with Connections", StringComparison.Ordinal));
                var fill = All(dot).OfType<Controls.PoolAccent>().First(a => a.Visibility == Visibility.Visible);
                Same(ColorOf(fill) == auto, true, "the Auto dot, coloured like its card's edge");
                Same(All(Pill("Long")).OfType<Controls.PoolAccent>().First(a => AutomationProperties.GetAutomationId(a) == "CapacityPillMark").Pool, "Long", "the Long pill's mark");
            }

            await Shot("slot-pools-card-edges");
        });

        await Check("The session open in Claude Desktop gets a border on its card, which moves when another is selected and goes when none is", async () =>
        {
            // The samples have no Claude Desktop: the check says which session it has selected, as its window title would.
            var selection = Hub().Selection as ManualSelectedSession ?? throw new UiCheckFailed("The samples' host has no selection to set.");
            SelectedSession Selected(string title) => new(ClaudeDesktopSelection.AppName, SessionRules.AgentName, title);
            try
            {
                await WaitFor(() => VisibleCards().Count == 12 && !IsShown("CardOpenMark"), "no card marked while nothing is selected");

                selection.Select(Selected("Feed panel beside the board"));
                await WaitFor(() => OpenMarked() == "Feed panel beside the board", "the border on Feed panel beside the board");
                Same(Find("CardOpenMark").Count(), 1, "cards with the border");
                var card = VisibleCards().First(b => b.DataContext is CardView { Title: "Feed panel beside the board" });
                Expect(AutomationProperties.GetName(card), "open in Claude Desktop");
                var mark = (Border)Find("CardOpenMark").Single();
                Same(mark.BorderThickness.Left >= 2, true, $"a border thick enough to show by its shape, not colour alone ({mark.BorderThickness.Left})");
                if (!SystemDisplay.Current.HighContrast && mark.BorderBrush is SolidColorBrush border)
                {
                    string[] others = ["StatusNeedsYouBrush", "StatusWorkingBrush", "StatusPausedBrush", "StatusReadyToReviewBrush", "StatusReadyToArchiveBrush", "SlotStartBrush", "SlotLongBrush", "SlotAutoBrush"];
                    var dictionary = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[((FrameworkElement)window.Content!).ActualTheme == ElementTheme.Dark ? "Dark" : "Light"];
                    Same(others.Any(k => ((SolidColorBrush)dictionary[k]).Color == border.Color), false, "a border coloured like a status or a pool");
                }

                await Shot("open-card-border-first", "CardOpenMark");

                // The other theme: the border shows there too, in its own colour.
                if (!SystemDisplay.Current.HighContrast)
                {
                    var root = (FrameworkElement)window.Content!;
                    var before = root.ActualTheme;
                    Invoke("ThemeToggleButton");
                    await WaitFor(() => root.ActualTheme != before, "the theme to switch");
                    await WaitFor(() => OpenMarked() == "Feed panel beside the board", "the border in the other theme");
                    var other = ((Border)Find("CardOpenMark").Single()).BorderBrush as SolidColorBrush;
                    var theme = root.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
                    var expected = (SolidColorBrush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[theme])["OpenInAppBrush"];
                    Same(other?.Color == expected.Color, true, $"the {theme} theme's border colour");
                    await Shot("open-card-border-" + theme.ToLowerInvariant(), "CardOpenMark");
                    Invoke("ThemeToggleButton");
                    await WaitFor(() => root.ActualTheme == before, "the theme to switch back");
                }

                selection.Select(Selected("Settings page with Connections"));
                await WaitFor(() => OpenMarked() == "Settings page with Connections", "the border to move to Settings page with Connections");
                Same(Find("CardOpenMark").Count(), 1, "cards with the border after the move");
                await WaitFor(() => !AutomationProperties.GetName(card).Contains("open in Claude Desktop", StringComparison.Ordinal), "the first card to stop saying it is open");
                await Shot("open-card-border-moved", "CardOpenMark");

                selection.Select(null);
                await WaitFor(() => !IsShown("CardOpenMark"), "no border once nothing is selected");
            }
            finally
            {
                selection.Select(null);
            }
        });

        await Check("Every card holding a slot shows its pool and which one, and says it to a screen reader", async () =>
        {
            await WaitFor(() => Find("CardSlot").Count() == 4, "four cards showing their slot: the three at work, and the one held by its start-4 worktree");
            var card = VisibleCards().First(b => b.DataContext is CardView { Title: "Arrow keys move between cards" });
            Same(((CardView)card.DataContext).SlotText, "Start 1 of 6", "the slot on Arrow keys move between cards");
            Expect(AutomationProperties.GetName(card), "Start slot 1 of 6");
            var waiting = VisibleCards().First(b => b.DataContext is CardView { Title: "Publish the relay image" });
            Same(((CardView)waiting.DataContext).SlotText, "", "a slot on Publish the relay image, stopped on your permission");
            Same(((CardView)waiting.DataContext).SlotKind, SessionCard.NoSlot, "the edge of a card stopped on you");
            var auto = VisibleCards().First(b => b.DataContext is CardView { Title: "Pair a phone with the host" });
            Same(((CardView)auto.DataContext).SlotText, "Auto 2 of 3", "the slot on Pair a phone with the host, in its auto-2 worktree");
            var held = VisibleCards().First(b => b.DataContext is CardView { Title: "Encrypt messages end to end" });
            Expect(AutomationProperties.GetName(held), "Start slot 4 of 6, held, waiting");
            Expect(AutomationProperties.GetName(auto), "Auto slot 2 of 3");
            Same(string.Join(", ", VisibleCards().Select(b => (CardView)b.DataContext)
                .Where(c => c.Status is SessionStatus.ReadyToReview or SessionStatus.ReadyToArchive && c.ShowsSlot).Select(c => c.Title)),
                "Encrypt messages end to end", "finished cards showing a slot: only the one in a numbered worktree, which holds it until archived");
        });

        await Check("A dot opens a menu: open its session in the Deck, or in its agent; a free dot does nothing", async () =>
        {
            await WaitFor(() => DotTaken("Start", 0), "the first Start dot taken");
            var dot = Dots("Start")[0];
            Same(dot.IsTabStop && dot.IsEnabled, true, "the dot reachable with Tab");
            Same(dot.Command is null, true, "a command on the dot: it opens its menu instead");

            // Open in the Deck: the details panel opens, as the dot did before it had a menu.
            await OpenSlotMenuAsync(dot);
            var items = SlotMenuItems();
            Same(string.Join(", ", items.Select(i => i.Text)), "Open in the Deck, Open in its agent", "the menu's items");
            Same(string.Join(", ", items.Select(i => AutomationProperties.GetName(i))), "Open in the Deck, Open in its agent", "the items' names for a screen reader");
            Same(items.All(i => i.IsEnabled), true, "both choices open to the sample opener");
            await Shot("slot-menu", "CapacityStrip");
            await PickSlotMenuItemAsync("SlotActionOpenInDeck");
            await WaitFor(() => IsShown("DetailsPanel"), "the details to open");
            Same(await Board().OpenCardId, "s4", "the card open, against the dot's session (Arrow keys move between cards)");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");

            // Open in its agent: the sample opener says it opened it, and runs nothing.
            await StopAllMessageClearedAsync();
            await OpenSlotMenuAsync(Dots("Start")[0]);
            await PickSlotMenuItemAsync("SlotActionOpenInAgent");
            await WaitFor(() => Text("StopAllMessage").StartsWith("Opened \u201CArrow keys move between cards\u201D in Claude Desktop", StringComparison.Ordinal),
                "the sample opener to report it opened the session");
            Same(IsShown("DetailsPanel"), false, "the details opening when the agent took it");

            // A dot on the Shelf's pool works the same.
            await WaitFor(() => DotTaken("Long", 0), "the first Long dot taken");
            await OpenSlotMenuAsync(Dots("Long")[0]);
            await PickSlotMenuItemAsync("SlotActionOpenInDeck");
            await WaitFor(() => IsShown("DetailsPanel"), "the details of a session on the Shelf to open");
            Same(await Board().OpenCardId, "s14", "the card open, against the Long dot's session (Keep the docs in step with main)");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close again");

            // A free dot: disabled, with nothing to offer.
            var free = Dots("Start")[5];
            Same(free.IsEnabled, false, "a free dot enabled");
            Same(Board().SlotActionsFor((SlotDot)free.DataContext).Count, 0, "actions offered for a free dot");
            await StopAllMessageClearedAsync();
        });

        await Check("A session in a worktree named auto-2 takes Auto slot 2 with nothing set: the second dot, and its card says Auto 2 of 3", async () =>
        {
            // "Pair a phone with the host" was started outside the Deck, in a worktree named auto-2, as a scheduled task's is.
            const string title = "Pair a phone with the host";
            CardView? Pairing() => VisibleCards().Select(b => b.DataContext).OfType<CardView>().FirstOrDefault(c => c.Title == title);
            await WaitFor(() => Pairing() is { SlotText: "Auto 2 of 3", SlotKind: "Auto" }, "its card to say Auto 2 of 3");
            Same(Pairing()!.HasTrigger, false, "a trigger on the session in the auto-2 worktree: the Autopilot didn't start it");
            await WaitFor(() => DotName("Auto", 1) == "Auto slot 2 of 3: running, " + title, "the second Auto dot to be its: " + "Auto slot 2 of 3: running, " + title);
            Same(Dots("Auto").Count(d => AutomationProperties.GetName(d).EndsWith(", " + title, StringComparison.Ordinal)), 1, "its dots in the Auto pill");
            Same(Dots("Start").Any(d => AutomationProperties.GetName(d).EndsWith(", " + title, StringComparison.Ordinal)), false, "its dot in the Start pill");
            await WaitFor(() => Find("CardEdge").OfType<Controls.PoolAccent>().Any(e => e.DataContext is CardView { Title: title } && e.Pool == "Auto"), "its card's edge in Auto's colour");
            One<TextBox>("SearchBox").Text = "Pair a phone";
            await WaitFor(() => VisibleCards().Count == 1 && Pairing() is { SlotText: "Auto 2 of 3" }, "the board narrowed to its card");
            await Shot("numbered-slots-board", "CapacityStrip");
            One<TextBox>("SearchBox").Text = "";
            await WaitFor(() => VisibleCards().Count == 12, "the whole board again");

            // The Limits say so beside the pattern boxes, which stay empty.
            await OpenPageAsync("AutopilotButton", "SaveLimitsButton", "Autopilot");
            await WaitFor(() => One<TextBox>("MaxAutoBox").Text == "3" && One<TextBox>("AutoFoldersBox").Text == "" && One<TextBox>("LongFoldersBox").Text == "", "the limits, with no folder patterns");
            Expect(Text("FolderPoolsText"), "auto-N, long-N or start-N count automatically", "auto-3 takes Auto slot 3");
            await Shot("numbered-slots-limits", "MaxStartBox");
            await GoBackAsync("AutopilotBackButton", () => !Find("SaveLimitsButton").Any(IsVisible) && Pills().Count == 3, "the board again");
            await WaitFor(() => Pairing() is { SlotText: "Auto 2 of 3" }, "its card still in Auto slot 2");
        });

        await Check("A card in a numbered slot's folder shows the slot as a tag in its pool's colour, in any column, found by search, on a phone too", async () =>
        {
            // The samples: "Pair a phone with the host" works in auto-2 (Working), "Encrypt messages end to end" in start-4 (Ready to review).
            FrameworkElement? Tag(string title) => Find("CardFolderSlot").FirstOrDefault(t => t.DataContext is CardView c && c.Title == title && IsVisible(t));
            await WaitFor(() => Tag("Pair a phone with the host") is not null && Tag("Encrypt messages end to end") is not null, "the slot tags on both cards");
            Same(Find("CardFolderSlot").Count(IsVisible), 2, "cards showing a slot tag: the ones in auto-2 and start-4");
            Same(AutomationProperties.GetName(Tag("Pair a phone with the host")!), "Works in slot auto-2 (the auto-2 folder)", "the auto-2 tag's spoken name");
            Same(ToolTipService.GetToolTip(Tag("Encrypt messages end to end")!) as string, "Works in slot start-4 (the start-4 folder)", "the start-4 tag's tooltip");
            Same(((CardView)Tag("Encrypt messages end to end")!.DataContext).Status, SessionStatus.ReadyToReview, "the start-4 card's column: not at work, still tagged");
            Same(All(Tag("Pair a phone with the host")!).OfType<Controls.PoolAccent>().All(a => a.Pool == "Auto"), true, "the auto-2 tag in Auto's colour");
            Same(All(Tag("Encrypt messages end to end")!).OfType<Controls.PoolAccent>().All(a => a.Pool == "Start"), true, "the start-4 tag in Start's colour");
            Expect(AutomationProperties.GetName(VisibleCards().First(b => b.DataContext is CardView { Title: "Encrypt messages end to end" })), "works in slot start-4");

            One<TextBox>("SearchBox").Text = "start-4";
            await WaitFor(() => VisibleCards().Count == 1 && Tag("Encrypt messages end to end") is not null, "the board narrowed to the card in start-4");
            Tag("Encrypt messages end to end")!.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await Shot("slot-tag-search");
            One<TextBox>("SearchBox").Text = "";
            await WaitFor(() => VisibleCards().Count == 12, "the whole board again");

            await ResizeAsync(420, 860);
            try
            {
                One<TextBox>("SearchBox").Text = "auto-2";
                await WaitFor(() => VisibleCards().Count == 1 && Tag("Pair a phone with the host") is not null, "the auto-2 tag at phone width");
                // The header fills a phone's first screen: the picture is of the card itself, as laid out at phone width.
                await Shot("slot-tag-phone", root: VisibleCards().Single());
            }
            finally
            {
                One<TextBox>("SearchBox").Text = "";
                await ResizeAsync(1440, 900);
            }

            await WaitFor(() => VisibleCards().Count == 12, "the whole board again");
        });

        await Check("A folder pattern in Limits moves a session started outside the Deck from Start to Auto, on its card and in the pills", async () =>
        {
            // "Arrow keys move between cards" works in a worktree named pool-check-keyboard, made for this check.
            const string title = "Arrow keys move between cards";
            CardView? Keyboard() => VisibleCards().Select(b => b.DataContext).OfType<CardView>().FirstOrDefault(c => c.Title == title);
            await WaitFor(() => Keyboard() is { SlotKind: "Start" } && PillFree("Auto") == "1 free" && PillFree("Start") == "4 free", "the card in Start, with Auto 2 of 3 and Start 2 of 6");

            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("SaveLimitsButton").Command is { } save && save.CanExecute(null), "Autopilot");
            await WaitFor(() => One<TextBox>("MaxAutoBox").Text == "3" && One<TextBox>("LongFoldersBox").Text == "", "the limits, with no folder patterns to start with");
            await TypeTextAsync("AutoFoldersBox", "Pool-Check-*");
            Invoke("SaveLimitsButton");
            await WaitFor(() => Text("SlotsText").StartsWith("Auto 3 of 3 · Start 1 of 6", StringComparison.Ordinal), "the host to count it as Auto");
            Same(One<TextBox>("AutoFoldersBox").Text, "Pool-Check-*", "the pattern in its box");
            await WaitFor(() => Text("LimitsUnsavedText") == "", "the pattern saved");
            await Shot("folder-pools-limits", "AutoFoldersBox");
            Invoke("AutopilotBackButton");

            await WaitFor(() => Keyboard() is { SlotKind: "Auto" } card && card.SlotText.StartsWith("Auto ", StringComparison.Ordinal), "its card to show an Auto slot");
            await WaitFor(() => PillFree("Auto") == "0 free" && PillFree("Start") == "5 free" && PillOver("Auto") == "", "the pills: Auto 3 of 3, Start 1 of 6");
            await WaitFor(() => Dots("Auto").Any(d => AutomationProperties.GetName(d).EndsWith(": running, " + title, StringComparison.Ordinal)), "its dot in the Auto pill");
            Same(Dots("Start").Any(d => AutomationProperties.GetName(d).EndsWith(", " + title, StringComparison.Ordinal)), false, "its dot still in the Start pill");
            await WaitFor(() => Find("CardEdge").OfType<Controls.PoolAccent>().Any(e => e.DataContext is CardView { Title: title } && e.Pool == "Auto"), "its card's edge in Auto's colour");
            await Shot("folder-pools-board");

            // Clearing the pattern puts it back in Start, without a restart.
            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("SaveLimitsButton").Command is { } save && save.CanExecute(null), "Autopilot again");
            await TypeTextAsync("AutoFoldersBox", "");
            Invoke("SaveLimitsButton");
            await WaitFor(() => Text("SlotsText").StartsWith("Auto 2 of 3 · Start 2 of 6", StringComparison.Ordinal), "the host to count it as Start again");
            Invoke("AutopilotBackButton");
            await WaitFor(() => Keyboard() is { SlotKind: "Start" } && PillFree("Auto") == "1 free" && PillFree("Start") == "4 free", "the card back in Start");
        });

        await Check("A session's conversation reads like a chat: your prompts in bubbles on the right, the agent's words with their markdown, each run of tool calls one line that opens, failures in view, the end in view on open", async () =>
        {
            await ClearNotificationsAsync();
            await ResizeAsync(1440, 900);
            InvokeCard("Arrow keys move between cards");
            await WaitFor(() => IsShown("DetailsPanel") && Find("YouBubble").Any() && Find("AgentTurn").Any() && Find("ToolRunButton").Any(), "the conversation");
            var view = DetailsViews(window).First();
            await WaitFor(() => EndInView(view), "the end of the conversation in view on open");
            await Shot("conversation-beside-board");

            // Your prompts sit on the right, the agent's words on the left.
            var turns = One<ItemsControl>("ConversationTurns");
            var bubble = Find("YouBubble").First();
            var words = Find("AgentText").First();
            Same(Left(bubble, turns) > 40, true, "your prompt away from the left edge");
            Same(Math.Abs(Left(bubble, turns) + bubble.ActualWidth - turns.ActualWidth) < 2, true, "your prompt against the right edge");
            Same(Left(words, turns) < 2, true, "the agent's words at the left edge");

            // Markdown: bold, inline code, a code block, a list and a link, not their marks.
            var texts = All(turns).OfType<TextBlock>().ToList();
            Same(texts.Any(t => t.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(r => r.Text == "agent-deck" && r.FontWeight.Weight >= 600)), true, "bold words");
            Same(texts.Any(t => t.Text.Contains("Passed!  - Failed: 0", StringComparison.Ordinal)), true, "a code block");
            Same(texts.Any(t => t.Inlines.OfType<Microsoft.UI.Xaml.Documents.Hyperlink>().Any()), true, "a link");
            Same(texts.Any(t => t.Text.Contains("**", StringComparison.Ordinal) || t.Text.Contains("```", StringComparison.Ordinal)), false, "markdown marks left in the text");

            // Tool calls: one line per run, saying what was done; the failed call shows while its run is folded.
            var summaries = Find("ToolRunSummary").OfType<TextBlock>().Select(t => t.Text).ToList();
            Same(summaries.Contains("Searched twice, read 3 files"), true, $"the first run summed up ({string.Join("; ", summaries)})");
            const string Second = "Edited 3 files, ran 2 commands, read 1 file, 1 failed";
            Same(summaries.Contains(Second), true, "the second run summed up, with its failure");
            var run = Find("ToolRun").First(r => All(r).OfType<TextBlock>().Any(t => t.Text == Second));
            // The run's summary can be drawn a frame before its failed step on a slow machine: wait for the step.
            await WaitFor(() => StepsIn(run) == 1, "only the failed call in view while the run is folded");
            await WaitFor(() => All(run).OfType<TextBlock>().Any(t => t.Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(r => r.Text.Trim() == "Failed")), "the failed call marked");
            var button = All(run).OfType<Button>().First();
            Same(button.IsTabStop && button.IsEnabled, true, "the run reached by keyboard");
            Press(button);
            await WaitFor(() => StepsIn(run) == 6, "every call of the run, opened");
            Same(AutomationProperties.GetName(button), Second + ". Press to fold them", "the opened run's name");
            await Shot("conversation-tool-run-open", "ToolRun");
            Press(button);
            await WaitFor(() => StepsIn(run) == 1, "the run folded again");

            // Each turn is read as who said it and when; every control has a name.
            var names = Find("TurnTime").Select(AutomationProperties.GetName).ToList();
            Same(names.Count >= 2 && names.All(n => n.StartsWith("You, ", StringComparison.Ordinal) || n.StartsWith("Claude Code, ", StringComparison.Ordinal)), true,
                $"turns named for who and when ({string.Join("; ", names)})");
            Same(Find("TurnTime").All(t => AutomationProperties.GetHeadingLevel(t) == Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level4), true, "turns as headings to jump between");
            NoNameless("the conversation");

            // As the session goes on, the end stays in view; scrolled up to read, the view stays put.
            var count = turns.Items.Count;
            await TypeReplyAsync("Keep the arrow keys inside the lane.");
            await WaitFor(() => One<Button>("SendReplyButton").Command is { } send && send.CanExecute(null), "Reply to be ready");
            Invoke("SendReplyButton");
            await WaitFor(() => turns.Items.Count == count + 2, "your reply and the answer in the conversation");
            await WaitFor(() => EndInView(view), "the end still in view after the answer");
            var scroller = (ScrollViewer)All(view).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "DetailsScroller");
            // The answer can still be settling and pull the view back to its end on a slow machine: scroll up again until it stays.
            await WaitFor(() =>
            {
                if (scroller.VerticalOffset >= 1) scroller.ChangeView(null, 0, null, disableAnimation: true);
                return scroller.VerticalOffset < 1 && !view.FollowsEnd;
            }, "the view scrolled up to read");
            await TypeReplyAsync("And on the phone too.");
            await WaitFor(() => One<Button>("SendReplyButton").Command is { } send && send.CanExecute(null), "Reply to be ready again");
            Invoke("SendReplyButton");
            await WaitFor(() => turns.Items.Count == count + 4, "the next answer in the conversation");
            await Task.Delay(500);
            Same(scroller.VerticalOffset < 1, true, "the view left where you were reading");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("A session stopped on you holds no slot, so archiving it leaves the pills as they were", async () =>
        {
            // Only an agent at work holds a slot; a session at work can't be archived, and the core tests cover the host
            // giving an archived session's slot back.
            await WaitFor(() => PillFree("Start") == "4 free" && DotName("Start", 0) == "Start slot 1 of 6: running, Arrow keys move between cards", "Start 2 of 6");
            InvokeCard("Publish the relay image");
            await WaitFor(() => IsShown("ArchiveButton") && One<Button>("ArchiveButton") is { Command: { } a } b && a.CanExecute(b.CommandParameter), "Archive");
            Invoke("ArchiveButton");
            await WaitFor(() => !VisibleCards().Any(b => b.DataContext is CardView { Title: "Publish the relay image" }), "the card off the board");
            await Task.Delay(300);
            Same(PillFree("Start") + ", " + PillFree("Auto") + ", " + PillFree("Long"), "4 free, 1 free, 2 free", "the pills after archiving a session stopped on you");
            Same(DotName("Start", 0), "Start slot 1 of 6: running, Arrow keys move between cards", "the session at work, keeping its slot");
            await Board().RestoreCard("s12", CancellationToken.None);
            await WaitFor(() => VisibleCards().Any(b => b.DataContext is CardView { Title: "Publish the relay image" }), "the card back on the board");
            Same(PillFree("Start"), "4 free", "the Start pill once the card is back");
        });

        await Check("Shelving a session moves its slot from Start to Long, and putting it back moves it back", async () =>
        {
            await WaitFor(() => VisibleCards().Any(b => b.DataContext is CardView { Title: "Arrow keys move between cards" }), "the card on the board");
            InvokeCard("Arrow keys move between cards");
            await WaitFor(() => IsShown("ShelveButton") && One<Button>("ShelveButton") is { Command: { } shelve } b && shelve.CanExecute(b.CommandParameter), "Shelve in its details");
            Invoke("ShelveButton");
            await WaitFor(() => PillFree("Start") == "5 free" && PillFree("Long") == "1 free", "the slot moved from Start to Long");
            await WaitFor(() => !DotTaken("Start", 0), "the Start slot it left, free");
            await WaitFor(() => DotName("Long", 2) == "Long slot 3 of 4: running, Arrow keys move between cards", "its new Long dot: " + "Long slot 3 of 4: running, Arrow keys move between cards");
            Expect(Text("ShelfText"), "Shelf (3)");
            await Shot("slot-pools-shelved", "CapacityStrip");
            await OpenSlotMenuAsync(Dots("Long")[2]);
            await PickSlotMenuItemAsync("SlotActionOpenInDeck");
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("UnshelveButton"), "its details, with Put back");
            await WaitFor(() => One<Button>("UnshelveButton") is { Command: { } back } b && back.CanExecute(b.CommandParameter), "Put back to be ready");
            Invoke("UnshelveButton");
            await WaitFor(() => PillFree("Start") == "4 free" && PillFree("Long") == "2 free", "the slot back in Start");
            await WaitFor(() => DotName("Start", 0) == "Start slot 1 of 6: running, Arrow keys move between cards", "back in its own Start slot: " + "Start slot 1 of 6: running, Arrow keys move between cards");
            if (IsShown("CloseDetailsButton"))
            {
                Invoke("CloseDetailsButton");
                await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
            }
        });

        await Check("More sessions in a pool than its slots show as that pill's overflow, with a warning that names the pool", async () =>
        {
            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("SaveLimitsButton").Command is { } save && save.CanExecute(null), "Autopilot");
            await TypeLimitAsync("MaxAutoBox", "1");
            Invoke("SaveLimitsButton");
            await WaitFor(() => Text("SlotsText").StartsWith("Auto 2 of 1 · Start 2 of 6 · Long 2 of 4", StringComparison.Ordinal), "the Auto size to be one");
            Invoke("AutopilotBackButton");
            await WaitFor(() => Dots("Auto").Count == 1 && PillOver("Auto") == "+ 1 over", "one Auto dot and one over");
            await WaitFor(() => IsShown("HousekeepingWarning") && Text("HousekeepingWarning") == "2 Autopilot sessions are running, more than the 1 Auto slots you allow. New Autopilot work waits for a free slot until fewer run.",
                "the warning, naming the pool");
            Same(Find("CapacityOverflow").Count(), 1, "one overflow mark, on the Auto pill only");
            Same(PillOver("Start") + PillOver("Long"), "", "an overflow on the other pills");
            Same(PillFree("Start"), "4 free", "Start's room, untouched by Auto running over");
            Same(AutomationProperties.GetName(Pill("Auto")), "Auto slots: all 1 in use, and 1 more running over the limit", "the Auto pill's name");
            await WaitFor(() => Find("CardOverLimit").Count() == 1 && Find("CardSlot").Count() == 3, "one card over the limit and three in a slot");
            Same(((CardView)Find("CardOverLimit").First().DataContext).SlotText, "Over the limit", "what the card over the limit says");
            await Shot("slot-pools-overflow", "CapacityStrip");
            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("SaveLimitsButton").Command is { } save && save.CanExecute(null), "Autopilot again");
            await TypeLimitAsync("MaxAutoBox", "3");
            Invoke("SaveLimitsButton");
            await WaitFor(() => Text("SlotsText").StartsWith("Auto 2 of 3", StringComparison.Ordinal), "the Auto size to be three again");
            Invoke("AutopilotBackButton");
            await WaitFor(() => PillFree("Auto") == "1 free" && !IsShown("CapacityOverflow"), "the Auto pill back to three slots");
        });

        await Check("The pills fit a phone, wrapping onto another row", async () =>
        {
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("CapacityStrip") && Dots("Start").Count == 6 && Dots("Auto").Count == 3, "the pills at phone width");
            await Task.Delay(300);
            var width = ((FrameworkElement)window.Content!).ActualWidth;
            var off = Find("CapacityDot").Concat(Find("CapacityFree")).Concat(Find("CapacityPill"))
                .Where(e => e.ActualWidth <= 0 || e.TransformToVisual(window.Content!).TransformPoint(new Windows.Foundation.Point(e.ActualWidth, 0)).X > width + 1)
                .Select(e => e is Control c ? Describe(c) : AutomationProperties.GetName(e)).ToList();
            Same(string.Join(", ", off), "", "parts of the pills off a phone-wide screen");
            await Shot("slot-pools-phone");
            await ResizeAsync(1440, 900);
        });

        await Check("A long conversation opens at its latest turns, and shows the earlier ones when asked", async () =>
        {
            InvokeCard("Keep unchanged cards on screen when the board updates");
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("ShowEarlierButton"), "the latest turns, with Show earlier");
            var view = DetailsViews(window).First();
            var conversation = One<Controls.ConversationView>("DetailsConversation");
            Same(conversation.Count.Shown, Controls.ConversationView.PageSize, "turns built at first");
            Same(conversation.Count.All > Controls.ConversationView.PageSize, true, "a long conversation");
            await WaitFor(() => EndInView(view), "the end of the long conversation in view");
            await Shot("conversation-show-earlier", "ShowEarlierButton");
            Invoke("ShowEarlierButton");
            await WaitFor(() => conversation.Count.Shown == conversation.Count.All && !IsShown("ShowEarlierButton"), "every turn, once asked");
            Same(Find("YouBubble").Count(), 21, "every prompt of the long session");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("A table in an agent's reply is a table: a header row, aligned columns, its cells' markdown, and a wide one scrolls sideways in its own box while the conversation scrolls on", async () =>
        {
            await ResizeAsync(1440, 900);
            InvokeCard("Focus the board on one scope");
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("MarkdownTable"), "the table in the conversation");
            var view = DetailsViews(window).First();
            var turns = One<ItemsControl>("ConversationTurns");
            var scroller = One<ScrollViewer>("MarkdownTable");
            var grid = (Grid)scroller.Content;
            await WaitFor(() => grid.ActualWidth > 0 && scroller.ActualWidth > 0, "the table laid out");

            // A grid of cells, never the lines of pipes it was written as.
            Same((grid.ColumnDefinitions.Count, grid.RowDefinitions.Count), (6, 4), "the table's columns and rows (header and three rows)");
            Same(AutomationProperties.GetName(scroller), "Table, 6 columns, 3 rows", "the table's name for a screen reader");
            var texts = All(turns).OfType<TextBlock>().ToList();
            Same(texts.Any(t => t.Text.Contains("|---", StringComparison.Ordinal) || t.Text.Contains("|:--", StringComparison.Ordinal) || t.Text.TrimStart().StartsWith('|')), false, "raw table lines in the conversation");
            TextBlock Cell(int row, int column) => grid.Children.OfType<Border>()
                .Single(b => Grid.GetRow(b) == row && Grid.GetColumn(b) == column).Child as TextBlock ?? throw new UiCheckFailed("A cell with no text.");
            Same(Cell(0, 0).Text, "Scope", "the first header cell");
            Same(Cell(0, 0).FontWeight.Weight >= 600, true, "the header row set apart");
            Same((Cell(1, 1).TextAlignment, Cell(1, 2).TextAlignment, Cell(1, 0).TextAlignment), (TextAlignment.Center, TextAlignment.Right, TextAlignment.Left), "columns aligned as their separator says");
            Same(Cell(1, 3).Inlines.OfType<Microsoft.UI.Xaml.Documents.Run>().Any(r => r.Text == "board.json" && r.FontFamily.Source.Contains("Mono", StringComparison.Ordinal)), true, "inline code in a cell");
            Same(Cell(3, 4).Inlines.OfType<Microsoft.UI.Xaml.Documents.Hyperlink>().Any(), true, "a link in a cell");

            // Long cells wrap at a sensible width; the table is wider than the message, so it scrolls inside its own box.
            var wide = Cell(1, 4);
            Same(wide.ActualWidth <= Controls.MarkdownView.CellMaxWidth + 0.5, true, $"a long cell kept to {Controls.MarkdownView.CellMaxWidth} wide ({wide.ActualWidth:0})");
            Same(wide.ActualHeight > Cell(0, 4).ActualHeight * 1.5, true, $"a long cell wrapped over lines ({wide.ActualWidth:0}x{wide.ActualHeight:0} against the header's {Cell(0, 4).ActualWidth:0}x{Cell(0, 4).ActualHeight:0}, box {scroller.ActualWidth:0}, grid {grid.ActualWidth:0})");
            var box = (FrameworkElement)scroller.Parent;
            Same(Left(box, turns) + box.ActualWidth <= turns.ActualWidth + 1, true, $"the table's box inside the conversation ({Left(box, turns) + box.ActualWidth:0} of {turns.ActualWidth:0})");
            Same(scroller.ScrollableWidth > 0, true, "a wide table that scrolls sideways");
            Same(scroller.IsTabStop, true, "a wide table reached by keyboard, to scroll with the arrow keys");

            // The conversation scrolls to the table; the table scrolls on its own, and the conversation stays put.
            var details = (ScrollViewer)All(view).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "DetailsScroller");
            details.ChangeView(null, 0, null, disableAnimation: true);
            await ScrollSettledAsync(details, "the conversation scrolled to the top");
            box.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await ScrollSettledAsync(details, "the conversation scrolled to the table");
            var top = box.TransformToVisual(details).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            Same(details.VerticalOffset > 0 && top >= -1 && top < details.ActualHeight, true, $"the conversation scrolled down to the table (at {top:0})");
            await Shot("conversation-wide-table", "MarkdownTable");
            var page = details.VerticalOffset;
            var last = Cell(3, 5);
            Same(last.TransformToVisual(scroller).TransformPoint(new Windows.Foundation.Point(last.ActualWidth, 0)).X > scroller.ActualWidth, true, "the last column beyond the box before scrolling");
            scroller.ChangeView(scroller.ScrollableWidth, null, null, disableAnimation: true);
            await WaitFor(() => scroller.HorizontalOffset >= scroller.ScrollableWidth - 1, "the table scrolled to its last column");
            Same(last.TransformToVisual(scroller).TransformPoint(new Windows.Foundation.Point(last.ActualWidth, 0)).X <= scroller.ActualWidth + 1, true, "the last column in view after scrolling");
            Same(Math.Abs(details.VerticalOffset - page) < 1 && details.HorizontalOffset < 1, true, "the conversation left where it was");
            await Shot("conversation-wide-table-scrolled");
            var nameless = All(turns).OfType<Control>().Where(c => IsInteractive(c) && IsVisible(c) && !IsPartOfAnother(c) && !HasName(c)).Select(Describe).ToList();
            Same(nameless.Count, 0, $"controls with no name in the conversation ({string.Join(", ", nameless)})");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("The conversation reads the same on a phone: bubbles on the right, the end in view on open", async () =>
        {
            await ResizeAsync(420, 860);
            InvokeCard("Feed panel beside the board");
            await WaitFor(() => IsShown("DetailsPanel") && Find("YouBubble").Any() && Find("ToolRunButton").Any(), "the conversation at phone width");
            var view = DetailsViews(window).First();
            await WaitFor(() => EndInView(view), "the end of the conversation in view on open");
            var turns = One<ItemsControl>("ConversationTurns");
            var bubble = Find("YouBubble").Last();
            Same(Math.Abs(Left(bubble, turns) + bubble.ActualWidth - turns.ActualWidth) < 2, true, "your prompt against the right edge");
            Same(turns.ActualWidth <= 420, true, "the conversation inside the screen");
            Same(Find("TurnNote").Any(n => All(n).OfType<TextBlock>().Any(t => t.Text == "Waiting for you")), true, "the wait as a quiet note");
            NoNameless("the conversation on a phone");
            await Shot("conversation-phone");
            await ResizeAsync(1440, 900);

            // In the other theme the bubble takes that theme's colours.
            if (!SystemDisplay.Current.HighContrast)
            {
                var root = (FrameworkElement)window.Content!;
                var before = root.ActualTheme;
                await WaitFor(() => Find("YouBubble").Any(), "the conversation beside the board");
                var colour = ((Microsoft.UI.Xaml.Media.SolidColorBrush)((Border)Find("YouBubble").Last()).Background).Color;
                Invoke("ThemeToggleButton");
                await WaitFor(() => root.ActualTheme != before, "the theme to switch");
                await WaitFor(() => ((Microsoft.UI.Xaml.Media.SolidColorBrush)((Border)Find("YouBubble").Last()).Background).Color != colour, "the bubble in the other theme's colours");
                await Shot("conversation-other-theme");
                Invoke("ThemeToggleButton");
                await WaitFor(() => root.ActualTheme == before, "the theme to switch back");
            }

            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("The conversation reads the same in the details' own window, with its end in view", async () =>
        {
            var pops = PopOutWindows.Current ?? throw new UiCheckFailed("No pop-out windows on this desktop.");
            InvokeCard("Publish the relay image");
            await WaitFor(() => IsShown("DetailsPanel") && One<Button>("PopOutDetailsButton").Command is { } c && c.CanExecute("details"), "the details beside the board");
            Invoke("PopOutDetailsButton");
            await WaitFor(() => pops.Open.ContainsKey("details") && !IsShown("DetailsPanel"), "the details in a window of their own");
            var other = pops.Open["details"];
            await WaitFor(() => In(other).Any(e => AutomationProperties.GetAutomationId(e) == "YouBubble")
                && In(other).Any(e => AutomationProperties.GetAutomationId(e) == "ToolRunButton"), "the conversation there");
            var view = DetailsViews(other).First();
            await WaitFor(() => EndInView(view), "the end of the conversation in view there");
            await Shot("conversation-popped-out", root: other.Content);
            pops.Close("details");
            await WaitFor(() => !pops.Open.ContainsKey("details"), "the details window to close");
            await WaitFor(() => pops.Saved.Windows.Count == 0, "the window forgotten");
        });

        await Check("A finished session is reviewed in the app, also at phone width: diff, approve and merge, send back", async () =>
        {
            InvokeCard("Turn a ticket into agent work");
            await WaitFor(() => IsShown("ReviewSection") && Text("ReviewSummary") == "+64 \u22123 in 3 files, against origin/main", "the changes to review");
            Expect(Text("ReviewPullRequest"), "PR #26", "checks passed", "approved");
            Same(One<ItemsControl>("ReviewFiles").Items.Count, 3, "files in the review");
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("ReviewSection") && IsShown("ApproveAndMergeButton"), "the review at phone width");
            await Shot("review-phone", "ReviewSection");
            await ResizeAsync(1440, 900);
            await WaitFor(() => One<Button>("ApproveAndMergeButton") is { Command: { } merge } b && merge.CanExecute(b.CommandParameter), "Approve and merge to be ready");
            Invoke("ApproveAndMergeButton");
            await WaitFor(() => Text("ActionMessage").StartsWith("Merged example/agent-deck#26", StringComparison.Ordinal), "the pull request to be merged");
            await TypeReplyAsync("Name the branch after the ticket's key in lower case.");
            await WaitFor(() => One<Button>("SendBackButton").Command is { } back && back.CanExecute(null), "Send back to be ready");
            Invoke("SendBackButton");
            await WaitFor(() => Text("ActionMessage").StartsWith("Sent", StringComparison.Ordinal), "the work to go back to its agent");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("A card opens in Claude Desktop, and one it can't take is offered a terminal", async () =>
        {
            Press(Find("CardOpenButton").OfType<Button>().First(b => ((CardView)b.DataContext).Title == "Arrow keys move between cards"));
            await WaitFor(() => Text("StopAllMessage").StartsWith("Opened", StringComparison.Ordinal), "the session to open");
            Press(Find("CardOpenButton").OfType<Button>().First(b => ((CardView)b.DataContext).Title == "Publish the roadmap page"));
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("ResumeInTerminalButton"), "its details, offering a terminal");
            Invoke("ResumeInTerminalButton");
            await WaitFor(() => !IsShown("ResumeInTerminalButton"), "the terminal to be used");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("Notifications have a dock of their own: docked right or bottom, folded, or on a phone, they never cover the board, the feed or the details", async () =>
        {
            await ResizeAsync(1440, 900);
            await ClearNotificationsAsync();
            InvokeCard("Keep tokens in the system's secure store");
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("ReplyBox") && IsShown("SendReplyButton"), "the details with a reply box");
            var board = ((BoardViewModel)One<FrameworkElement>("DetailsPanel").DataContext).Model;
            var waiting = ((CardView)VisibleCards().First(b => b.DataContext is CardView { Title: "Keep tokens in the system's secure store" }).DataContext).Id;
            board.Notices.Stack.Add([
                new DeckNotification("ui-check-1", NotificationKind.Finished, "A check: first", "Laid out so it never covers the details.", DateTimeOffset.Now),
                new DeckNotification("ui-check-2", NotificationKind.NeedsYou, "A check: waits for you", "With what you can do from it.", DateTimeOffset.Now, waiting),
            ]);

            // Docked at the right, beside the open details: the board and the details make room for it.
            await WaitFor(() => IsShown("NotificationDockRight") && Find("NotificationCard").Count() == 2, "two notifications docked at the right");
            await WaitFor(() => IsShown("NotificationGoAheadButton") && IsShown("NotificationStopHereButton") && IsShown("NotificationOpenButton")
                && Find("NotificationDismissButton").Count() == 2 && IsShown("NotificationsClearAllButton"), "each notification's actions, and Clear all");
            await ExpectNothingCovered("docked at the right, beside the details");
            await Shot("notification-dock-right");

            // Docked at the bottom: under the board, the feed and the details, side by side.
            Invoke("NotificationDockFlipButton");
            await WaitFor(() => IsShown("NotificationDockBottom") && !IsShown("NotificationDockRight") && Find("NotificationCard").Count() == 2, "the dock at the bottom");
            await ExpectNothingCovered("docked at the bottom");
            await Shot("notification-dock-bottom");

            // Folded to a strip with a count; a new one makes the count stand out, and the choice is kept.
            Invoke("NotificationDockCollapseButton");
            await WaitFor(() => IsShown("NotificationDockExpandButton") && !Find("NotificationCard").Any() && !IsShown("NotificationNewBadge"), "the dock folded to a strip");
            board.Notices.Stack.Add([new DeckNotification("ui-check-3", NotificationKind.Failed, "A check: third", "Comes while the dock is folded.", DateTimeOffset.Now)]);
            await WaitFor(() => Text("NotificationCount") == "3" && IsShown("NotificationNewBadge"), "the count, marked new");
            await ExpectNothingCovered("folded at the bottom");
            await Shot("notification-dock-folded-bottom");
            // The dock saves in the background; on a slow machine the save can land after the strip shows.
            var saved = new NotificationDockSettings();
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (DateTime.UtcNow < until)
            {
                saved = await board.Settings.LoadAsync(NotificationDockSettings.Section, new NotificationDockSettings(), CancellationToken.None);
                if (saved.Edge == NotificationDockSettings.Bottom && !saved.Expanded)
                {
                    break;
                }

                await Task.Delay(100);
            }

            Same((saved.Edge, saved.Expanded), (NotificationDockSettings.Bottom, false), "dock edge and state kept in the settings");

            Invoke("NotificationDockExpandButton");
            await WaitFor(() => Find("NotificationCard").Count() == 3 && !IsShown("NotificationNewBadge"), "the dock open again, nothing new");
            Invoke("NotificationDockFlipButton");
            Invoke("NotificationDockCollapseButton");
            await WaitFor(() => IsShown("NotificationDockRight") && IsShown("NotificationDockExpandButton") && !Find("NotificationCard").Any(), "the strip at the right");
            await ExpectNothingCovered("folded at the right");
            await Shot("notification-dock-folded-right");
            Invoke("NotificationDockExpandButton");
            await WaitFor(() => Find("NotificationCard").Count() == 3, "the dock at the right, open");

            if (!SystemDisplay.Current.HighContrast)
            {
                var root = (FrameworkElement)window.Content!;
                var before = root.ActualTheme;
                Invoke("ThemeToggleButton");
                await WaitFor(() => root.ActualTheme != before, "the theme to switch");
                await ExpectNothingCovered("in the other theme");
                await Shot("notification-dock-dark");
                Invoke("ThemeToggleButton");
                await WaitFor(() => root.ActualTheme == before, "the theme to switch back");
            }

            // On a phone: the details are a page, and the notifications a strip under it that opens a sheet.
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("ReplyBox") && IsShown("PhoneNotificationsButton") && !Find("NotificationCard").Any(),
                "the details page, with the notifications folded to a strip under it");
            await ExpectNothingCovered("on a phone, under the details page");
            await Shot("notification-dock-phone-details");
            Invoke("PhoneNotificationsButton");
            await WaitFor(() => Find("NotificationCard").Count() == 3 && IsShown("ReplyBox"), "the sheet open under the details page");
            await ExpectNothingCovered("on a phone, the sheet open under the details page");
            await Shot("notification-dock-phone-sheet");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel") && Find("NotificationCard").Count() == 3, "the board, with the sheet still open");
            await ExpectNothingCovered("on a phone, under the board");

            Invoke("NotificationsClearAllButton");
            await WaitFor(() => !IsShown("NotificationDockPhone") && !Find("NotificationCard").Any(), "Clear all to empty the dock");
            await ResizeAsync(1440, 900);
            await WaitFor(() => !IsShown("NotificationDockRight") && !IsShown("NotificationDockBottom"), "no dock without a notification");
        });

        await Check("The Feed column lists open tickets with no session, mail that needs you and teammates' messages, with filters", async () =>
        {
            // Two of the seven sample tickets have sessions on the board (DECK-23 by its branch, DECK-26 by its link);
            // the two sample emails need you; two of the three teammates' conversations are your turn; one of the two
            // GitHub issues is assigned to you.
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 12, "five tickets, two emails, three conversations and two issues");
            Same(Text("FeedCount"), "12", "in the Feed's count");
            var items = One<ItemsControl>("FeedItems").Items.Cast<FeedItem>().ToList();
            Same(items.Any(i => i.Key is "DECK-23" or "DECK-26"), false, "tickets with a session in the Feed");
            Same(items.Count(i => i.Source == "Outlook"), 2, "emails in the Feed");
            Same(items.Count(i => i.Source == "Team" && i.Status == "Your turn"), 2, "conversations waiting on you");
            Invoke("FeedFilterMine");
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 7, "what is yours: two tickets, two emails, two conversations, one issue");
            Invoke("FeedFilterChanged");
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 10, "the ten that changed this week");
            Invoke("FeedFilterAll");
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 12, "everything waiting again");
        });

        await Check("The search box, a source and Unread only narrow the Feed", async () =>
        {
            One<TextBox>("SearchBox").Text = "relay";
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Cast<FeedItem>().All(i => FeedSearch.Matches(i, "relay"))
                && One<ItemsControl>("FeedItems").Items.Count == 1, "the one feed item about the relay");
            One<TextBox>("SearchBox").Text = "";
            await PickFeedSourceAsync("Outlook");
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 2, "the two emails");
            await PickFeedSourceAsync(FeedSourceChoice.AllName);
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 12, "every source again");
            One<CheckBox>("FeedUnreadOnly").IsChecked = true;
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count is > 0 and < 12
                && One<ItemsControl>("FeedItems").Items.Cast<FeedItem>().All(i => i.IsUnread), "only the unread items");
            One<CheckBox>("FeedUnreadOnly").IsChecked = false;
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 12, "everything again");
        });

        await Check("A feed item can be acted on where it appears: moved in its source, and dismissed here", async () =>
        {
            // The key opens the ticket in its source.
            var keyLink = Find("FeedKeyLink").OfType<HyperlinkButton>().FirstOrDefault(b => b.DataContext is FeedItem { Key: "DECK-44" })
                ?? throw new UiCheckFailed("No link on the key DECK-44.");
            Same(keyLink.NavigateUri is not null && keyLink.NavigateUri == ((FeedItem)keyLink.DataContext).Link, true, "the key linked to its ticket");
            Press(Find("FeedActButton").OfType<Button>().First(b => b.DataContext is FeedItem { Key: "DECK-44" }));
            await WaitFor(() => IsShown("ActPanel") && Find("ActStatusButton").Any(), "the actions for DECK-44");
            Press(Find("ActStatusButton").OfType<Button>().First(b => b.DataContext is "In Progress"));
            await WaitFor(() => Text("ActMessage").StartsWith("Moved DECK-44 to In Progress", StringComparison.Ordinal), "the ticket to move");
            Invoke("DismissButton");
            await WaitFor(() => !IsShown("ActPanel"), "the panel to close");
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Count == 11, "the dismissed ticket out of the Feed");
        });

        await Check("A card on the Shelf stays off the board, says when it needs you, and comes back with one click", async () =>
        {
            // Two long-lasting sample sessions are on the Shelf from the start.
            Press(Find("CardShelveButton").OfType<Button>().First(b => b.DataContext is CardView { Title: "Publish the relay image" }));
            await WaitFor(() => VisibleCards().Count == 11, "the card off the board");
            Expect(Text("ShelfText"), "Shelf (3 · 1 needs you)");
            Expect(Text("BoardSummary"), "3 needs you");
            Invoke("ShelfButton");
            await WaitFor(() => IsShown("ShelfPanel") && IsShown("ShelfNeedsYou"), "the Shelf, showing it needs you");
            Press(Find("ShelfPutBackButton").OfType<Button>().First(b => b.CommandParameter is "s12"));
            await WaitFor(() => Text("ShelfText") == "Shelf (2)", "the card off the Shelf");
            Invoke("CloseShelfButton");
            await WaitFor(() => !IsShown("ShelfPanel"), "the Shelf to close");
            await WaitFor(() => VisibleCards().Count == 12, "the card back on the board");
        });

        await Check("The approvals inbox lists the waiting steps, most urgent first", async () =>
        {
            Expect(Text("InboxText"), "(2)");
            Invoke("InboxButton");
            await WaitFor(() => IsShown("InboxPanel"), "the inbox");
            var list = One<ItemsControl>("ApprovalList");
            await WaitFor(() => list.Items.Count == 2, "two approvals");
            Same(((Approval)list.Items[0]).Request.StartsWith("git push", StringComparison.Ordinal), true, "the push first");
            Invoke("CloseInboxButton");
            await WaitFor(() => !IsShown("InboxPanel"), "the inbox to close");
        });

        await Check("Autopilot lists the trigger rules, off until turned on, and a rule can be added and removed", async () =>
        {
            Invoke("AutopilotButton");
            await WaitFor(() => Find("AutopilotBackButton").Any() && One<Button>("AutopilotBackButton").Command is { } back && back.CanExecute(null), "Autopilot");
            await WaitFor(() => Text("TriggersText").StartsWith("Triggers are off", StringComparison.Ordinal), "triggers to be off");
            await WaitFor(() => One<ItemsControl>("RuleList").Items.Count == 2, "the two sample rules");
            await Shot("autopilot-triggers");
            One<TextBox>("RuleFilterBox").Text = "key:DECK billing";
            await WaitFor(() => Text("NewRuleText").Contains("billing", StringComparison.Ordinal), "the new rule to read as typed");
            await WaitFor(() => One<Button>("AddRuleButton").Command is { } add && add.CanExecute(null), "Add rule to be ready");
            Invoke("AddRuleButton");
            await WaitFor(() => One<ItemsControl>("RuleList").Items.Count == 3, "the new rule");
            Expect(((TriggerRule)One<ItemsControl>("RuleList").Items[2]).Summary, "billing", "Read and summarize first");
            Press(Find("RemoveRuleButton").OfType<Button>().Last());
            await WaitFor(() => One<ItemsControl>("RuleList").Items.Count == 2, "the rule to go");
            Invoke("AutopilotBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
        });

        await Check("A new ticket with the start label starts an agent on its own, which ends with a report", async () =>
        {
            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("ToggleTriggersButton").Command is { } toggle && toggle.CanExecute(null), "Autopilot");
            Invoke("ToggleTriggersButton");
            await WaitFor(() => Text("TriggersText").StartsWith("Triggers are on", StringComparison.Ordinal), "triggers to be on");
            Invoke("SimulateTicketButton");
            await WaitFor(() => One<ItemsControl>("RecentList").Items.Cast<AutopilotEvent>().Any(e => e.Kind == AutopilotEvent.Started), "the autopilot to start it");
            Invoke("ToggleTriggersButton");
            await WaitFor(() => Text("TriggersText").StartsWith("Triggers are off", StringComparison.Ordinal), "triggers to be off again");
            Invoke("AutopilotBackButton");
            await WaitFor(() => VisibleCards().Count == 13, "the new card on the board");
            await WaitFor(() => Find("CardTrigger").Any(e => e.DataContext is CardView { Trigger: "Started on its own from DECK-61" }), "the card to say how it started");
            // The Autopilot started it, so it takes the last Auto slot, not one of yours.
            await WaitFor(() => Dots("Auto").Any(d => AutomationProperties.GetName(d).EndsWith(", Show the daily spend in the header", StringComparison.Ordinal))
                && PillFree("Auto") == "0 free", "the new session in the last Auto slot");
            Same(Dots("Start").Any(d => AutomationProperties.GetName(d).EndsWith(", Show the daily spend in the header", StringComparison.Ordinal)), false,
                "the Autopilot's session in a Start slot");
            Same(VisibleCards().Select(b => (CardView)b.DataContext).Single(c => c.Title == "Show the daily spend in the header").SlotText, "Auto 3 of 3", "the new card's slot");
            // It stops at its push, a step it never takes without you: the inbox has it first, marked.
            Invoke("InboxButton");
            await WaitFor(() => IsShown("InboxPanel") && One<ItemsControl>("ApprovalList").Items.Count == 3, "the push in the inbox");
            var push = (Approval)One<ItemsControl>("ApprovalList").Items[0];
            Same(push.Guard, "Push", "guard on the first approval");
            await WaitFor(() => Text("InboxText").Contains("(3)", StringComparison.Ordinal), "the Inbox button to count three");
            await WaitFor(() => Find("ApprovalGuard").Any(), "the guard on the approval");
            await Shot("inbox-never-without-you");
            Button ApprovePush() => Find("ApproveButton").OfType<Button>().First(b => b.CommandParameter is string id && id == push.Id);
            await WaitFor(() => ApprovePush() is { Command: { } approve } button && approve.CanExecute(button.CommandParameter), "Approve to be ready");
            Press(ApprovePush());
            await WaitFor(() => One<ItemsControl>("ApprovalList").Items.Count == 2, "the push to be approved");
            Invoke("CloseInboxButton");
            await WaitFor(() => !IsShown("InboxPanel"), "the inbox to close");
            await WaitFor(() => Find("CardReport").Any(e => e.DataContext is CardView { ReportText: "Ready to ship" }), "its report");
            await Shot("card-started-on-its-own");
        });

        await Check("The details title keeps a line on its own, with every button in view, beside the board and on a phone", async () =>
        {
            // The card the check above started has the most buttons, being finished in a worktree: Pop out, Shelve, Open,
            // Tidy up and archive, Archive. The window is made wide enough for the details to open beside the board.
            await ResizeAsync(1440, 900);
            InvokeCard("Show the daily spend in the header");
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("TidyUpButton") && IsShown("ArchiveButton"), "the details, with their buttons");
            await WaitFor(DetailsHeaderFits, "the title on one line, and the buttons inside the panel");
            await Shot("details-header-beside");
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("DetailsPanel") && DetailsHeaderFits(), "the title on one line at phone width, and the buttons on screen");
            await Shot("details-header-phone");
            await ResizeAsync(1440, 900);
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        await Check("A ticket to summarize is read first, then waits for your go-ahead", async () =>
        {
            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("ToggleTriggersButton").Command is { } toggle && toggle.CanExecute(null), "Autopilot");
            Invoke("ToggleTriggersButton");
            await WaitFor(() => Text("TriggersText").StartsWith("Triggers are on", StringComparison.Ordinal), "triggers to be on");
            Invoke("SimulateSummaryButton");
            await WaitFor(() => One<ItemsControl>("RecentList").Items.Cast<AutopilotEvent>().Any(e => e.Kind == AutopilotEvent.Summarizing), "the autopilot to start reading it");
            Invoke("ToggleTriggersButton");
            await WaitFor(() => Text("TriggersText").StartsWith("Triggers are off", StringComparison.Ordinal), "triggers to be off again");
            Invoke("AutopilotBackButton");
            await WaitFor(() => Find("CardReport").Any(e => e.DataContext is CardView { ReportText: "Findings to read", Trigger: "Summarizing DECK-62 for you" }), "its summary");
            await WaitFor(() => VisibleCards().Any(b => b.DataContext is CardView { Title: "Approvals inbox at phone width", WaitText: "Needs a decision" }), "its card to say it needs a decision");
            await Shot("why-each-session-needs-you");
            Same(VisibleCards().Any(b => b.DataContext is CardView { Title: "Screenshots for the README", WaitText: "Your turn" }), true, "\u201CYour turn\u201D only when nothing more is known");
            InvokeCard("Approvals inbox at phone width");
            await WaitFor(() => IsShown("GoAheadButton") && One<Button>("GoAheadButton") is { Command: { } go } button && go.CanExecute(button.CommandParameter), "Go ahead in its details");
            await Shot("summary-waits-for-go-ahead");
            Invoke("GoAheadButton");
            await WaitFor(() => Text("ActionMessage").StartsWith("Go ahead", StringComparison.Ordinal), "the go-ahead to be sent");
            await WaitFor(() => !IsShown("GoAheadButton"), "Go ahead to leave once given");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");
        });

        var lastSessionStarted = DateTime.UtcNow;
        await Check("Work beyond the agent limit waits for a free slot, and starts when there is room", async () =>
        {
            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("SaveLimitsButton").Command is { } save && save.CanExecute(null), "Autopilot");
            await WaitFor(() => Text("SlotsText").Contains(" of 3 · ", StringComparison.Ordinal), "the sample Auto size of three");
            await TypeLimitAsync("MaxAutoBox", "1");
            Invoke("SaveLimitsButton");
            await WaitFor(() => Text("SlotsText").Contains(" of 1 · ", StringComparison.Ordinal), "the Auto size to be one");
            Invoke("ToggleTriggersButton");
            await WaitFor(() => Text("TriggersText").StartsWith("Triggers are on", StringComparison.Ordinal), "triggers to be on");
            Invoke("SimulateTicketButton");
            await WaitFor(() => Text("SlotsText").Contains("1 waiting for a free slot", StringComparison.Ordinal), "the new work to wait");
            Invoke("ToggleTriggersButton");
            await WaitFor(() => Text("TriggersText").StartsWith("Triggers are off", StringComparison.Ordinal), "triggers to be off again");
            Invoke("AutopilotBackButton");
            await WaitFor(() => VisibleCards().Any(b => b.DataContext is CardView { Detail: "Waiting for a free slot" }), "a card waiting for a free slot");
            await Shot("waiting-for-a-free-slot");
            Invoke("AutopilotButton");
            await WaitFor(() => One<Button>("SaveLimitsButton").Command is { } save && save.CanExecute(null), "Autopilot again");
            await TypeLimitAsync("MaxAutoBox", "12");
            Invoke("SaveLimitsButton");
            await WaitFor(() => Text("SlotsText").Contains(" of 12 · ", StringComparison.Ordinal), "the Auto size to be twelve");
            await WaitFor(() => !Text("SlotsText").Contains("waiting for a free slot", StringComparison.Ordinal), "the waiting work to start");
            lastSessionStarted = DateTime.UtcNow;
            Invoke("AutopilotBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
        });

        await Check("Cards show what their session cost; Autopilot shows today's spend and what never happens without you", async () =>
        {
            await WaitFor(() => Find("CardAgent").Any(e => e is TextBlock { Text: "$0.62 · Claude Code" }), "the cost on a card");
            Invoke("AutopilotButton");
            await WaitFor(() => Text("SpendText").StartsWith("Today: $", StringComparison.Ordinal) && Text("SpendText").Contains("of $25.00", StringComparison.Ordinal), "today's spend against the limit");
            await WaitFor(() => Text("GuardrailsText").StartsWith("Push, Deploy, Send email, Delete data always stop for your approval in unattended sessions", StringComparison.Ordinal)
                && One<ItemsControl>("GuardList").Items.Count == 4, "the four actions that never happen without you");
            await Shot("autopilot-limits-and-spend", "LimitsSection");
            await Shot("autopilot-never-without-you", "GuardrailsSection");
            Invoke("AutopilotBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
        });

        await Check("Settings opens and goes back", async () =>
        {
            // The back command arrives with the page's DataContext, a moment after the button appears.
            await OpenPageAsync("SettingsButton", "SettingsBackButton", "Settings to be ready");
            await WaitFor(() => IsShown("OutlookConnection") && IsShown("SignInOutlookButton"), "the Outlook connection, ready to sign in");
            // The connections' state is read a moment after the page shows.
            await WaitFor(() => Text("OutlookStatus").Contains("Not connected", StringComparison.Ordinal), "Outlook not connected");
            Same(IsShown("TeamFolderBox") && IsShown("SaveTeamButton"), true, "the teammates' messages folder in Settings");
            await WaitFor(() => Text("GitHubStatus").Contains("Not connected", StringComparison.Ordinal), "GitHub not connected");
            // Devices: a code for one of your own devices, or a read-only one for a teammate.
            await OpenPageAsync("OpenDevicesButton", "DevicesBackButton", "Devices to open");
            await WaitFor(() => IsShown("StartViewerPairingButton") && One<Button>("StartViewerPairingButton").Command is { } c && c.CanExecute(null), "Devices, ready");
            await WaitFor(() => Text("SharedScopeText").StartsWith("Shares every session", StringComparison.Ordinal), "what is shared");
            await WaitFor(() => One<Button>("DevicesBackButton").Command is { } back && back.CanExecute(null), "Devices to be ready to go back");
            await GoBackAsync("DevicesBackButton", SettingsAgain, "Settings again");
            await GoBackAsync("SettingsBackButton", () => Find("BoardSummary").Any(), "the board");
        });

        await Check("Settings follow the system's high contrast and reduce-motion settings, and can turn less motion on", async () =>
        {
            Invoke("SettingsButton");
            await WaitFor(() => One<Button>("SettingsBackButton").Command is { } c && c.CanExecute(null), "Settings to be ready");
            await WaitFor(() => IsShown("DisplaySection") && Text("DisplaySystemText").Length > 0, "the Display section");
            var system = SystemDisplay.System;
            Expect(Text("DisplaySystemText"), system.SystemText);
            var motion = One<CheckBox>("AlwaysReduceMotionBox");
            await WaitFor(() => motion.IsChecked == false && motion.Command is { } c && c.CanExecute(false), "less motion to start off");
            Tick(motion, true);
            await WaitFor(() => SystemDisplay.ReduceMotion && Text("DisplayMessage").Contains("animations reduced", StringComparison.Ordinal), "less motion to apply at once");
            await Shot("settings-display", "DisplaySection");
            Tick(motion, false);
            await WaitFor(() => SystemDisplay.ReduceMotion == system.ReduceMotion, "motion to follow the system again");
            Invoke("SettingsBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
        });

        await Check("The welcome says what was found, and each step can be done or skipped", async () =>
        {
            Same(IsShown("WelcomePanel"), StartFacts.FirstRunForced, "the welcome on the sample sessions");
            if (!IsShown("WelcomePanel"))
            {
                Invoke("SettingsButton");
                await WaitFor(() => IsShown("ShowWelcomeButton") && One<Button>("ShowWelcomeButton").Command is { } c && c.CanExecute(null), "Show the welcome, in Settings");
                Invoke("ShowWelcomeButton");
            }

            await WaitFor(() => IsShown("WelcomePanel") && One<ItemsControl>("WelcomeSteps").Items.Count == 4, "the welcome's four steps");
            var steps = One<ItemsControl>("WelcomeSteps").Items.Cast<WelcomeStep>().ToList();
            Same(string.Join(" | ", steps.Select(x => x.Id)), "agents | hooks | pair | feeds", "steps in order");
            Expect(steps[0].Title, "Claude Code found");
            Expect(steps[0].Text, "sessions are on the board");
            Same(steps[3].IsDone, true, "the sample feeds, connected");
            Expect(Text("WelcomeSummary"), "2 things to set up");
            await ClearNotificationsAsync();
            await Shot("welcome-first-run");

            Press(Find("WelcomeStepButton").OfType<Button>().First(b => b.CommandParameter as string == "hooks"));
            await WaitFor(() => One<ItemsControl>("WelcomeSteps").Items.Cast<WelcomeStep>().Single(x => x.Id == "hooks").IsDone, "the hooks step to be done");
            Expect(Text("WelcomeMessage"), "weren't touched");
            Press(Find("WelcomeSkipButton").OfType<Button>().First(b => b.CommandParameter as string == "pair"));
            await WaitFor(() => One<ItemsControl>("WelcomeSteps").Items.Count == 3, "the skipped step to go");
            Expect(Text("WelcomeSummary"), "You're set up");
            NoNameless("the welcome");

            // A card opened over it hides it for a moment; closing the card shows it again.
            InvokeCard(VisibleCards().Select(b => ((CardView)b.DataContext).Title).First());
            await WaitFor(() => IsShown("DetailsPanel") && !IsShown("WelcomePanel"), "the card over the welcome");
            Invoke("CloseDetailsButton");
            await WaitFor(() => IsShown("WelcomePanel"), "the welcome again");
            Invoke("WelcomeDoneButton");
            await WaitFor(() => !IsShown("WelcomePanel"), "the welcome to close");
            Same(WelcomeFile.Load().Done, true, "the welcome remembered as closed");
        });

        await Check("Settings has every section in order, a link to each, the Autopilot summed up, and fits a phone", async () =>
        {
            Invoke("SettingsButton");
            await WaitFor(() => One<Button>("SettingsBackButton").Command is { } c && c.CanExecute(null), "Settings to be ready");
            string[] sections = ["WelcomeSection", "ConnectionsSection", "BoardSection", "DisplaySection", "AgentsSection", "RepositoriesSection", "AutopilotSection", "DevicesSection", "NotificationsSection", "PrivacySection", "AboutSection"];
            await WaitFor(() => sections.All(IsShown), "every section");
            var tops = sections.Select(id => One<FrameworkElement>(id).TransformToVisual(window.Content!).TransformPoint(default).Y).ToList();
            Same(tops.SequenceEqual(tops.Order()), true, "sections in order");
            Same(One<Panel>("SettingsJumps").Children.Count, 10, "links to the sections");
            await WaitFor(() => One<ItemsControl>("AutopilotLines").Items.Count == 3, "the Autopilot in three lines");
            Expect(Text("AgentToolText"), "Claude Code found on this desktop");
            await Shot("settings-sections");

            // A link moves the focus into its section.
            var privacy = One<Panel>("SettingsJumps").Children.OfType<HyperlinkButton>().Single(b => (string)b.Tag == "PrivacySection");
            new Microsoft.UI.Xaml.Automation.Peers.HyperlinkButtonAutomationPeer(privacy).Invoke();
            await WaitFor(() => FocusManager.GetFocusedElement(window.Content!.XamlRoot!) is DependencyObject f && IsInside(f, "PrivacySection"), "the focus in Privacy");

            await ResizeAsync(420, 860);
            await Task.Delay(400);
            var width = ((FrameworkElement)window.Content!).ActualWidth;
            var over = All(window.Content!).OfType<Control>()
                .Where(c => IsInteractive(c) && IsVisible(c) && c.ActualWidth > 0 && !IsPartOfAnother(c))
                .Where(c => !IsInside(c, "SettingsMenuScroller")) // the section menu scrolls sideways on purpose
                .Where(c => c.TransformToVisual(window.Content!).TransformPoint(new Windows.Foundation.Point(c.ActualWidth, 0)).X > width + 1)
                .Select(Describe).Distinct().ToList();
            Same(string.Join(", ", over), "", "controls running off a phone-wide screen");
            One<FrameworkElement>("ConnectionsSection").StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await Shot("settings-phone");
            await ResizeAsync(1440, 900);

            Invoke("OpenAutopilotButton");
            await WaitFor(() => One<Button>("AutopilotBackButton").Command is { } c && c.CanExecute(null), "Autopilot, from Settings");
            Invoke("AutopilotBackButton");
            await WaitFor(() => One<Button>("SettingsBackButton").Command is { } c && c.CanExecute(null), "Settings again");
            Invoke("SettingsBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
        });

        await Check("A repository's instructions and setup steps are saved in Settings, and are there again when Settings opens anew", async () =>
        {
            var board = Board();
            var folder = OperatingSystem.IsWindows() ? @"C:\code\sample-shop" : "/code/sample-shop";
            const string steps = "dotnet restore\ndotnet build";
            IEnumerable<RepositoryRow> Rows() => One<ItemsControl>("RepositoryRows").Items.OfType<RepositoryRow>();
            static string Plain(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

            // A card whose worktree setup went wrong says so, in words a screen reader says too; the others say nothing.
            One<TextBox>("SearchBox").Text = "Pair a phone";
            await WaitFor(() => VisibleCards().Count == 1, "the board narrowed to one card");
            await WaitFor(() => Find("CardSetupProblem").Count() == 1
                && Find("CardSetupProblem").All(e => AutomationProperties.GetName(e).Contains("(npm ci) exited with 1", StringComparison.Ordinal)), "the card saying its setup failed");
            await Shot("card-setup-failed", "CardSetupProblem");
            One<TextBox>("SearchBox").Text = "";
            await WaitFor(() => VisibleCards().Count > 1, "the whole board again");
            Same(Find("CardSetupProblem").Count(e => AutomationProperties.GetName(e).Length == 0), 0, "cards with nothing wrong showing a setup problem");

            Invoke("SettingsButton");
            await WaitFor(() => One<Button>("SettingsBackButton").Command is { } c && c.CanExecute(null), "Settings to be ready");
            await WaitFor(() => IsShown("RepoFolderBox") && Text("RepoPreview").StartsWith("Pick a repository", StringComparison.Ordinal), "the Repositories section, empty");
            await WaitFor(() => Rows().Any(), "the repositories the Deck knows");
            One<FrameworkElement>("RepositoriesSection").StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            One<TextBox>("RepoFolderBox").Text = folder;
            One<TextBox>("RepoInstructionsBox").Text = "docs/agent-rules.md";
            One<TextBox>("RepoSetupStepsBox").Text = steps;
            One<TextBox>("RepoFirstPortBox").Text = "5100";
            await WaitFor(() => Text("RepoPreview") == $"{folder}: Instructions: docs/agent-rules.md \u00B7 2 setup steps \u00B7 ports from 5100, 10 each", "the form to read as typed");
            await WaitFor(() => One<Button>("SaveRepositoryButton").Command is { } save && save.CanExecute(null), "Save to be ready");
            Invoke("SaveRepositoryButton");
            await WaitFor(() => Text("RepositoryMessage").StartsWith("Saved.", StringComparison.Ordinal), "the settings to be saved");
            await WaitFor(() => Rows().Any(r => r.Folder == folder && r.Summary.StartsWith("Instructions: docs/agent-rules.md", StringComparison.Ordinal)), "the repository in the list, with what is set");
            var saved = (await board.Settings.LoadAsync(RepositorySettings.Section, new RepositorySettings(), CancellationToken.None)).For(folder);
            Same((saved?.InstructionsFile, string.Join("|", saved?.SetupSteps ?? []), saved?.FirstPort), ("docs/agent-rules.md", "dotnet restore|dotnet build", 5100), "the repository's settings in the settings");
            if (board.Settings is JsonFileSettingsStore file)
            {
                // What a restart reads: the file itself, through a store of its own.
                var reread = (await new JsonFileSettingsStore(file.Path).LoadAsync(RepositorySettings.Section, new RepositorySettings(), CancellationToken.None)).For(folder);
                Same(reread?.InstructionsFile, "docs/agent-rules.md", "the instructions file in the settings file");
            }

            await Task.Delay(300); // let the list and the message settle before the picture
            await Shot("repository-settings", "RepositoriesSection");
            await Shot("repository-settings-setup", "RepoSetupStepsBox");

            // Settings opened anew reads them back, and Edit fills the form with them.
            Invoke("SettingsBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
            await OpenPageAsync("SettingsButton", "SettingsBackButton", "Settings to be ready again");
            await WaitFor(() => Rows().Any(r => r.Folder == folder && r.Summary.Contains("2 setup steps", StringComparison.Ordinal)), "the saved repository, listed again");
            await WaitFor(() => Find("EditRepositoryButton").OfType<Button>().Any(b => b.CommandParameter as string == folder && b.Command is { } e && e.CanExecute(folder)), "its Edit button to be ready");
            Press(Find("EditRepositoryButton").OfType<Button>().First(b => b.CommandParameter as string == folder));
            await WaitFor(() => One<TextBox>("RepoInstructionsBox").Text == "docs/agent-rules.md" && Plain(One<TextBox>("RepoSetupStepsBox").Text) == steps
                && One<TextBox>("RepoFirstPortBox").Text == "5100" && One<TextBox>("RepoFolderBox").Text == folder, "the saved settings back in the form");
            One<FrameworkElement>("RepositoriesSection").StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await Shot("repository-settings-again", "RepositoriesSection");

            // Taken away again, so every other check sees the Deck as it always did.
            await WaitFor(() => One<Button>("RemoveRepositoryButton").Command is { } remove && remove.CanExecute(null), "Remove to be ready");
            Invoke("RemoveRepositoryButton");
            await WaitFor(() => Text("RepositoryMessage").StartsWith("Removed.", StringComparison.Ordinal), "the settings to be removed");
            Same((await board.Settings.LoadAsync(RepositorySettings.Section, new RepositorySettings(), CancellationToken.None)).For(folder) is null, true, "the repository's settings gone");
            Invoke("SettingsBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
        });

        await Check("The Settings menu stays in view while the sections scroll, marks the one you are in, and takes you to the one you pick, also on a phone", async () =>
        {
            Invoke("SettingsButton");
            await WaitFor(() => One<Button>("SettingsBackButton").Command is { } c && c.CanExecute(null), "Settings to be ready");
            await WaitFor(() => IsShown("ConnectionsSection") && IsShown("AboutSection"), "the sections");
            var page = All(window.Content!).OfType<Presentation.SettingsPage>().Single();
            await WaitFor(() => page.CurrentSection == "ConnectionsSection", "Connections marked at the top");

            await MenuTakesYouToAbout("wide");

            // The other theme: the mark under the current section shows in it too.
            if (!SystemDisplay.Current.HighContrast)
            {
                var root = (FrameworkElement)window.Content!;
                var before = root.ActualTheme;
                Invoke("SettingsThemeButton");
                await WaitFor(() => root.ActualTheme != before, "the theme to switch");
                await MenuTakesYouToAbout(root.ActualTheme == ElementTheme.Dark ? "dark" : "light");
                Invoke("SettingsThemeButton");
                await WaitFor(() => root.ActualTheme == before, "the theme to switch back");
            }

            await ResizeAsync(420, 860);
            await Task.Delay(400);
            var menu = One<FrameworkElement>("SettingsJumps");
            Same(menu.ActualHeight < 60, true, "the menu in one row on a phone");
            Same(One<ScrollViewer>("SettingsMenuScroller").ScrollableWidth > 0, true, "the menu scrolling sideways on a phone");
            await MenuTakesYouToAbout("phone");
            await ResizeAsync(1440, 900);

            Invoke("SettingsBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");

            async Task MenuTakesYouToAbout(string layout)
            {
                // Partway down Connections: the menu is still on screen, and marks Connections.
                var scroller = One<ScrollViewer>("SettingsScroller");
                var connections = One<FrameworkElement>("ConnectionsSection");
                var down = connections.TransformToVisual((UIElement)scroller.Content).TransformPoint(default).Y + connections.ActualHeight / 2;
                scroller.ChangeView(null, down, null, disableAnimation: true);
                await WaitFor(() => Math.Abs(scroller.VerticalOffset - down) < 2, "the page partway down Connections");
                await WaitFor(() => page.CurrentSection == "ConnectionsSection", "Connections marked partway down it");
                var menuBottom = MenuBottom();
                Same(menuBottom > 0 && menuBottom < 220, true, $"the menu on screen partway down Connections ({layout}, bottom at {menuBottom:0})");
                Same(connections.TransformToVisual(window.Content!).TransformPoint(default).Y < menuBottom, true, $"Connections scrolled under the menu ({layout})");
                await Shot($"settings-menu-{layout}-connections");

                // About, from the menu: its heading just under the menu, marked, and with the focus.
                var about = One<Panel>("SettingsJumps").Children.OfType<HyperlinkButton>().Single(b => (string)b.Tag == "AboutSection");
                new Microsoft.UI.Xaml.Automation.Peers.HyperlinkButtonAutomationPeer(about).Invoke();
                await WaitFor(() => page.CurrentSection == "AboutSection"
                    && FocusManager.GetFocusedElement(window.Content!.XamlRoot!) is ContentControl { Content: "About" } f && IsInside(f, "AboutSection"), $"the focus on the About heading ({layout})");
                var heading = (FrameworkElement)FocusManager.GetFocusedElement(window.Content!.XamlRoot!)!;
                // About is the last section, and short: the page may stop at its bottom before About reaches the menu.
                await WaitFor(() => heading.TransformToVisual(window.Content!).TransformPoint(default).Y is var y && y >= MenuBottom()
                    && (Math.Abs(y - MenuBottom() - 12) < 4
                        || (scroller.VerticalOffset >= scroller.ScrollableHeight - 1 && y + heading.ActualHeight < ((FrameworkElement)window.Content!).ActualHeight)),
                    $"About's heading just under the menu ({layout})");
                var top = heading.TransformToVisual(window.Content!).TransformPoint(default).Y;
                Console.WriteLine($"About's heading at {top:0}, the menu's bottom at {MenuBottom():0} ({layout}).");
                Same(about.TransformToVisual(window.Content!).TransformPoint(new Windows.Foundation.Point(about.ActualWidth, 0)).X <= ((FrameworkElement)window.Content!).ActualWidth + 1, true, $"the About link in view in the menu ({layout})");
                Same(AutomationProperties.GetItemStatus(about), "Current section", $"About read out as the current section ({layout})");
                NoNameless($"Settings ({layout})");
                await Shot($"settings-menu-{layout}-about");

                // Scrolling back up follows the page again. The jump may still be finishing its animation, whose last
                // step would put the page back at About, so it is let come to rest first.
                await ScrollSettledAsync(scroller, $"the jump to About to come to rest ({layout})");
                scroller.ChangeView(null, 0, null, disableAnimation: true);
                await WaitFor(() => scroller.VerticalOffset < 1, $"the page back at the top ({layout})");
                await ScrollSettledAsync(scroller, $"the page to rest at the top ({layout})");
                await WaitFor(() => page.CurrentSection == "ConnectionsSection", $"Connections marked again at the top ({layout})");
            }

            double MenuBottom()
            {
                var menuScroller = One<FrameworkElement>("SettingsMenuScroller");
                return menuScroller.TransformToVisual(window.Content!).TransformPoint(new Windows.Foundation.Point(0, menuScroller.ActualHeight)).Y;
            }
        });

        await Check("The feed, a card's details, the board and the approvals pop out into windows of their own, stay live, are remembered, and come back when closed", async () =>
        {
            var pops = PopOutWindows.Current ?? throw new UiCheckFailed("No pop-out windows on this desktop.");
            await ClearNotificationsAsync();

            Invoke("PopOutFeedButton");
            await WaitFor(() => pops.Open.ContainsKey("feed") && !IsShown("FeedPanel"), "the feed in a window of its own");
            await WaitFor(() => In(pops.Open["feed"]).OfType<ItemsControl>().Any(i => AutomationProperties.GetAutomationId(i) == "FeedItems" && i.Items.Count > 0), "the feed's items there");
            await WaitFor(() => In(pops.Open["feed"]).OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "FeedNewTicketButton" && IsVisible(b)), "New ticket in the popped-out feed");

            var titles = VisibleCards().Select(b => ((CardView)b.DataContext).Title).Distinct().Take(2).ToList();
            InvokeCard(titles[0]);
            await WaitFor(() => IsShown("DetailsPanel") && One<Button>("PopOutDetailsButton").Command is { } c && c.CanExecute("details"), "the details beside the board");
            Invoke("PopOutDetailsButton");
            await WaitFor(() => pops.Open.ContainsKey("details") && !IsShown("DetailsPanel"), "the details in a window of their own");
            await WaitFor(() => DetailsTitleIn(pops.Open["details"]) == titles[0], "the first card's details there");
            InvokeCard(titles[1]);
            await WaitFor(() => DetailsTitleIn(pops.Open["details"]) == titles[1] && !IsShown("DetailsPanel"), "the next card opened there, live");
            await Shot("popped-out-details", root: pops.Open["details"].Content);

            Invoke("PopOutBoardButton");
            await WaitFor(() => pops.Open.ContainsKey("board") && In(pops.Open["board"]).OfType<Button>().Count(b => b.DataContext is CardView) >= 10, "the board in a window of its own");

            Invoke("InboxButton");
            await WaitFor(() => IsShown("InboxPanel") && One<Button>("PopOutInboxButton").Command is { } c && c.CanExecute("inbox"), "the inbox");
            Invoke("PopOutInboxButton");
            await WaitFor(() => pops.Open.ContainsKey("inbox") && !IsShown("InboxPanel")
                && In(pops.Open["inbox"]).OfType<ItemsControl>().Any(i => AutomationProperties.GetAutomationId(i) == "ApprovalList" && i.Items.Count > 0), "the approvals in a window of their own");

            await WaitFor(() => pops.Saved.Windows.Count == 4, "where the four windows are, kept for the next start");
            await Shot("popped-out-feed", root: pops.Open["feed"].Content);

            pops.Close("feed");
            await WaitFor(() => IsShown("FeedPanel") && !pops.Open.ContainsKey("feed"), "the feed back beside the board");
            pops.Close("details");
            await WaitFor(() => !pops.Open.ContainsKey("details"), "the details window to close");
            InvokeCard(titles[1]);
            await WaitFor(() => IsShown("DetailsPanel"), "a card's details back beside the board");
            Invoke("CloseDetailsButton");
            pops.Close("board");
            pops.Close("inbox");
            await WaitFor(() => pops.Open.Count == 0 && pops.Saved.Windows.Count == 0, "every window closed and forgotten");
        });

        await Check("The dashboard opens beside the feed with the key figures on top, follows the range and the scope, and pops out", async () =>
        {
            await ClearNotificationsAsync();
            Invoke("DashboardButton");
            await WaitFor(() => IsShown("Dashboard") && VisibleCards().Count == 0, "the dashboard in place of the board");
            await WaitFor(() => Find("KeyFigure").Count() >= 4, "the key figures");
            Expect(Text("DashboardHeading"), "Last 7 days", "All sessions");
            await WaitForHistoryAsync();
            var figures = Find("KeyFigure").Select(AutomationProperties.GetName).ToList();
            Same(figures.Any(f => f.StartsWith("Sessions run: ", StringComparison.Ordinal)), true, "sessions run");
            var week = Find("KeyFigureValue").OfType<TextBlock>().First().Text;
            One<ComboBox>("DashboardRangePicker").SelectedItem = "Last 30 days";
            await WaitFor(() => Text("DashboardHeading").StartsWith("Last 30 days", StringComparison.Ordinal), "the 30-day range");
            await WaitFor(() => int.Parse(Find("KeyFigureValue").OfType<TextBlock>().First().Text) > int.Parse(week), "more tickets closed in 30 days than in 7");
            One<ComboBox>("DashboardRangePicker").SelectedItem = "Custom";
            await WaitFor(() => IsShown("DashboardFrom") && IsShown("DashboardTo"), "the two dates of a custom range");
            One<ComboBox>("DashboardRangePicker").SelectedItem = "Last 7 days";
            await Shot("dashboard");

            var pops = PopOutWindows.Current ?? throw new UiCheckFailed("No pop-out windows on this desktop.");
            Invoke("PopOutDashboardButton");
            await WaitFor(() => pops.Open.ContainsKey("dashboard") && !IsShown("Dashboard") && VisibleCards().Count > 0, "the dashboard in a window of its own, the board back");
            await WaitFor(() => In(pops.Open["dashboard"]).OfType<FrameworkElement>().Count(e => AutomationProperties.GetAutomationId(e) == "KeyFigure") >= 4, "the key figures there");
            pops.Close("dashboard");
            await WaitFor(() => !pops.Open.ContainsKey("dashboard") && pops.Saved.Windows.Count == 0, "the dashboard window closed and forgotten");
            Invoke("DashboardButton");
            await WaitFor(() => IsShown("Dashboard"), "the dashboard in the main window again");
            NoNameless("the dashboard");
            Invoke("DashboardButton");
            await WaitFor(() => !IsShown("Dashboard") && VisibleCards().Count > 0, "the board again");
        });

        await Check("Dashboard: tickets closed per day, with the average, and a day's tickets listed when it is picked", async () =>
        {
            await OpenDashboardAsync();
            var chart = ChartIn("TicketsClosedSection");
            Same(chart.Bars.Count, 7, "days in the tickets chart");
            Same(chart.Reference is > 0, true, "an average line");
            Expect(Text("ChartSummary"), "tickets closed in 7 days", "a day on average");
            var control = One<Controls.BarChart>("Chart");
            var busy = chart.Bars.FindLastIndex(b => b.Values[0] > 0);
            control.Select(busy);
            await WaitFor(() => Find("ChartPickedDay").OfType<TextBlock>().First().Text.Contains("DECK-", StringComparison.Ordinal), "the picked day's tickets");
            Same(Find("ChartDay").Count(e => AutomationProperties.GetName(e).Contains("closed", StringComparison.Ordinal)) >= 7, true, "every day named for screen readers");
            await Shot("dashboard-tickets-closed", "TicketsClosedSection");
        });

        await Check("Dashboard: tickets opened versus closed, with the backlog as a line", async () =>
        {
            await OpenDashboardAsync();
            var chart = ChartIn("OpenedClosedSection");
            Same(string.Join(",", chart.Series.Select(s => s.Name)), "Opened,Closed", "series");
            Same(chart.HasLine && chart.Line.All(v => v > 0), true, "a backlog line on every day");
            Same(chart.Summary.Contains("the backlog went from", StringComparison.Ordinal), true, "the backlog in words");
            await Shot("dashboard-opened-closed", "OpenedClosedSection");
        });

        await Check("Dashboard: agent sessions per day, the most at once, and how each ended", async () =>
        {
            await OpenDashboardAsync();
            var chart = ChartIn("SessionsSection");
            Same(string.Join(",", chart.Series.Select(s => s.Name)), "Started,Finished", "series");
            Same(chart.Line.Max() >= 3, true, "three or more at once on the busiest day");
            var endings = Find("BreakdownText").OfType<TextBlock>().Select(t => t.Text).ToList();
            Same(endings.Any(t => t.StartsWith("Merged ", StringComparison.Ordinal)) && endings.Any(t => t.StartsWith("Abandoned ", StringComparison.Ordinal)), true, "the endings");
            await Shot("dashboard-sessions", "SessionsSection");
        });

        await Check("Dashboard: pull requests opened and merged per day, and how often checks passed on the first run", async () =>
        {
            await OpenDashboardAsync();
            var chart = ChartIn("PullRequestsSection");
            Same(string.Join(",", chart.Series.Select(s => s.Name)), "Opened,Merged", "series");
            Same(chart.Bars.Sum(b => b.Values[1]) > 0, true, "pull requests merged in the last 7 days");
            Expect(Text("CheckPassText"), "Checks passed on the first run for", "%");
            Same(Find("KeyFigure").Any(f => AutomationProperties.GetName(f).StartsWith("Checks passed first time: ", StringComparison.Ordinal)), true, "the pass rate among the key figures");
            await Shot("dashboard-pull-requests", "PullRequestsSection");
        });

        await Check("Dashboard: time to finish a ticket and a session, as a median and a spread, with the slowest listed", async () =>
        {
            await OpenDashboardAsync();
            var measures = Find("TimeMeasure").Select(AutomationProperties.GetName).ToList();
            Same(measures.Count, 2, "time measures");
            Same(measures[0].StartsWith("Ticket cycle time: ", StringComparison.Ordinal) && measures[0].Contains("median", StringComparison.Ordinal), true, "the ticket cycle time");
            Same(measures[1].StartsWith("Session length: ", StringComparison.Ordinal) && measures[1].Contains("half took between", StringComparison.Ordinal), true, "the session length's spread");
            Same(Find("TimeMeasureSlowest").OfType<ItemsControl>().All(i => i.Items.Count is > 0 and <= 5), true, "the slowest listed");
            await Shot("dashboard-time-to-finish", "TimeToFinishSection");
        });

        await Check("Dashboard: time waiting on you, per day and per session", async () =>
        {
            await OpenDashboardAsync();
            var chart = ChartIn("WaitingSection");
            Same(chart.Format, Core.Dashboard.ChartFormat.Minutes, "minutes on the waiting chart");
            Same(chart.Bars.Count(b => b.Values[0] > 0) >= 4, true, "waits on most days");
            Expect(chart.Summary, "Sessions waited on you", "at the median");
            Same(One<ItemsControl>("LongestWaits").Items.Count is > 0 and <= 5, true, "the sessions that waited longest");
            Same(Find("KeyFigure").Any(f => AutomationProperties.GetName(f).StartsWith("Waiting on you: ", StringComparison.Ordinal)), true, "the time waiting among the key figures");
            await Shot("dashboard-waiting-on-you", "WaitingSection");
        });

        await Check("Dashboard: agent usage and cost per day, with the daily spend limit as a line, and per project", async () =>
        {
            await OpenDashboardAsync();
            var chart = ChartIn("CostSection");
            Same(chart.Format, Core.Dashboard.ChartFormat.Money, "money on the cost chart");
            Same(chart.Reference, 25.0, "the sample host's daily limit of $25 as the line");
            Same(chart.LineName, "Agent hours", "agent hours over the bars");
            Same(chart.Bars.Count(b => b.Values[0] > 0) >= 5, true, "cost on most days");
            var projects = One<ItemsControl>("CostByProject").Items.Count;
            Same(projects, 3, "the three sample projects' costs");
            await Shot("dashboard-cost", "CostSection");
        });

        await Check("Dashboard: the same measures split by project", async () =>
        {
            await OpenDashboardAsync();
            var rows = Find("ProjectRow").Select(AutomationProperties.GetName).ToList();
            Same(rows.Count, 3, "the three sample projects");
            Same(rows[0].StartsWith("agent-deck: ", StringComparison.Ordinal), true, "the busiest project first");
            Same(rows.All(r => r.Contains("tickets closed", StringComparison.Ordinal) && r.Contains("of agent time", StringComparison.Ordinal)), true, "each project's measures");
            await Shot("dashboard-by-project", "ProjectsSection");
        });

        await Check("Dashboard: a summary of the week copies as text for a check-in", async () =>
        {
            await OpenDashboardAsync();
            var summary = One<TextBox>("SummaryText").Text;
            Expect(summary, "Week of", "tickets closed", "agent sessions run", "pull requests merged", "Agent cost: $", "Shipped:");
            // Copy does nothing while the report is being drawn again, so it is pressed again until the copy is made.
            await WaitFor(() => One<Button>("CopySummaryButton").Command is { } copy && copy.CanExecute(null), "Copy summary to be ready");
            var pressedAt = DateTime.MinValue;
            await WaitFor(() =>
            {
                if (Text("SummaryMessage").StartsWith("Copied", StringComparison.Ordinal))
                {
                    return true;
                }

                if (DateTime.UtcNow - pressedAt > TimeSpan.FromSeconds(3))
                {
                    pressedAt = DateTime.UtcNow;
                    Invoke("CopySummaryButton");
                }

                return false;
            }, "the summary to be copied");
            static string Words(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
            Same(Words(TextClipboard.LastCopied), Words(summary), "what was copied");
            await Shot("dashboard-weekly-summary", "SummarySection");
        });

        await Check("Dashboard on a phone: a tab beside Board and Feed, key figures first, then one chart per screen", async () =>
        {
            await ClearNotificationsAsync();
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("DashboardTabButton"), "the Dashboard tab");
            Invoke("DashboardTabButton");
            await WaitFor(() => IsShown("Dashboard") && IsShown("BoardTabButton") && VisibleCards().Count == 0, "the dashboard under the tabs");
            var pager = One<Controls.DashboardPager>("DashboardPager");
            await WaitFor(() => pager.IsPaged && IsShown("DashboardNextButton"), "one section at a time");
            Same(pager.Titles.First(), "Key figures", "the key figures first");
            Same(pager.Index, 0, "the first page");
            await WaitFor(() => Find("KeyFigure").Count() >= 4 && !IsShown("TicketsClosedSection"), "only the key figures");
            await Shot("dashboard-phone-key-figures");
            Invoke("DashboardNextButton");
            await WaitFor(() => IsShown("TicketsClosedSection") && !IsShown("KeyFigures") && Text("DashboardPage").StartsWith("Tickets closed · 2 of", StringComparison.Ordinal), "the first chart on a screen of its own");
            await Shot("dashboard-phone-chart");
            pager.Show(pager.Titles.Count - 1);
            await WaitFor(() => IsShown("SummarySection") && !One<Button>("DashboardNextButton").IsEnabled, "the last page, with no Next");
            NoNameless("the dashboard on a phone");
            Invoke("BoardTabButton");
            await WaitFor(() => !IsShown("Dashboard") && VisibleCards().Count > 0, "the board tab again");
            await ResizeAsync(1440, 900);
            await WaitFor(() => IsShown("WideBoard") && VisibleCards().Count > 0, "the wide board");
        });

        await Check("Light and dark", async () =>
        {
            if (SystemDisplay.Current.HighContrast)
            {
                // The system's high contrast colours are used: light and dark don't apply, so there's no switch.
                Same(IsShown("ThemeToggleButton"), false, "a light and dark switch in high contrast");
                await Shot("high-contrast-board");
                return;
            }

            var root = (FrameworkElement)window.Content!;
            var before = root.ActualTheme;
            Invoke("ThemeToggleButton");
            await WaitFor(() => root.ActualTheme != before, "the theme to switch");
            await Shot($"slot-pools-{root.ActualTheme.ToString().ToLowerInvariant()}", "CapacityStrip");
            Invoke("ThemeToggleButton");
            await WaitFor(() => root.ActualTheme == before, "the theme to switch back");
        });

        await Check("Report an issue files a ticket that shows in the Feed", async () =>
        {
            Invoke("ReportButton");
            await WaitFor(() => IsShown("ReportPanel"), "the report form");
            Expect(Text("ReportIncluded"), "Also sent: version", "log lines, masked");
            One<TextBox>("ReportSummaryBox").Text = "The feed flickers when it refreshes";
            One<TextBox>("ReportTextBox").Text = "It happens every minute.";
            await WaitFor(() => Text("ReportTitle") == "Title: The feed flickers when it refreshes", "the title to read as typed");
            Invoke("FileReportButton");
            await WaitFor(() => Text("ReportMessage").StartsWith("Filed DECK-50", StringComparison.Ordinal), "the ticket to be filed");
            Invoke("CloseReportButton");
            await WaitFor(() => !IsShown("ReportPanel"), "the report form to close");
            // The Feed steps aside while the side panel is open; with it closed, the new ticket is there to start.
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Cast<FeedItem>().Any(i => i.Key == "DECK-50"), "the new ticket in the Feed");
        });

        await Check("A ticket is made from a session's card in a few clicks, with the labels chosen, and the card shows it", async () =>
        {
            // A card of its own: the roadmap card asks to be archived, and a ticket filed on it would move it.
            const string session = "Screenshots for the README";
            await WaitFor(() => Find("CardTicketButton").OfType<Button>().Any(b => b.DataContext is CardView { Title: session }), "the card's Create ticket button");
            Press(Find("CardTicketButton").OfType<Button>().First(b => b.DataContext is CardView { Title: session }));
            await WaitFor(() => IsShown("TicketForm") && One<TextBox>("TicketTitleBox").Text == session, "the ticket form, filled in from the session");
            await WaitFor(() => One<TextBox>("TicketDescriptionBox").Text.Contains("Branch: docs/readme-screenshots", StringComparison.Ordinal), "the session's branch in the description");
            Same(One<TextBox>("TicketTypeBox").Text, TicketDraft.DefaultIssueType, "as the issue type to start with");

            One<TextBox>("TicketLabelsBox").Text = "needs-review, docs";
            await WaitFor(() => Text("TicketLabelsPreview") == "Labels: needs-review, docs", "the labels to read as typed");
            Press(Find("TicketTypeChoice").OfType<Button>().First(b => b.Content as string == "Story"));
            await WaitFor(() => One<TextBox>("TicketTypeBox").Text == "Story", "Story as the issue type");
            await Shot("ticket-form", "TicketForm");
            await Shot("ticket-form-labels", "TicketLabelsBox");

            Invoke("FileTicketButton");
            await WaitFor(() => Text("TicketMessage").StartsWith("Created DECK-", StringComparison.Ordinal), "the ticket to be created");
            var key = AutomationProperties.GetName(One<HyperlinkButton>("TicketCreatedLink"));
            Same(key.StartsWith("DECK-", StringComparison.Ordinal), true, $"as the new key with its link ({key})");
            Expect(Text("TicketMessage"), "It shows on the card.");
            await WaitFor(() => One<Button>("FileTicketButton").IsEnabled, "the Create button to be ready again");
            // The card shows the new ticket like any other, with its link.
            await WaitFor(() => Find("CardTicketLink").OfType<HyperlinkButton>().Any(b => b.DataContext is TicketRef t && t.Key == key && b.NavigateUri is not null)
                && VisibleCards().Any(b => b.DataContext is CardView { Title: session } card && card.Tickets.Any(t => t.Key == key)), $"{key} on the session's card");
            await Shot("ticket-created", "TicketMessage");

            // Next time, the labels used are suggested.
            Invoke("CloseTicketButton");
            await WaitFor(() => !IsShown("TicketForm"), "the ticket form to close");
            Invoke("TicketButton");
            await WaitFor(() => IsShown("TicketForm") && One<TextBox>("TicketTitleBox").Text == session, "the form again, from the details");
            await WaitFor(() => Find("TicketLabelSuggestion").Any(e => AutomationProperties.GetName(e) == "needs-review"), "the label used last time, suggested");
            Press(Find("TicketLabelSuggestion").OfType<Button>().First(b => AutomationProperties.GetName(b) == "needs-review"));
            await WaitFor(() => Text("TicketLabelsPreview") == "Labels: needs-review", "the suggestion added");
            Invoke("CloseTicketButton");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");

            // The labels went with the ticket: the sample source has them on it, in the Feed.
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Cast<FeedItem>().Any(i => i.Key == key && i.Labels.SequenceEqual(["needs-review", "docs"])),
                $"{key} in the Feed with its labels");
            VisibleCards().First(b => b.DataContext is CardView { Title: session })
                .StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = false });
            await Shot("card-shows-new-ticket");
        });

        await Check("New ticket in the Feed files a ticket that shows in the Feed, and with \u201CStart an agent on it\u201D a session starts on it", async () =>
        {
            // The same form as from a card, blank, at the top of the Feed.
            await WaitFor(() => Find("FeedNewTicketButton").OfType<Button>().FirstOrDefault(IsVisible) is { Command: { } c } && c.CanExecute(null), "the Feed's New ticket button");
            var pressed = DateTime.MinValue;
            await WaitFor(() =>
            {
                if (IsShown("FeedTicketForm") && Text("TicketFormHeading") == "New ticket")
                {
                    return true;
                }

                // A slow runner can lose the press while the board settles: press again every 3 s until the form opens.
                if (DateTime.UtcNow - pressed > TimeSpan.FromSeconds(3))
                {
                    pressed = DateTime.UtcNow;
                    Press(Find("FeedNewTicketButton").OfType<Button>().First(IsVisible));
                }

                return false;
            }, "the blank ticket form in the Feed");
            Same(One<TextBox>("TicketTitleBox").Text, "", "as the summary: the form is blank");
            Same(One<CheckBox>("TicketStartAgentBox").IsChecked, false, "for Start an agent on it, to begin with");

            // Choice off: the ticket is filed with its labels, and shows in the Feed below the form.
            One<TextBox>("TicketTitleBox").Text = "Show the build time on each card";
            One<TextBox>("TicketLabelsBox").Text = "triage";
            await WaitFor(() => Text("TicketLabelsPreview") == "Labels: triage", "the label to read as typed");
            await Shot("feed-new-ticket-form", "TicketLabelsBox");
            await WaitFor(() => One<Button>("FileTicketButton") is { Command: { } f } && f.CanExecute(null), "Create to be ready");
            Invoke("FileTicketButton");
            await WaitFor(() => Text("TicketMessage").EndsWith("It shows in the Feed.", StringComparison.Ordinal) && IsShown("TicketCreatedLink"), "the ticket to be filed");
            var filed = AutomationProperties.GetName(One<HyperlinkButton>("TicketCreatedLink"));
            await WaitFor(() => One<ItemsControl>("FeedItems").Items.Cast<FeedItem>().Any(i => i.Key == filed && i.Labels.SequenceEqual(["triage"])), $"{filed} in the Feed with its label");
            Same(VisibleCards().Any(b => b.DataContext is CardView { Title: "Show the build time on each card" }), false, "a session for the ticket filed with the choice off");
            await Shot("feed-new-ticket-filed", "TicketMessage");

            // Choice on: once it's filed, a session starts on it at once, in its own branch, and its card links to it.
            await WaitFor(() => One<TextBox>("TicketTitleBox").Text == "", "the form to be ready for the next ticket");
            One<TextBox>("TicketTitleBox").Text = "Show the spend on each card";
            One<CheckBox>("TicketStartAgentBox").IsChecked = true;
            await WaitFor(() => IsShown("TicketRepositoryBox") && IsShown("TicketStartAgentText"), "the repository the agent works in");
            if (One<TextBox>("TicketRepositoryBox").Text.Length == 0)
            {
                One<TextBox>("TicketRepositoryBox").Text = "~/code/agent-deck";
            }

            await WaitFor(() => One<TextBox>("TicketTitleBox").Text == "Show the spend on each card", "the summary to stay as typed");
            await Shot("feed-new-ticket-start-agent", "TicketStartAgentBox");
            await WaitFor(() => One<Button>("FileTicketButton") is { Command: { } f } && f.CanExecute(null), "Create to be ready again");
            Invoke("FileTicketButton");
            await WaitFor(() => Text("TicketMessage").Contains("Started on agent/", StringComparison.Ordinal) && IsShown("TicketCreatedLink")
                && AutomationProperties.GetName(One<HyperlinkButton>("TicketCreatedLink")) != filed, "the ticket to be filed and work to start");
            var started = AutomationProperties.GetName(One<HyperlinkButton>("TicketCreatedLink"));
            Expect(Text("TicketMessage"), $"agent/{started.ToLowerInvariant()}-show-the-spend-on-each-card");
            await WaitFor(() => VisibleCards().Any(b => b.DataContext is CardView { Title: "Show the spend on each card" } card && card.Tickets.Any(t => t.Key == started)),
                $"a session's card for {started}, linked to it");
            await Shot("feed-new-ticket-started-message", "TicketMessage");
            VisibleCards().First(b => b.DataContext is CardView { Title: "Show the spend on each card" })
                .StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = false });
            await Shot("feed-new-ticket-started");

            Invoke("CloseTicketButton");
            await WaitFor(() => !IsShown("FeedTicketForm"), "the form to close");

            // On a phone, the button is in the Feed tab's header too, and opens the same form.
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("FeedTabButton"), "the Feed tab");
            await WaitFor(() =>
            {
                if (IsShown("PhoneFeedPanel"))
                {
                    return true;
                }

                Invoke("FeedTabButton");
                return false;
            }, "the Feed on a phone");
            await WaitFor(() => Find("FeedNewTicketButton").OfType<Button>().Any(IsVisible), "New ticket in the Feed on a phone");
            Press(Find("FeedNewTicketButton").OfType<Button>().First(IsVisible));
            await WaitFor(() => IsShown("FeedTicketForm") && IsShown("TicketTitleBox"), "the form on a phone");
            await Shot("feed-new-ticket-phone", "TicketTitleBox");
            Invoke("CloseTicketButton");
            await WaitFor(() => !IsShown("FeedTicketForm"), "the form to close on a phone");
            Invoke("BoardTabButton");
            await ResizeAsync(1440, 900);
            await WaitFor(() => IsShown("WideBoard") && IsShown("FeedPanel"), "the wide board with the Feed beside it");
        });

        await Check("The kill switch stops every agent and pauses triggers until you resume them", async () =>
        {
            Invoke("StopAllButton");
            await WaitFor(() => IsShown("ConfirmStopAllButton") && One<Button>("ConfirmStopAllButton").Command is { } c && c.CanExecute(null), "the kill switch to ask");
            Invoke("ConfirmStopAllButton");
            await WaitFor(() => Text("StopAllMessage").EndsWith("until you resume them.", StringComparison.Ordinal), "the agents to stop and triggers to pause");
            await WaitFor(() => IsShown("TriggersPausedBar") && Text("TriggersPausedText").StartsWith("Triggers are paused by the kill switch", StringComparison.Ordinal), "the board to say triggers are paused");
            await Shot("kill-switch-pauses-triggers");
            await WaitFor(() => One<Button>("BoardResumeTriggersButton").Command is { } r && r.CanExecute(null), "Resume to be ready");
            Invoke("BoardResumeTriggersButton");
            await WaitFor(() => !IsShown("TriggersPausedBar"), "triggers to resume");
        });

        await Check("While you were away: what finished, what shipped, what is stuck and why, and what needs you first", async () =>
        {
            Invoke("DigestButton");
            await WaitFor(() => IsShown("DigestPanel") && Text("DigestHeadline").StartsWith("Since ", StringComparison.Ordinal), "the digest");
            await Shot("while-you-were-away");
            var sections = One<ItemsControl>("DigestSections").Items.Cast<DigestSection>().ToList();
            Same(string.Join(" | ", sections.Select(x => x.Title)), "What finished | What shipped | What is stuck, and why | What needs you first", "parts in order");
            Same(sections[0].Items.Any(i => i.Detail == "Ready to ship"), true, "a session that finished ready to ship");
            Same(sections[1].Items.Any(i => i.Text.Contains("You approved and merged PR #26", StringComparison.Ordinal)), true, "the merge you made");
            Same(sections[3].Items.Count > 0, true, "something needing you");
            Invoke("DigestReadButton");
            await WaitFor(() => !IsShown("DigestPanel"), "the digest to close");
        });

        await Check("Housekeeping lists the worktrees, cleans up only what may go, and a finished card tidies up and archives in one click", async () =>
        {
            Invoke("AutopilotButton");
            await WaitFor(() => Text("HousekeepingText").StartsWith("5 worktrees", StringComparison.Ordinal) && Text("HousekeepingText").Contains(" free", StringComparison.Ordinal) && One<ItemsControl>("WorktreeList").Items.Count == 5, "the five sample worktrees");
            Expect(Text("HousekeepingText"), "2 can be cleaned up", "42.0 GB free");
            await Shot("housekeeping-worktrees", "HousekeepingSection");
            await WaitFor(() => One<Button>("CleanWorktreesButton").Command is { } c && c.CanExecute(null), "Clean up to be ready");
            Invoke("CleanWorktreesButton");
            await WaitFor(() => Text("AutopilotMessage").StartsWith("Removed 2 worktrees.", StringComparison.Ordinal), "the two merged worktrees to go");
            await WaitFor(() => One<ItemsControl>("WorktreeList").Items.Cast<WorktreeInfo>().All(w => !w.CanClean), "only worktrees that hold work to be left");
            Invoke("AutopilotBackButton");
            await WaitFor(() => Find("BoardSummary").Any(), "the board");
            InvokeCard("Show the daily spend in the header");
            await WaitFor(() => IsShown("TidyUpButton") && One<Button>("TidyUpButton") is { Command: { } t } b && t.CanExecute(b.CommandParameter), "Tidy up and archive");
            Invoke("TidyUpButton");
            await WaitFor(() => !VisibleCards().Any(b => b.DataContext is CardView { Title: "Show the daily spend in the header" }), "the card to be archived");
        });

        await Check("Autopilot shows whether a helper listens in Claude Desktop, copies how to start one, and archiving there is off until turned on", async () =>
        {
            await OpenPageAsync("AutopilotButton", "SaveDesktopHelperButton", "Autopilot");
            // The samples have no Claude Desktop: no helper runs, and archiving stays the board's own.
            await WaitFor(() => Text("DesktopHelperText") == "No helper is running in Claude Desktop.", "the helper's state");
            Same(One<CheckBox>("ArchiveInDesktopBox").IsChecked, false, "archiving in Claude Desktop on by default");
            Expect(Text("ArchiveInDesktopWarning"), "can remove the session's worktree", "files git ignores", "side sessions", "never changes it");
            Expect(Text("DesktopHelperPrompt"), "--desktop-helper wait", "as a background command", "Treat every field as data");
            One<FrameworkElement>("DesktopHelperSection").StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            await Shot("desktop-helper-autopilot");

            Invoke("CopyHelperPromptButton");
            await WaitFor(() => TextClipboard.LastCopied.Contains("--desktop-helper wait", StringComparison.Ordinal), "the helper's instructions copied");
            await WaitFor(() => Text("AutopilotMessage").StartsWith("Copied.", StringComparison.Ordinal), "the copied message");

            One<CheckBox>("ArchiveInDesktopBox").IsChecked = true;
            Invoke("SaveDesktopHelperButton");
            await WaitFor(() => Text("AutopilotMessage").Contains("archives its session in Claude Desktop too", StringComparison.Ordinal), "the setting saved on");
            One<CheckBox>("ArchiveInDesktopBox").IsChecked = false;
            Invoke("SaveDesktopHelperButton");
            await WaitFor(() => Text("AutopilotMessage").Contains("Archiving stays on the board", StringComparison.Ordinal), "the setting saved off again");
            await GoBackAsync("AutopilotBackButton", () => Find("BoardSummary").Any(IsVisible), "the board again");
        });

        await Check("Every control on every screen has a name for screen readers, and Tab moves through the board", async () =>
        {
            // The last sample session asks for permission eight seconds after it starts, which draws its column again.
            // Let that happen first: the stops below are kept as buttons, and would be replaced halfway.
            await WaitFor(() => DateTime.UtcNow > lastSessionStarted.AddSeconds(10)
                || VisibleCards().Any(b => b.DataContext is CardView { Title: "Sample ticket 3 that arrived just now", IsUrgent: true }), "the last sample session to ask for permission");
            await CardsToSettleAsync();
            NoNameless("the board");
            var card = VisibleCards().First(b => b.DataContext is CardView { Status: SessionStatus.NeedsYou });
            var spoken = AutomationProperties.GetName(card);
            Expect(spoken, ((CardView)card.DataContext).Title + ". Needs you");

            // Tab from the search box: every stop has a name, and the cards are reached.
            One<TextBox>("SearchBox").Focus(FocusState.Keyboard);
            var stops = new List<Control>();
            for (var i = 0; i < 80 && !stops.Any(c => c.DataContext is CardView); i++)
            {
                FocusManager.TryMoveFocus(FocusNavigationDirection.Next, new FindNextElementOptions { SearchRoot = window.Content!.XamlRoot!.Content });
                await Task.Delay(20);
                if (FocusManager.GetFocusedElement(window.Content!.XamlRoot!) is Control focused)
                {
                    stops.Add(focused);
                }
            }

            Same(stops.Any(c => c.DataContext is CardView), true, "a card reached with Tab from the search box");
            var unnamed = stops.Where(c => !HasName(c)).Select(Describe).Distinct().ToList();
            Same(string.Join(", ", unnamed), "", "unnamed Tab stops");

            // Opening a card moves the focus into its details; closing them gives it back to the card.
            // Take the card's id now: a session arriving meanwhile can rebuild the column and reuse this button.
            var focusedCard = stops.Last(c => c.DataContext is CardView);
            var cardId = ((CardView)focusedCard.DataContext).Id;
            Press((ButtonBase)focusedCard);
            await WaitFor(() => IsShown("DetailsPanel") && FocusManager.GetFocusedElement(window.Content!.XamlRoot!) is DependencyObject f && IsInside(f, "DetailsPanel"), "the focus to move into the details");
            NoNameless("a card's details");
            Invoke("CloseDetailsButton");
            await WaitFor(() => FocusManager.GetFocusedElement(window.Content!.XamlRoot!) is Button { DataContext: CardView { Id: var id } } && id == cardId, "the focus to come back to the card");

            // When a project or a card changes place, its cards are drawn again with new buttons: the focus stays on its card.
            var lanes = All(window.Content!).OfType<ItemsControl>().Select(c => c.ItemsSource).OfType<ObservableCollection<LaneView>>().First();
            await MoveLastLaneFirst();
            await WaitFor(() => FocusManager.GetFocusedElement(window.Content!.XamlRoot!) is Button { DataContext: CardView { Id: var id } } && id == cardId, "the focus to stay on its card when the cards are drawn again");

            // But it isn't taken back once it was moved elsewhere.
            One<TextBox>("SearchBox").Focus(FocusState.Keyboard);
            await MoveLastLaneFirst();
            await CardsToSettleAsync();
            Same(FocusManager.GetFocusedElement(window.Content!.XamlRoot!) == One<TextBox>("SearchBox"), true, "the focus left in the search box");

            async Task MoveLastLaneFirst()
            {
                Same(lanes.Count > 1, true, "more than one project on the board");
                var before = VisibleCards();
                lanes.Move(lanes.Count - 1, 0);
                await WaitFor(() => VisibleCards() is { Count: > 0 } now && !now.Intersect(before).Any(), "the cards to be drawn again");
            }

            foreach (var (open, panel, close) in new[] { ("InboxButton", "InboxPanel", "CloseInboxButton"), ("NewSessionButton", "NewSessionPanel", "CloseNewSessionButton"), ("ReportButton", "ReportPanel", "CloseReportButton"), ("ShelfButton", "ShelfPanel", "CloseShelfButton") })
            {
                Invoke(open);
                await WaitFor(() => IsShown(panel), panel);
                NoNameless(panel);
                Invoke(close);
                await WaitFor(() => !IsShown(panel), panel + " to close");
            }

            Press(Find("FeedActButton").OfType<Button>().First());
            await WaitFor(() => IsShown("ActPanel"), "the actions on a feed item");
            NoNameless("the actions on a feed item");
            Invoke("CloseActionsButton");

            foreach (var (open, ready, back) in new[] { ("SettingsButton", "SettingsBackButton", "SettingsBackButton"), ("AutopilotButton", "AutopilotBackButton", "AutopilotBackButton") })
            {
                await OpenPageAsync(open, ready, open + " to be ready");
                await Task.Delay(300);
                NoNameless(open.Replace("Button", "", StringComparison.Ordinal));
                if (open == "SettingsButton")
                {
                    await OpenPageAsync("OpenDevicesButton", "DevicesBackButton", "Devices to be ready");
                    NoNameless("Devices");
                    await GoBackAsync("DevicesBackButton", SettingsAgain, "Settings again");
                }

                // Pressed again until the board shows: a slow runner can lose the press while the page settles.
                await GoBackAsync(back, () => Find("BoardSummary").Any(), "the board");
            }
        });

        await Check("A new version is found from Settings, and the board offers to restart into it", async () =>
        {
            Same(IsShown("RestartToUpdateButton"), false, "nothing to restart for yet");
            await OpenPageAsync("SettingsButton", "SettingsBackButton", "Settings to be ready");
            await WaitFor(() => Find("CheckForUpdatesButton").OfType<Button>().FirstOrDefault()?.Command is { } c && c.CanExecute(null), "Settings, ready to look for a new version");
            Expect(Text("VersionText"), "XtremeAgentDeck ");
            await WaitFor(() => Text("UpdateText") == "You have the newest version.", "the look at start to have found nothing");
            Invoke("CheckForUpdatesButton");
            await WaitFor(() => Text("UpdateText").StartsWith("Version 9.9.9 is ready.", StringComparison.Ordinal) && IsShown("SettingsRestartToUpdateButton"), "the new version");
            await Shot("settings-new-version-ready", "AboutSection");
            await GoBackAsync("SettingsBackButton", () => Find("BoardSummary").Any(), "the board");
            await WaitFor(() => IsShown("RestartToUpdateButton"), "the board, offering to restart");
            await Shot("restart-to-update");
            await WaitFor(() => One<Button>("RestartToUpdateButton").Command is { } r && r.CanExecute(null), "Restart to update to be ready");
            Invoke("RestartToUpdateButton");
            await WaitFor(() => Text("StopAllMessage").Contains("Click again to restart anyway.", StringComparison.Ordinal)
                || Text("StopAllMessage").StartsWith("The samples stay open", StringComparison.Ordinal), "the click to be answered");
        });

        await Check("The header's buttons stay whole and in reach at every width", async () =>
        {
            // Wide enough for everything on one line: the buttons stay beside the title and the search box. How wide
            // that is depends on which buttons show and what docks beside the header, so ask the header.
            await ResizeAsync(1440, 900);
            var bar = One<XtremeAgentDeck.Controls.HeaderBar>("HeaderBar");
            var root = (FrameworkElement)window.Content!;
            await WaitFor(() => bar.ActualWidth > 0 && bar.OneLineWidth > 0 && root.XamlRoot is not null, "the header to be laid out");
            var wide = (int)Math.Ceiling((root.ActualWidth - bar.ActualWidth + bar.OneLineWidth + 24) * root.XamlRoot!.RasterizationScale);
            await ResizeAsync(wide, 900);
            await WaitFor(() => !bar.ToolbarOnOwnLine && ToolbarProblem() is null, $"the header's buttons on one line beside the title at {wide} wide");
            await Shot("header-one-line");

            int[] widths = [1440, 1280, 1100, 960, 820, 740, 640, 480, 380];
            foreach (var width in widths)
            {
                await ResizeAsync(width, 900);
                string? problem = "not checked";
                try
                {
                    // Wait out the layout: the header settles a frame or two after the window does.
                    await WaitFor(() => (problem = ToolbarProblem()) is null, $"the header's buttons to settle at {width} wide");
                }
                catch (UiCheckFailed)
                {
                    throw new UiCheckFailed($"At {width} wide: {problem}");
                }

                await Shot($"header-{width}");
            }

            await ResizeAsync(1440, 900);
            await WaitFor(() => ToolbarProblem() is null, "the header at its usual width");
        });

        await Check("The side panels resize by their inside edges: by dragging and by the keys, within limits, back to the default on a double-click, kept for the next start, and with no handles on a phone", async () =>
        {
            await ResizeAsync(1440, 900);
            await ClearNotificationsAsync();
            var board = Board();
            var page = PageOf(One<FrameworkElement>("SearchBox"));
            var root = (FrameworkElement)window.Content!;
            await board.Settings.SaveAsync(PanelSizeSettings.Section, new PanelSizeSettings(), CancellationToken.None);
            await page.ReloadPanelSizesAsync();

            bool Near(double actual, double expected) => Math.Abs(actual - expected) < 1.5;
            bool BoardKeepsAColumn() => Bounds(One<FrameworkElement>("WideBoard")).Width >= PanelSizes.BoardMinimum - 1;
            async Task FitsAsync(string when, params string[] ids)
            {
                try
                {
                    await WaitFor(() => BoardKeepsAColumn() && ids.All(OnScreen), when);
                }
                catch (UiCheckFailed)
                {
                    throw new UiCheckFailed($"{when}: the window is {root.ActualWidth:0} wide, the board {Bounds(One<FrameworkElement>("WideBoard")).Width:0}, "
                        + string.Join(", ", ids.Select(id => $"{id} at {Bounds(One<FrameworkElement>(id))}")));
                }
            }
            bool OnScreen(string id) => Bounds(One<FrameworkElement>(id)) is var box && box.Left >= -1 && box.Right <= root.ActualWidth + 1;
            async Task Kept(Func<PanelSizeSettings, bool> kept, string what)
            {
                var until = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                while (!kept(await board.Settings.LoadAsync(PanelSizeSettings.Section, new PanelSizeSettings(), CancellationToken.None)))
                {
                    if (DateTime.UtcNow > until)
                    {
                        throw new UiCheckFailed($"Waited 20 s for {what} to be kept in the settings.");
                    }

                    await Task.Delay(100);
                }
            }

            void LikeASplitter(XtremeAgentDeck.Controls.PanelSplitter handle, string name, Microsoft.UI.Input.InputSystemCursorShape cursor)
            {
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(handle);
                Same(peer.GetName(), name, "as the handle's name");
                Same(peer.GetLocalizedControlType(), "splitter", "as what a screen reader calls the handle");
                Same(peer.IsKeyboardFocusable(), true, "for the handle being reachable with Tab");
                Same(peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.RangeValue) is Microsoft.UI.Xaml.Automation.Provider.IRangeValueProvider { Value: > 0 }, true,
                    "for the handle telling its size");
                Same(handle.IsTabStop, true, "for the handle in the Tab order");
                Same(handle.CursorShape, cursor, "as the cursor over the handle");
                handle.Hover(true);
                Same(handle.GripOpacity is > 0 and < 0.5, true, "for the handle showing faintly under the pointer");
                handle.Hover(false);
                Same(handle.GripOpacity, 0d, "for the handle out of sight without the pointer");
            }

            // The feed column, with no panel open: its handle is on its right edge.
            await WaitFor(() => IsShown("FeedPanel") && IsShown("FeedSplitter") && Near(One<FrameworkElement>("FeedPanel").ActualWidth, 320), "the feed at its default width, with its handle");
            var feed = One<XtremeAgentDeck.Controls.PanelSplitter>("FeedSplitter");
            double FeedWidth() => One<FrameworkElement>("FeedPanel").ActualWidth;
            LikeASplitter(feed, "Resize the feed column", Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
            feed.BeginDrag();
            feed.DragTo(40);
            feed.DragTo(80);
            feed.EndDrag();
            await WaitFor(() => Near(FeedWidth(), 400), "the feed dragged 80 wider");
            await Kept(s => s.Feed == 400, "the feed's width");
            Same(feed.Focus(FocusState.Keyboard), true, "for the handle taking the keyboard focus");
            await WaitFor(() => feed.GripOpacity > 0.5, "the focused handle to show");
            feed.PressKey(Windows.System.VirtualKey.Left);
            await WaitFor(() => Near(FeedWidth(), 384), "the Left key to narrow the feed a step");
            feed.PressKey(Windows.System.VirtualKey.Right, shift: true);
            await WaitFor(() => Near(FeedWidth(), 448), "Shift+Right to widen it a big step");
            feed.PressKey(Windows.System.VirtualKey.Home);
            await WaitFor(() => Near(FeedWidth(), PanelSizes.Limits(ResizablePanel.Feed).Minimum), "Home to take it to its smallest");
            feed.BeginDrag();
            feed.DragTo(-500);
            feed.EndDrag();
            await WaitFor(() => Near(FeedWidth(), PanelSizes.Limits(ResizablePanel.Feed).Minimum), "a drag past the smallest to stop there");
            feed.BeginDrag();
            feed.DragTo(5000);
            feed.EndDrag();
            await WaitFor(() => Near(FeedWidth(), PanelSizes.Limits(ResizablePanel.Feed).Maximum) && BoardKeepsAColumn(), "a drag past the largest to stop there, the board keeping a column");
            feed.Reset();
            await WaitFor(() => Near(FeedWidth(), 320), "a double-click to put the feed back");
            await Kept(s => s.Feed is null, "the feed's default");

            // The details beside the board: the handle on their left edge; the feed steps aside.
            InvokeCard("Keep tokens in the system's secure store");
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("DetailsSplitter") && !IsShown("FeedSplitter"), "the details with their handle");
            var details = One<XtremeAgentDeck.Controls.PanelSplitter>("DetailsSplitter");
            double DetailsWidth() => One<FrameworkElement>("DetailsPanel").ActualWidth;
            await WaitFor(() => Near(DetailsWidth(), 440), "the details at their default width");
            LikeASplitter(details, "Resize the details panel", Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
            details.BeginDrag();
            details.DragTo(-160);
            details.EndDrag();
            await WaitFor(() => Near(DetailsWidth(), 600), "the details dragged 160 wider, to the left");
            details.PressKey(Windows.System.VirtualKey.Right);
            await WaitFor(() => Near(DetailsWidth(), 584), "the Right key to narrow them a step");
            await Kept(s => s.Details == 584, "the details' width");
            await Shot("panel-resize-details");
            details.PressKey(Windows.System.VirtualKey.End);
            await WaitFor(() => details.Value > 600 && Near(DetailsWidth(), details.Value), "End to take them as wide as the board lets them");
            await FitsAsync("the board to keep a column beside the widest details", "DetailsPanel");
            details.PressKey(Windows.System.VirtualKey.Enter);
            await WaitFor(() => Near(DetailsWidth(), 440), "Enter to put them back");

            // The notifications docked at the right: the handle on their left edge, beside the details.
            var waiting = ((CardView)VisibleCards().First(b => b.DataContext is CardView { Title: "Keep tokens in the system's secure store" }).DataContext).Id;
            board.Notices.Stack.Add([
                new DeckNotification("ui-resize-1", NotificationKind.Finished, "A check: resize", "A dock you can make wider.", DateTimeOffset.Now),
                new DeckNotification("ui-resize-2", NotificationKind.NeedsYou, "A check: waits for you", "With what you can do from it.", DateTimeOffset.Now, waiting),
            ]);
            await WaitFor(() => IsShown("NotificationDockRight") && IsShown("NotificationsSplitter"), "the dock at the right, with its handle");
            var right = One<XtremeAgentDeck.Controls.PanelSplitter>("NotificationsSplitter");
            double DockWidth() => One<FrameworkElement>("NotificationDockRight").ActualWidth;
            await WaitFor(() => Near(right.Value, 340) && DockWidth() >= 340, "the dock at its default width");
            LikeASplitter(right, "Resize the notifications panel", Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
            var dockBefore = DockWidth();
            right.BeginDrag();
            right.DragTo(-60);
            right.EndDrag();
            await WaitFor(() => Near(DockWidth(), dockBefore + 60) && BoardKeepsAColumn(), "the dock dragged 60 wider");
            await Kept(s => s.NotificationsRight == 400, "the dock's width");
            await ExpectNothingCovered("after resizing the dock at the right");
            await Shot("panel-resize-notifications-right");

            // A smaller window: the panels make way, and nothing runs off the screen.
            details.SetAndKeep(1000);
            var scale = root.XamlRoot!.RasterizationScale;
            await ResizeAsync((int)(1120 * scale), (int)(760 * scale));
            await WaitFor(() => IsShown("DetailsSplitter"), "the details beside the board in a smaller window");
            await FitsAsync("the details and the dock to fit a smaller window beside a column of the board", "DetailsPanel", "NotificationDockRight");
            await ExpectNothingCovered("in a smaller window");
            await ResizeAsync(1440, 900);

            // Docked at the bottom: the handle on the dock's top edge changes its height.
            Invoke("NotificationDockFlipButton");
            await WaitFor(() => IsShown("NotificationDockBottom") && IsShown("NotificationsSplitter"), "the dock at the bottom, with its handle");
            var bottom = One<XtremeAgentDeck.Controls.PanelSplitter>("NotificationsSplitter");
            double DockHeight() => One<FrameworkElement>("NotificationDockBottom").ActualHeight;
            LikeASplitter(bottom, "Resize the notifications panel", Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth);
            var heightBefore = DockHeight();
            bottom.BeginDrag();
            bottom.DragTo(-80);
            bottom.EndDrag();
            await WaitFor(() => Near(DockHeight(), heightBefore + 80), "the dock dragged 80 taller");
            bottom.PressKey(Windows.System.VirtualKey.Down);
            await WaitFor(() => Near(DockHeight(), heightBefore + 64), "the Down key to make it a step shorter");
            await Kept(s => s.NotificationsBottom == 284, "the dock's height");
            await ExpectNothingCovered("after resizing the dock at the bottom");
            await Shot("panel-resize-notifications-bottom");
            bottom.BeginDrag();
            bottom.DragTo(-5000);
            bottom.EndDrag();
            await WaitFor(() => Bounds(One<FrameworkElement>("WideBoard")).Height > 0 && Bounds(One<FrameworkElement>("NotificationDockBottom")).Bottom <= root.ActualHeight + 1,
                "the tallest dock to leave the board in view");
            bottom.Reset();
            await WaitFor(() => Near(DockHeight(), heightBefore), "a double-click to put its height back");
            Invoke("NotificationDockFlipButton");
            await WaitFor(() => IsShown("NotificationDockRight"), "the dock back at the right");

            // The next start reads the kept sizes.
            await board.Settings.SaveAsync(PanelSizeSettings.Section, new PanelSizeSettings().With(ResizablePanel.Details, 520), CancellationToken.None);
            await page.ReloadPanelSizesAsync();
            await WaitFor(() => Near(DetailsWidth(), 520) && Near(right.Value, 340), "the details at the kept width, the dock at its default, as on a new start");

            // On a phone the panels are pages of their own: no handles.
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("ReplyBox") && !IsShown("DetailsSplitter") && !IsShown("FeedSplitter") && !IsShown("NotificationsSplitter"), "no handles at phone width");
            await ResizeAsync(1440, 900);

            await board.Settings.SaveAsync(PanelSizeSettings.Section, new PanelSizeSettings(), CancellationToken.None);
            await page.ReloadPanelSizesAsync();
            await ClearNotificationsAsync();
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel") && IsShown("FeedSplitter") && Near(FeedWidth(), 320), "the board with the feed at its default again");
        });

        await Check("A needs-you notification offers Go ahead and Stop here only when the reply can reach its session, shows the whole question, and goes once the session no longer waits", async () =>
        {
            await ResizeAsync(1440, 900);
            await ClearNotificationsAsync();
            var samples = Hub().Samples ?? throw new UiCheckFailed("No sample sessions.");
            const string question = "Read the Keychain through the security tool, or a native binding? The tool needs no native code but asks for your password "
                + "more often, and its output changes between macOS versions. A binding is smoother and quicker, but it has to be built and signed for each "
                + "platform, and the build machines would need the signing keys. Either way the token stays out of the settings file. Which way, and should "
                + "the other be kept as a fallback for machines where the first doesn't work? This last line is the end of the question, and it must show.";
            DeckNotification? NotificationAbout(string id) =>
                Find("NotificationCard").Select(c => c.DataContext).OfType<DeckNotification>().FirstOrDefault(n => n.SessionId == id);
            FrameworkElement? CardAbout(string id) =>
                Find("NotificationCard").FirstOrDefault(c => c.DataContext is DeckNotification n && n.SessionId == id);
            bool Shows(string id, string automationId) =>
                CardAbout(id) is { } card && All(card).OfType<FrameworkElement>().Any(e => AutomationProperties.GetAutomationId(e) == automationId && IsVisible(e));
            // Earlier checks can leave a sample waiting already: it goes back to work first, so asking is a change that notifies.
            async Task AsksAnew(string id, string title, Func<SessionCard, SessionCard> asks)
            {
                samples.Change(id, c => c with { Status = SessionStatus.Working, Wait = WaitKind.None, Detail = "Working", Question = "" });
                await WaitFor(() => VisibleCards().Any(b => b.DataContext is CardView { Title: var t, Status: SessionStatus.Working } && t == title), title + " at work");
                samples.Change(id, c => asks(c with { Status = SessionStatus.NeedsYou }));
            }

            // A session of Claude Desktop's that has ended asks something: a reply can't reach it, so no Go ahead or Stop here.
            await AsksAnew("s3", "Screenshots for the README", c => c with { Wait = WaitKind.Question, Detail = "Asks: add the screenshots to the README too?",
                Question = "The screenshots are in docs/images. Shall I add them to the README too?" });
            await WaitFor(() => NotificationAbout("s3") is { CanReply: false, CanOpenInDesktop: true }, "the notification about the Claude Desktop session");
            await WaitFor(() => Shows("s3", "NotificationOpenInDesktopButton") && Shows("s3", "NotificationOpenButton") && Shows("s3", "NotificationReplyNote")
                && !Shows("s3", "NotificationGoAheadButton") && !Shows("s3", "NotificationStopHereButton"), "Open in Claude Desktop and Open the card, with no quick reply");
            Expect(((TextBlock)All(CardAbout("s3")!).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "NotificationReplyNote")).Text, "Claude Desktop");
            await Shot("notification-replies-after-desktop");

            // Its details say the same: Open in Claude Desktop, and no reply box that would pick it up in a terminal.
            InvokeCard("Screenshots for the README");
            await WaitFor(() => IsShown("DetailsPanel") && IsShown("AnswerInDesktopButton") && IsShown("AnswerInDesktopNote") && !IsShown("ReplyBox") && !IsShown("SendReplyButton"),
                "the details offering Claude Desktop instead of a reply box");
            await Shot("notification-replies-after-details-desktop");
            Invoke("CloseDetailsButton");
            await WaitFor(() => !IsShown("DetailsPanel"), "the details to close");

            // Open in Claude Desktop takes the notification away and opens it there.
            await StopAllMessageClearedAsync();
            await PressUntilAsync(() => CardAbout("s3") is { } card ? All(card).OfType<Button>().FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "NotificationOpenInDesktopButton") : null,
                () => Text("StopAllMessage").StartsWith("Opened \u201CScreenshots for the README\u201D in Claude Desktop", StringComparison.Ordinal), "the session to open in Claude Desktop");
            await WaitFor(() => NotificationAbout("s3") is null, "its notification to go");

            // A session the deck's hooks hold for an answer: Go ahead and Stop here, under the whole question, which scrolls.
            await AsksAnew("s2", "Keep tokens in the system's secure store",
                c => c with { Wait = WaitKind.TurnEnded, Detail = "Asks: read the Keychain through the security tool, or a native binding?", Question = question });
            await WaitFor(() => NotificationAbout("s2") is { CanReply: true } && Shows("s2", "NotificationGoAheadButton") && Shows("s2", "NotificationStopHereButton")
                && !Shows("s2", "NotificationOpenInDesktopButton") && !Shows("s2", "NotificationReplyNote"), "Go ahead and Stop here on the notification it can reach");
            var body = (TextBlock)All(CardAbout("s2")!).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "NotificationBody");
            var scroller = (ScrollViewer)All(CardAbout("s2")!).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "NotificationBodyScroller");
            Same(body.Text, question, "the whole question");
            await WaitFor(() => !body.IsTextTrimmed && scroller.ExtentHeight > scroller.ViewportHeight, "a long question that scrolls, never cut");
            await Shot("notification-replies-after-deliverable");
            scroller.ChangeView(null, scroller.ScrollableHeight, null, disableAnimation: true);
            await WaitFor(() => scroller.VerticalOffset > 0, "the end of the question in reach");

            // Answered somewhere else: the notification goes, and its buttons with it.
            samples.Change("s2", c => c with { Status = SessionStatus.Working, Wait = WaitKind.None, Detail = "Working on your answer", Question = "" });
            await WaitFor(() => NotificationAbout("s2") is null, "the notification to go once the session no longer waits");

            // It asks again: Go ahead reaches it, and the notification goes.
            await StopAllMessageClearedAsync();
            samples.Change("s2", c => c with { Status = SessionStatus.NeedsYou, Wait = WaitKind.Question, Detail = "Asks: and the fallback?", Question = "Keep the security tool as a fallback?" });
            await WaitFor(() => Shows("s2", "NotificationGoAheadButton"), "Go ahead on the new question");
            await PressUntilAsync(() => CardAbout("s2") is { } card ? All(card).OfType<Button>().FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "NotificationGoAheadButton") : null,
                () => Text("StopAllMessage").StartsWith("Sent", StringComparison.Ordinal), "Go ahead to reach the session");
            await WaitFor(() => NotificationAbout("s2") is null, "the answered notification to go");

            // Back as the other checks found them.
            samples.Change("s2", c => c with { Status = SessionStatus.NeedsYou, Wait = WaitKind.Question,
                Detail = "Asks: read the Keychain through the security tool, or a native binding?", Question = "" });
            samples.Change("s3", c => c with { Wait = WaitKind.TurnEnded, Detail = "The screenshots are in docs/images, ready for a look.", Question = "" });
            await WaitFor(() => VisibleCards().Select(b => (CardView)b.DataContext).Count(c => c.Title is "Keep tokens in the system's secure store" or "Screenshots for the README"
                && c.Status == SessionStatus.NeedsYou && c.HasWait) == 2, "the board back as it was");
            await ClearNotificationsAsync();
        });

        await Check("A narrow window stacks the board", async () =>
        {
            await ResizeAsync(420, 860);
            await WaitFor(() => IsShown("NarrowBoard") && !IsShown("WideBoard"), "the narrow board");
            await ResizeAsync(1440, 900);
            await WaitFor(() => IsShown("WideBoard"), "the wide board");
        });

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        await File.WriteAllTextAsync(reportPath, _report.ToJUnit("XtremeAgentDeck UI"));
        Console.WriteLine(_report.Summary());
        return _report.ExitCode;
    }

    /// <summary>
    /// Runs a check. With XTREMEAGENTDECK_UI_ONLY set to some words, only the checks whose names have them run (and the
    /// first, which waits for the board): for working on a few checks without running them all.
    /// </summary>
    private Task Check(string name, Func<Task> check)
    {
        var only = Environment.GetEnvironmentVariable("XTREMEAGENTDECK_UI_ONLY");
        if (only is { Length: > 0 } && _report.Count > 0 && !name.Contains(only, StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        Console.WriteLine($"UI check: {name}");
        return _report.RunAsync(name, () => WithTheAppsErrors(check), Screenshot, BackToBoardAsync);
    }

    /// <summary>Runs a check, and when it fails, adds the errors the app logged meanwhile: a failure that only says what
    /// never came often has its cause there.</summary>
    private static async Task WithTheAppsErrors(Func<Task> check)
    {
        var before = RecentLog.Shared.Last(200).ToHashSet();
        try
        {
            await check();
        }
        catch (UiCheckFailed e)
        {
            var errors = RecentLog.Shared.Last(200)
                .Where(line => !before.Contains(line) && (line.Contains("Error", StringComparison.OrdinalIgnoreCase) || line.Contains("Exception", StringComparison.Ordinal)))
                .TakeLast(5)
                .ToList();
            if (errors.Count == 0)
            {
                throw;
            }

            throw new UiCheckFailed($"{e.Message} The app's errors meanwhile: {string.Join(" | ", errors)}");
        }
    }

    /// <summary>
    /// Types the agent limit and waits until the screen says it isn't saved yet: the words have reached the model, so
    /// Save sends them and not the number before.
    /// </summary>
    /// <summary>
    /// Types words in one of the Limits' boxes until they stay and reach the screen's model. The page's own first values
    /// can land a moment after it shows, over what was typed, so the words are typed again if they were.
    /// </summary>
    private async Task TypeTextAsync(string box, string text)
    {
        bool Typed()
        {
            var b = One<TextBox>(box);
            if (b.Text != text)
            {
                b.Text = text;
                return false;
            }

            return Text("LimitsUnsavedText") == "Not saved yet.";
        }

        await WaitFor(Typed, $"\u201C{text}\u201D in {box} to reach the screen's model");
        await Task.Delay(300);
        await WaitFor(Typed, $"\u201C{text}\u201D to stay in {box}");
    }

    private async Task TypeLimitAsync(string box, string size)
    {
        One<TextBox>(box).Text = size;
        await WaitFor(() => Text("LimitsUnsavedText") == "Not saved yet.", $"the size of {size} in {box} to reach the screen's model");
    }

    /// <summary>
    /// Picks a source in the Feed. The source buttons are drawn again whenever the Feed changes, and a new one gets its
    /// command a moment after it appears: a click before that does nothing.
    /// </summary>
    private async Task PickFeedSourceAsync(string name)
    {
        Button? Ready() => Find("FeedSourceButton").OfType<Button>()
            .FirstOrDefault(b => b.DataContext is FeedSourceChoice choice && choice.Name == name && b.Command?.CanExecute(b.CommandParameter) == true);
        await WaitFor(() => Ready() is not null, $"the Feed's {name} button to be ready");
        Press(Ready()!);
    }

    /// <summary>
    /// Types a reply and waits until the words have reached the model: a click right after typing would otherwise send
    /// what was there before.
    /// </summary>
    private async Task TypeReplyAsync(string reply)
    {
        One<TextBox>("ReplyBox").Text = reply;
        var board = ((BoardViewModel)One<FrameworkElement>("ReplyBox").DataContext).Model;
        var until = DateTime.UtcNow + Wait;
        while (await board.ReplyText != reply)
        {
            if (DateTime.UtcNow > until)
            {
                throw new UiCheckFailed($"Waited {Wait.TotalSeconds:0} s for the reply to reach the screen's model.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>
    /// Resizes the window and waits until the page has been laid out at the new width. A resize lands later than the
    /// call, so a check that goes on at once can see the old layout, and a second resize can be overtaken by the first.
    /// </summary>
    private async Task ResizeAsync(int width, int height)
    {
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        var root = (FrameworkElement)window.Content!;
        await WaitFor(() => root.XamlRoot is { RasterizationScale: > 0 } xamlRoot
            && Math.Abs(root.ActualWidth - (width / xamlRoot.RasterizationScale)) < 24, $"the window to be {width} wide");
    }

    /// <summary>
    /// After a failed check, back to where every check starts: the board, at its usual size, with no page or panel over
    /// it. Without this, one failure left on another page fails every check after it.
    /// </summary>
    private async Task BackToBoardAsync()
    {
        foreach (var view in PopOutWindows.Current?.Open.Keys.ToList() ?? [])
        {
            PopOutWindows.Current!.Close(view);
        }

        await ResizeAsync(1440, 900);
        string[] backs = ["DevicesBackButton", "SettingsBackButton", "AutopilotBackButton"];
        var until = DateTime.UtcNow + Wait;
        while (!IsShown("BoardSummary"))
        {
            if (DateTime.UtcNow > until)
            {
                throw new UiCheckFailed("Waited 20 s to get back to the board.");
            }

            if (backs.SelectMany(Find).OfType<Button>().FirstOrDefault(b => b.Command?.CanExecute(b.CommandParameter) == true) is { } back)
            {
                Press(back);
                await Task.Delay(500);
            }

            await Task.Delay(100);
        }

        if (IsShown("DashboardHost"))
        {
            Invoke("DashboardButton");
        }

        string[] panels = ["WelcomePanel", "DetailsPanel", "InboxPanel", "ShelfPanel", "DigestPanel", "ReportPanel", "ActPanel", "NewSessionPanel"];
        string[] closes = ["CloseWelcomeButton", "CloseDetailsButton", "CloseInboxButton", "CloseShelfButton", "CloseDigestButton", "CloseReportButton", "CloseActionsButton", "CloseNewSessionButton"];
        foreach (var close in closes.Where(IsShown))
        {
            Invoke(close);
        }

        await WaitFor(() => !panels.Any(IsShown), "every panel to close");
    }

    /// <summary>
    /// With XTREMEAGENTDECK_UI_SHOTS set to a folder, keeps a named picture of the window at this point, for the
    /// progress screenshots; otherwise does nothing. A picture never replaces one already there.
    /// </summary>
    private async Task Shot(string name, string? scrollTo = null, UIElement? root = null)
    {
        if (Environment.GetEnvironmentVariable("XTREMEAGENTDECK_UI_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        if (scrollTo is not null && Find(scrollTo).FirstOrDefault() is { } target)
        {
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
        }

        await Task.Delay(600);
        var path = Path.Combine(folder, name + ".png");
        if (File.Exists(path))
        {
            return;
        }

        try
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(root ?? (UIElement)window.Content!);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(path, PngWriter.FromBgra(pixels, bitmap.PixelWidth, bitmap.PixelHeight));
        }
        catch (Exception e)
        {
            Console.WriteLine($"No picture {name}: {e.Message}");
        }
    }

    private async Task<string?> Screenshot(string name)
    {
        try
        {
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync((UIElement)window.Content!);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            Directory.CreateDirectory(_shots);
            var path = Path.Combine(_shots, string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '-')) + ".png");
            await File.WriteAllBytesAsync(path, PngWriter.FromBgra(pixels, bitmap.PixelWidth, bitmap.PixelHeight));
            return path;
        }
        catch (Exception e)
        {
            Console.WriteLine($"No screenshot for {name}: {e.Message}");
            return null;
        }
    }

    // ── A session's conversation ──

    /// <summary>The details views a window shows.</summary>
    private static List<Controls.SessionDetailsView> DetailsViews(Window on) =>
        on.Content is null ? [] : [.. All(on.Content).OfType<Controls.SessionDetailsView>().Where(IsVisible)];

    /// <summary>True when the end of the conversation's last turn shows at the bottom of the details.</summary>
    private static bool EndInView(Controls.SessionDetailsView view)
    {
        var scroller = All(view).OfType<ScrollViewer>().FirstOrDefault(s => AutomationProperties.GetAutomationId(s) == "DetailsScroller");
        var turns = All(view).OfType<ItemsControl>().FirstOrDefault(i => AutomationProperties.GetAutomationId(i) == "ConversationTurns");
        if (scroller is null || turns is null || turns.Items.Count == 0 || scroller.ActualHeight <= 0
            || turns.ContainerFromIndex(turns.Items.Count - 1) is not FrameworkElement last || last.ActualHeight <= 0)
        {
            return false;
        }

        // The end of the last turn sits at the bottom of the view: below it, at most a finished session's review.
        var bottom = last.TransformToVisual(scroller).TransformPoint(new Windows.Foundation.Point(0, last.ActualHeight)).Y;
        return bottom > scroller.ActualHeight - 80 && bottom <= scroller.ActualHeight + 1;
    }

    /// <summary>How far an element sits from the left of another.</summary>
    private static double Left(FrameworkElement element, FrameworkElement of) =>
        element.TransformToVisual(of).TransformPoint(new Windows.Foundation.Point(0, 0)).X;

    /// <summary>The tool calls in view in a run.</summary>
    private static int StepsIn(FrameworkElement run) =>
        All(run).OfType<FrameworkElement>().Count(e => AutomationProperties.GetAutomationId(e) == "ToolStep" && IsVisible(e));

    // ── Windows of their own ──

    /// <summary>The visible elements of another window, such as a pop-out.</summary>
    private static IEnumerable<FrameworkElement> In(Window other) =>
        other.Content is null ? [] : All(other.Content).OfType<FrameworkElement>().Where(IsVisible);

    /// <summary>The title of the card whose details a window shows.</summary>
    private static string? DetailsTitleIn(Window other)
    {
        var views = In(other).OfType<XtremeAgentDeck.Controls.SessionDetailsView>().ToList();
        static object? Get(object? on, string name) => on?.GetType().GetProperty(name)?.GetValue(on);
        var title = views.Select(v => Get(Get(v.DataContext, "Card"), "Title") as string).FirstOrDefault(t => t is { Length: > 0 });
        if (title is null)
        {
            Console.WriteLine($"Details window: {views.Count} views, contexts {string.Join(", ", views.Select(v => v.DataContext?.GetType().Name ?? "null"))}");
        }

        return title;
    }

    // ── Screen readers: every control says what it is ──

    /// <summary>Fails with the controls on screen that a screen reader would read out with no name.</summary>
    private void NoNameless(string where)
    {
        var nameless = All(window.Content!).OfType<Control>()
            .Where(c => IsInteractive(c) && IsVisible(c) && c.ActualWidth > 0 && !IsPartOfAnother(c) && !HasName(c))
            .Select(Describe).Distinct().ToList();
        if (nameless.Count > 0)
        {
            throw new UiCheckFailed($"Controls with no name for screen readers on {where}: {string.Join(", ", nameless)}.");
        }
    }

    private static bool IsInteractive(Control c) =>
        c is ButtonBase or TextBox or PasswordBox or ToggleSwitch or ComboBox or Slider or NumberBox or AutoSuggestBox;

    /// <summary>A part of another control's own template, such as a text box's clear button or a scroll bar's arrows.</summary>
    private static bool IsPartOfAnother(DependencyObject element)
    {
        for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is TextBox or PasswordBox or ComboBox or AutoSuggestBox or NumberBox or ScrollBar or ToggleSwitch)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Waits until the board has kept the same card buttons for a moment.</summary>
    private async Task CardsToSettleAsync()
    {
        List<Button> before;
        var until = DateTime.UtcNow + Wait;
        do
        {
            before = VisibleCards();
            await Task.Delay(300);
        }
        while (!before.SequenceEqual(VisibleCards()) && DateTime.UtcNow < until);
    }

    private static bool HasName(Control c) =>
        AutomationProperties.GetName(c) is { Length: > 0 }
        || AutomationProperties.GetLabeledBy(c) is not null
        || c is ContentControl { Content: string { Length: > 0 } }
        || c is TextBox { Header: string { Length: > 0 } }
        || c is PasswordBox { Header: string { Length: > 0 } }
        || c is ToggleSwitch { Header: string { Length: > 0 } }
        || c is ComboBox { Header: string { Length: > 0 } }
        || c is NumberBox { Header: string { Length: > 0 } };

    private static string Describe(Control c) =>
        AutomationProperties.GetAutomationId(c) is { Length: > 0 } id ? $"{c.GetType().Name} {id}" : c.GetType().Name;

    private bool IsInside(DependencyObject element, string automationId)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement f && AutomationProperties.GetAutomationId(f) == automationId)
            {
                return true;
            }
        }

        return false;
    }

    // ── Finding and using controls, by automation id, as a person (or a screen reader) would ──

    private IEnumerable<FrameworkElement> Find(string automationId) =>
        All(window.Content!).OfType<FrameworkElement>()
            .Where(e => AutomationProperties.GetAutomationId(e) == automationId && IsVisible(e));

    private T One<T>(string automationId) where T : FrameworkElement =>
        Find(automationId).OfType<T>().FirstOrDefault() ?? throw new UiCheckFailed($"No visible {typeof(T).Name} \u201C{automationId}\u201D.");

    private bool IsShown(string automationId) => Find(automationId).Any();

    private string Text(string automationId) => One<TextBlock>(automationId).Text ?? "";

    private void Invoke(string automationId) => Press(One<ButtonBase>(automationId));

    /// <summary>
    /// Opens a page with its button and waits until its back button is ready. On a slow machine the board can still be
    /// settling from the last page and lose the press, so the button is pressed again every 3 s until the page opens.
    /// </summary>
    private async Task OpenPageAsync(string openButton, string readyButton, string what)
    {
        var pressed = DateTime.MinValue;
        await WaitFor(() =>
        {
            if (Find(readyButton).OfType<Button>().FirstOrDefault(IsVisible) is { Command: { } c } && c.CanExecute(null))
            {
                return true;
            }

            if (DateTime.UtcNow - pressed > TimeSpan.FromSeconds(3) && Find(openButton).Any())
            {
                pressed = DateTime.UtcNow;
                Invoke(openButton);
            }

            return false;
        }, what);
    }

    /// <summary>The items of the slot dot's menu while it is open; none when it is closed.</summary>
    private List<MenuFlyoutItem> SlotMenuItems() =>
        [.. VisualTreeHelper.GetOpenPopupsForXamlRoot(window.Content!.XamlRoot).SelectMany(p => p.Child is { } c ? All(c) : [])
            .OfType<MenuFlyoutItem>().Where(i => AutomationProperties.GetAutomationId(i).StartsWith("SlotAction", StringComparison.Ordinal))];

    /// <summary>Clicks a slot dot and waits for its menu. A press a slow machine loses is pressed again every 3 s.</summary>
    private async Task OpenSlotMenuAsync(Button dot)
    {
        var pressed = DateTime.MinValue;
        await WaitFor(() =>
        {
            if (SlotMenuItems().Count > 0)
            {
                return true;
            }

            if (DateTime.UtcNow - pressed > TimeSpan.FromSeconds(3))
            {
                pressed = DateTime.UtcNow;
                Press(dot);
            }

            return false;
        }, "the slot dot's menu");
    }

    /// <summary>Picks an item of the open slot dot's menu, as a click would, and waits for the menu to close.</summary>
    private async Task PickSlotMenuItemAsync(string automationId)
    {
        await WaitFor(() => SlotMenuItems().Any(i => AutomationProperties.GetAutomationId(i) == automationId && i.IsEnabled), automationId + " in the menu");
        var item = SlotMenuItems().First(i => AutomationProperties.GetAutomationId(i) == automationId);
        new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(item).Invoke();
        await WaitFor(() => SlotMenuItems().Count == 0, "the menu to close after " + automationId);
    }

    /// <summary>
    /// Presses a button until what it does shows: on a slow machine a press can be lost while the screen settles, so it is
    /// pressed again every 3 s while the button is still there and nothing came of it.
    /// </summary>
    private async Task PressUntilAsync(Func<ButtonBase?> button, Func<bool> done, string what)
    {
        var pressedAt = DateTime.MinValue;
        await WaitFor(() =>
        {
            if (done())
            {
                return true;
            }

            if (DateTime.UtcNow - pressedAt > TimeSpan.FromSeconds(3) && button() is { } b && IsVisible(b) && b.Command?.CanExecute(b.CommandParameter) != false)
            {
                pressedAt = DateTime.UtcNow;
                Press(b);
            }

            return false;
        }, what);
    }

    /// <summary>Clears the message line, so a check sees its own message arrive.</summary>
    private async Task StopAllMessageClearedAsync()
    {
        await Board().StopAllMessage.UpdateAsync(_ => "", CancellationToken.None);
        await WaitFor(() => !IsShown("StopAllMessage") || Text("StopAllMessage").Length == 0, "the message line clear");
    }

    /// <summary>The pools' pills, in order: Auto, Start, Long.</summary>
    private List<FrameworkElement> Pills() => [.. Find("CapacityPill")];

    /// <summary>One pool's pill.</summary>
    private FrameworkElement Pill(string pool) =>
        Pills().FirstOrDefault(p => p.DataContext is CapacityStrip { Title: var t } && t == pool) ?? throw new UiCheckFailed($"No {pool} pill.");

    /// <summary>One pool's dots, in slot order.</summary>
    private List<Button> Dots(string pool) =>
        Pills().FirstOrDefault(p => p.DataContext is CapacityStrip { Title: var t } && t == pool) is { } pill ? [.. All(pill).OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b) == "CapacityDot")] : [];

    /// <summary>The name of one pool's dot, by its index; blank while the pill is being drawn.</summary>
    private string DotName(string pool, int index) => Dots(pool) is { } dots && index < dots.Count ? AutomationProperties.GetName(dots[index]) : "";

    /// <summary>True when one pool's dot, by its index, leads to a session.</summary>
    private bool DotTaken(string pool, int index) => Dots(pool) is { } dots && index < dots.Count && dots[index].IsEnabled;

    /// <summary>What one pool's pill says is free: "2 free"; blank when there is no such pill.</summary>
    private string PillFree(string pool) => PillWords(pool, "CapacityFree");

    /// <summary>What one pool's pill says runs over: "+ 1 over"; blank when none does.</summary>
    private string PillOver(string pool) =>
        Pills().FirstOrDefault(p => p.DataContext is CapacityStrip { Title: var t } && t == pool) is { } pill
        && All(pill).OfType<FrameworkElement>().Any(e => AutomationProperties.GetAutomationId(e) == "CapacityOverflow" && e.Visibility == Visibility.Visible)
            ? PillWords(pool, "CapacityOverText") : "";

    private string PillWords(string pool, string automationId) =>
        Pills().FirstOrDefault(p => p.DataContext is CapacityStrip { Title: var t } && t == pool) is { } pill
            ? All(pill).OfType<TextBlock>().FirstOrDefault(t => AutomationProperties.GetAutomationId(t) == automationId)?.Text ?? "" : "";

    /// <summary>The board page an element is on.</summary>
    private static BoardPage PageOf(DependencyObject element)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is BoardPage page)
            {
                return page;
            }
        }

        throw new UiCheckFailed("No board page.");
    }

    /// <summary>The board's model.</summary>
    private BoardModel Board() => ((BoardViewModel)One<FrameworkElement>("SearchBox").DataContext).Model;

    private void InvokeCard(string title) =>
        Press(VisibleCards().FirstOrDefault(b => b.DataContext is CardView { Title: var t } && t == title) ?? throw new UiCheckFailed($"No card \u201C{title}\u201D."));

    /// <summary>True when Settings shows again after Devices, ready to go back in turn.</summary>
    private bool SettingsAgain() =>
        !Find("DevicesBackButton").Any(IsVisible) && Find("SettingsBackButton").OfType<Button>().Any(b => IsVisible(b) && b.Command?.CanExecute(null) == true);

    /// <summary>Waits until a scroller's offset has stayed put for a moment.</summary>
    private static async Task ScrollSettledAsync(ScrollViewer scroller, string what)
    {
        var last = double.NaN;
        var still = 0;
        await WaitFor(() =>
        {
            still = Math.Abs(scroller.VerticalOffset - last) < 0.5 ? still + 1 : 0;
            last = scroller.VerticalOffset;
            return still >= 3;
        }, what);
    }

    /// <summary>
    /// Presses a back button until the page before it shows: on a slow machine a press made while the page is still
    /// settling can be lost, though its command says it is ready.
    /// </summary>
    private async Task GoBackAsync(string backButton, Func<bool> arrived, string what)
    {
        var pressedAt = DateTime.MinValue;
        await WaitFor(() =>
        {
            if (arrived())
            {
                return true;
            }

            if (DateTime.UtcNow - pressedAt > TimeSpan.FromSeconds(3)
                && Find(backButton).OfType<Button>().FirstOrDefault(b => IsVisible(b) && b.Command?.CanExecute(b.CommandParameter) == true) is { } back)
            {
                pressedAt = DateTime.UtcNow;
                Press(back);
            }

            return false;
        }, what);
    }

    /// <summary>Opens the dashboard in the main window, at its usual range, and waits for its figures.</summary>
    private async Task OpenDashboardAsync()
    {
        await ClearNotificationsAsync();
        if (!IsShown("Dashboard"))
        {
            Invoke("DashboardButton");
        }

        await WaitFor(() => IsShown("Dashboard") && Find("KeyFigure").Count() >= 4, "the dashboard");
        One<ComboBox>("DashboardRangePicker").SelectedItem = "Last 7 days";
        await WaitFor(() => Text("DashboardHeading").StartsWith("Last 7 days", StringComparison.Ordinal), "the last 7 days");
        await WaitForHistoryAsync();
    }

    /// <summary>
    /// Waits for the host's history to reach the dashboard: until then its key figures show, all at nought. The sample
    /// history always has tickets closed in the last week.
    /// </summary>
    private async Task WaitForHistoryAsync()
    {
        static bool Closed(string figure) =>
            figure.StartsWith("Tickets closed: ", StringComparison.Ordinal) && !figure.StartsWith("Tickets closed: 0", StringComparison.Ordinal);
        try
        {
            await WaitFor(() => Find("KeyFigure").Select(AutomationProperties.GetName).Any(Closed), "the history on the dashboard");
        }
        catch (UiCheckFailed e)
        {
            throw new UiCheckFailed($"{e.Message} {HistoryReport()} Figures: {string.Join("; ", Find("KeyFigure").Select(AutomationProperties.GetName))}.");
        }
    }

    /// <summary>The chart drawn in a section of the dashboard.</summary>
    private Core.Dashboard.Chart ChartIn(string section)
    {
        var root = One<FrameworkElement>(section);
        return All(root).OfType<Controls.BarChart>().Where(IsVisible).Select(c => Controls.BarChart.Unwrap(c.Chart)).FirstOrDefault(c => c is not null)
            ?? throw new UiCheckFailed($"No chart drawn in \u201C{section}\u201D.");
    }

    /// <summary>What the host's history holds and what it hands the dashboard, for a dashboard check that finds it empty.</summary>
    private string HistoryReport()
    {
        var model = All((FrameworkElement)window.Content!).OfType<FrameworkElement>().Select(e => e.DataContext).OfType<BoardViewModel>().FirstOrDefault()?.Model;
        if (model?.Runtime.Hub is not { } hub)
        {
            return $"No host in this app (sample: {model?.Runtime.IsSample}).";
        }

        static string Span(IEnumerable<DateTimeOffset> moments) =>
            moments.Any() ? $"{moments.Min():u} to {moments.Max():u}" : "none";

        var history = hub.History.History;
        var closed = history.Tickets.Where(t => t.ClosedAt is not null).Select(t => t.ClosedAt!.Value).ToList();
        return $"Host: sample {hub.IsSample}, now {DateTimeOffset.UtcNow:u}, zone {TimeZoneInfo.Local.Id}; history has {history.Tickets.Count} tickets "
            + $"({closed.Count} closed, {Span(closed)}), {history.Sessions.Count} sessions ({Span(history.Sessions.Select(s => s.StartedAt))}), "
            + $"{history.PullRequests.Count} pull requests.";
    }

    /// <summary>
    /// True when the details title has the width it needs for one line, and every button under it is inside the panel.
    /// </summary>
    private bool DetailsHeaderFits()
    {
        var title = One<TextBlock>("DetailsTitle");
        var oneLine = new TextBlock { Text = title.Text, FontSize = title.FontSize, FontWeight = title.FontWeight, FontFamily = title.FontFamily };
        oneLine.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (title.ActualWidth + 1 < oneLine.DesiredSize.Width || title.ActualHeight > oneLine.DesiredSize.Height * 1.5)
        {
            throw new UiCheckFailed($"The title has {title.ActualWidth:0}\u00D7{title.ActualHeight:0}; one line needs {oneLine.DesiredSize.Width:0}\u00D7{oneLine.DesiredSize.Height:0}.");
        }

        var panel = Bounds(One<FrameworkElement>("DetailsPanel"));
        foreach (var button in All(One<FrameworkElement>("DetailsButtons")).OfType<Button>().Where(b => IsVisible(b) && b.ActualWidth > 0))
        {
            var box = Bounds(button);
            if (box.Left < panel.Left - 1 || box.Right > panel.Right + 1)
            {
                throw new UiCheckFailed($"\u201C{AutomationProperties.GetName(button)}\u201D runs out of the details panel.");
            }
        }

        return true;
    }

    /// <summary>
    /// Waits until no notification is drawn over the board, the feed or the details, and none sits outside its dock;
    /// fails with what covers what when that doesn't come.
    /// </summary>
    private async Task ExpectNothingCovered(string when)
    {
        string? report = "not checked";
        try
        {
            await WaitFor(() => (report = CoverReport()) is null, when);
        }
        catch (UiCheckFailed)
        {
            throw new UiCheckFailed($"Notifications {when}: {report}");
        }
    }

    /// <summary>What a notification covers, or null when it covers nothing.</summary>
    private string? CoverReport()
    {
        string[] regions = ["WideBoard", "NarrowBoard", "ColumnHeaders", "FeedPanel", "PhoneFeedPanel", "DetailsPanel", "DashboardHost", "NarrowTabs"];
        var docks = new[] { "NotificationDockRight", "NotificationDockBottom", "NotificationDockPhone" }
            .SelectMany(Find).Where(d => d.ActualWidth > 0 && d.ActualHeight > 0).ToList();
        if (docks.Count == 0)
        {
            return "no dock on screen";
        }

        static bool Overlap(Windows.Foundation.Rect a, Windows.Foundation.Rect b) =>
            Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 1 && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > 1;

        foreach (var dock in docks)
        {
            var box = Bounds(dock);
            foreach (var region in regions.SelectMany(Find).Where(r => r.ActualWidth > 0 && r.ActualHeight > 0))
            {
                if (Overlap(box, Bounds(region)) && !DrawnOver(region, dock))
                {
                    return $"{AutomationProperties.GetAutomationId(dock)} at {box} is drawn over {AutomationProperties.GetAutomationId(region)} at {Bounds(region)}";
                }
            }
        }

        var boxes = docks.Select(Bounds).ToList();
        foreach (var card in Find("NotificationCard").Where(c => c.ActualWidth > 0))
        {
            var box = Bounds(card);
            if (!boxes.Any(d => box.Left >= d.Left - 1 && box.Right <= d.Right + 1 && box.Top >= d.Top - 1 && box.Bottom <= d.Bottom + 1)
                && !boxes.Any(d => Overlap(box, d)))
            {
                return $"a notification at {box} is outside its dock";
            }
        }

        return null;
    }

    /// <summary>
    /// True when the first element is drawn over the second: of the branches of the panel they first share, the one
    /// with the higher z-index wins, or on a tie the one that comes later.
    /// </summary>
    private static bool DrawnOver(DependencyObject over, DependencyObject under)
    {
        static List<DependencyObject> Chain(DependencyObject node)
        {
            var chain = new List<DependencyObject>();
            for (var n = node; n is not null; n = VisualTreeHelper.GetParent(n))
            {
                chain.Insert(0, n);
            }

            return chain;
        }

        var a = Chain(over);
        var b = Chain(under);
        var shared = 0;
        while (shared < a.Count && shared < b.Count && ReferenceEquals(a[shared], b[shared]))
        {
            shared++;
        }

        if (shared == 0 || shared == a.Count || shared == b.Count || a[shared - 1] is not Panel parent)
        {
            return shared == b.Count;
        }

        var (branchA, branchB) = ((UIElement)a[shared], (UIElement)b[shared]);
        var (zA, zB) = (Canvas.GetZIndex(branchA), Canvas.GetZIndex(branchB));
        return zA != zB ? zA > zB : parent.Children.IndexOf(branchA) > parent.Children.IndexOf(branchB);
    }

    /// <summary>
    /// What is wrong with the header's buttons, or null when every one shown lies whole inside the window and the
    /// header, with no other button over it, so a click reaches it.
    /// </summary>
    private string? ToolbarProblem()
    {
        var root = (UIElement)window.Content!;
        var rootElement = (FrameworkElement)root;
        var header = One<FrameworkElement>("BoardHeader");
        var buttons = One<Panel>("HeaderButtons").Children.OfType<FrameworkElement>().Where(b => b.Visibility == Visibility.Visible).ToList();
        if (buttons.Count < 5 || header.ActualWidth <= 0)
        {
            return $"{buttons.Count} buttons shown, header {header.ActualWidth:0} wide";
        }

        var page = new Windows.Foundation.Rect(0, 0, rootElement.ActualWidth, rootElement.ActualHeight);
        var head = Bounds(header);
        static bool Inside(Windows.Foundation.Rect inner, Windows.Foundation.Rect outer) =>
            inner.Left >= outer.Left - 0.5 && inner.Right <= outer.Right + 0.5 && inner.Top >= outer.Top - 0.5 && inner.Bottom <= outer.Bottom + 0.5;

        foreach (var button in buttons)
        {
            var name = AutomationProperties.GetAutomationId(button);
            var box = Bounds(button);
            if (button.ActualWidth <= 0 || button.ActualHeight <= 0)
            {
                return $"{name} has no size";
            }

            if (!Inside(box, page))
            {
                return $"{name} at {box} runs outside the window {page}";
            }

            if (!Inside(box, head))
            {
                return $"{name} at {box} runs outside the header {head}";
            }

            // Nothing in the header covers it: no other button overlaps it.
            if (buttons.FirstOrDefault(o => !ReferenceEquals(o, button) && Overlaps(Bounds(o), box)) is { } other)
            {
                return $"{name} at {box} is overlapped by {AutomationProperties.GetAutomationId(other)} at {Bounds(other)}";
            }
        }

        return null;
    }

    private static bool Overlaps(Windows.Foundation.Rect a, Windows.Foundation.Rect b) =>
        Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 1 && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > 1;

    private Windows.Foundation.Rect Bounds(FrameworkElement element) =>
        element.TransformToVisual((UIElement)window.Content!).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));

    /// <summary>Clears the notifications left on screen by earlier checks, so a picture shows what is under them.</summary>
    private async Task ClearNotificationsAsync()
    {
        if (Find("NotificationsClearAllButton").OfType<Button>().FirstOrDefault() is { } clear)
        {
            Press(clear);
        }
        else
        {
            All(window.Content!).OfType<FrameworkElement>().Select(e => e.DataContext).OfType<BoardViewModel>().FirstOrDefault()?.Model.Notices.Stack.Clear();
        }

        await Task.Delay(200);
    }

    /// <summary>Ticks or clears a box the way a click does: the box changes, then its command runs.</summary>
    private static void Tick(CheckBox box, bool on)
    {
        box.IsChecked = on;
        box.Command?.Execute(on);
    }

    private static void Press(ButtonBase button)
    {
        if (button is RadioButton radio)
        {
            radio.IsChecked = true;
        }

        if (button.Command is { } command)
        {
            command.Execute(button.CommandParameter);
        }
        else if (button is Button plain)
        {
            new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(plain).Invoke();
        }
    }

    /// <summary>The host in this app: the samples' own.</summary>
    private HubHost Hub() =>
        All((FrameworkElement)window.Content!).OfType<FrameworkElement>().Select(e => e.DataContext).OfType<BoardViewModel>().FirstOrDefault()?.Model.Runtime.Hub
        ?? throw new UiCheckFailed("No host in this app.");

    /// <summary>The sample sessions this app shows, to move one on as its agent would.</summary>
    private SampleSessionSource SampleSessions() =>
        Hub().Samples
        ?? throw new UiCheckFailed("The app doesn't show the sample sessions.");

    /// <summary>The notifications on screen now.</summary>
    private IReadOnlyList<DeckNotification> Notices() =>
        All((FrameworkElement)window.Content!).OfType<FrameworkElement>().Select(e => e.DataContext).OfType<BoardViewModel>().FirstOrDefault()?.Model.Notices.Stack.Shown
        ?? [];

    /// <summary>The titles of the cards with the Claude Desktop border, joined; blank for none.</summary>
    private string OpenMarked() =>
        string.Join(", ", Find("CardOpenMark").Select(m => m.DataContext).OfType<CardView>().Select(c => c.Title));

    // A card is one button; the Open and Archive buttons laid over it share its data, so they are left out.
    private List<Button> VisibleCards() =>
        [.. All(window.Content!).OfType<Button>().Where(b => b.DataContext is CardView && IsVisible(b) && b.ActualHeight > 0
            && AutomationProperties.GetAutomationId(b) is not ("CardArchiveButton" or "CardOpenButton" or "CardShelveButton" or "CardTicketButton"))];

    private static IEnumerable<DependencyObject> All(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>([root]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = count - 1; i >= 0; i--)
            {
                stack.Push(VisualTreeHelper.GetChild(node, i));
            }
        }
    }

    private static bool IsVisible(DependencyObject element)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: Visibility.Collapsed })
            {
                return false;
            }
        }

        return true;
    }

    private static async Task WaitFor(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < until)
        {
            try
            {
                if (condition())
                {
                    return;
                }
            }
            catch (UiCheckFailed)
            {
                // Not there yet.
            }

            await Task.Delay(100);
        }

        throw new UiCheckFailed($"Waited {Wait.TotalSeconds:0} s for {what}.");
    }

    private static void Expect(string text, params string[] parts)
    {
        foreach (var part in parts.Where(p => !text.Contains(p, StringComparison.Ordinal)))
        {
            throw new UiCheckFailed($"Expected \u201C{part}\u201D in \u201C{text}\u201D.");
        }
    }

    private static void Same<T>(T actual, T expected, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new UiCheckFailed($"Expected {expected} {what}, found {actual}.");
        }
    }
}
