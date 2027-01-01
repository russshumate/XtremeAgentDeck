# Progress screenshots

One folder per day, oldest first. A day's folder is never changed later: new shots go in a new dated folder.

## 2026-12-24

The board after Phase 0 and the start of Phase 1. All shots use made-up sample sessions (`--sample-sessions`).

- `board-light.png`: the board on desktop, light theme.
- `board-dark.png`: the same board, dark theme.
- `board-phone.png`: the board on a narrow screen, with Needs you on top.
- `board-search.png`: the board filtered by a search.
- `how-1-needs-you.png`: Needs you cards with Permission, Question and Your turn badges.
- `how-2-details-beside.png`: a card's details open beside the board.
- `how-3-details-phone.png`: the details as a page of their own on a narrow screen.
- `how-4-archive-button.png`: the Archive button in a finished session's details.
- `how-5-archived-shown.png`: the board with an archived card shown, dimmed.
- `how-6-new-session.png`: the New session form filled in.

## 2026-12-27

Phase 1 complete: the feed, Settings and connections, Start work from a ticket, keyboard support, the Paused and Ready to archive columns, and safer ticket starts.

From this day on, shots use the real project where they can: the app's own sessions and tickets, with the board scoped to this project. A shot falls back to sample data when the real one would show a session's messages, a full folder path, an account, or a change to the real board (archiving, pausing). Each line says which.

- `board-light.png` (real): the board, scoped to this project, with the feed of its tickets beside it.
- `board-dark.png` (real): the same, dark theme.
- `board-phone.png` (real): the board on a narrow screen, with the Board and Feed tabs.
- `board-search.png` (real): the board filtered by "phase".
- `feed-beside-board.png` (real): the left part of the board, showing the feed panel with Start work and Open on each ticket.
- `feed-phone-tab.png` (real): the Feed tab on a narrow screen.
- `sample-board.png` (sample): the sample board with its feed, showing every column.
- `sample-board-feed-hidden.png` (sample): the sample board with the feed hidden, all three sample projects.
- `how-1-needs-you.png` (sample): Needs you cards with Permission, Question and Your turn badges, cropped from the shot above.
- `how-2-details-beside.png` (sample): a card's details beside the board, with the Pause box and the folder shown as `~`.
- `paused-card.png` (sample): a paused card with its note, and Resume in its details.
- `how-3-details-phone.png` (sample): a finished card's details as a page on a narrow screen.
- `how-4-archive-button.png` (sample): a Ready to archive card's details, with Archive at the top.
- `how-5-archived-shown.png` (sample): the archived card shown again, dimmed.
- `how-6-new-session.png` (sample): the New session form filled in by hand.
- `feed-start-work.png` (sample): Start work on a ticket fills in New session: the ticket as the task, a Source link and a branch named after its key.
- `settings-connections.png` (sample): Settings with the empty Jira connection form. Sample mode, so no real site, email or token can show.
- `check-ready-to-archive-buttons.jpg` (sample): taken while checking the Ready to archive column, with Archive on each card.
- `check-paused-with-note.jpg` (sample): taken while checking Paused, with a card paused with a note.
- `check-ticket-already-worked-on.jpg` (sample): taken while checking safer starts; Start work on a ticket that already has a session offers Go to it.

### Phase 2: Remote

Companions, pairing, answering sessions from another device, the approvals inbox, the kill switch and notifications. All of these shots use sample data: the sample sessions (`--sample-sessions`) on a throwaway sample host named "Demo desktop", with companions named "Phone" and "Laptop on the ship". The two pairing shots show the loopback address `127.0.0.1`, along with a pairing code and key fingerprint from that throwaway host. None of them can be used to reach a real machine.

- `pairing-code.png` (sample): Devices on the host, with a pairing link, QR code and one-time code.
- `companion-connect.png` (sample): Connect on a companion, showing the host's key fingerprint to compare.
- `paired-devices-and-activity.png` (sample): the paired devices with Remove, and the activity log of what each device did.
- `secret-masked.png` (sample): a companion's board with a token in a card hidden as `[hidden: token]`.
- `card-details-reply.png` (sample): a card's details with Reply, Steer and Stop.
- `new-session.png` (sample): the New session form, started from a companion.
- `approvals-inbox-phone.png` (sample): the approvals inbox on a narrow screen, urgent steps first, with Approve and Deny.
- `remote-board-light.png` (sample): the board with Stop all, Inbox and Away in the header, light theme.
- `remote-board-dark.png` (sample): the same, dark theme.
- `notification-phone.png` (sample): a notification on a narrow screen, with quick replies.
- `settings-notifications.png` (sample): the Notifications and Answering from companions settings, with the hooks file shown as `~`.
- `remote-board-phone.png` (sample): a companion's board on a narrow screen.

## 2026-12-28

Phase 3, the feed and acting on items. Every shot uses made-up data: the sample sessions and sample feed sources (`--sample-sessions`), or scratch folders written for the check (recorded Claude Code files, a scratch shared folder). No real session, account, token, pairing code or address other than loopback shows. Each line says which.

- `feed-first-column.png` (sample): the Feed as the board's first column, with All, Mine and Changed. Tickets that have a session (DECK-23, DECK-26) are not in it.
- `check-unreadable-session.png` (scratch Claude Code folder): two sessions whose files couldn't be read, each saying why, and the header's warning about a newer Claude Code than the board was checked with.
- `card-ticket-details.png` (sample): every card with a ticket shows its key, status and epic.
- `feed-mail-that-needs-you.png` (sample): mail that needs you in the Feed, next to the tickets.
- `settings-outlook.png` (sample): the Outlook connection in Settings, refusing an application ID that isn't one.
- `report-an-issue.png` (sample): the Report an issue form, saying what it sends besides your words.
- `open-in-claude-desktop.png` (sample): Open on a finished card that Claude Desktop can't take, offering a terminal instead.
- `teammates-messages.png` (scratch shared folder and Claude Code folder): teammates' messages with whose turn it is, and a session back in Needs you after a teammate's reply.
- `github-issue-start-work.png` (sample): Start work on a GitHub issue fills in its branch and link.
- `act-on-feed-item.png` (sample): replying to a teammate's hand-off where it appears.
- `shelf.png` (sample): the Shelf after a restart, with a shelved session that needs you.
- `read-only-teammate-view.png` (sample host): a teammate's read-only companion, with no reply box and no action buttons.
- `feed-search-and-filters.png` (sample): the search box narrowing the board and the Feed, with the source buttons and Unread only.
- `deck-connected-to-local-hub.png` (sample): a Deck in its own process showing the board through the Hub on the same machine, just after the Hub was started again.
- `agent-icon-opens-claude-desktop.png` (sample): the agent's icon on each card, which opens the session in Claude Desktop, and the same icon on Open in the details.

Phase 4, the host on its own: triggers, guardrails, following work to the finish and the digest. Every shot uses made-up data from the sample host (`--sample-sessions`), taken by the app's own UI checks with `XTREMEAGENTDECK_UI_SHOTS` set; no real session, repository, account or address shows. Real data would have shown Russ's own worktree paths and sessions, and the real host has no trigger rules yet.

- `autopilot-triggers.png` (sample): the Autopilot screen with triggers off and the two sample rules (start on its own with the agent-ok label, summarize first).
- `card-started-on-its-own.png` (sample): a card a trigger started, saying so, with its report "Ready to ship".
- `inbox-never-without-you.png` (sample): the approvals inbox with the triggered session's push first, marked "Never without you: push".
- `why-each-session-needs-you.png` (sample): Needs you cards with their reasons: a summary that needs a decision beside a plain "Your turn".
- `summary-waits-for-go-ahead.png` (sample): a summarized ticket's details, with Go ahead.
- `waiting-for-a-free-slot.png` (sample): new work waiting in Working for a free agent slot.
- `autopilot-limits-and-spend.png` (sample): Limits on the Autopilot screen: agents and builds at once, and today's spend against the daily limit.
- `autopilot-never-without-you.png` (sample): the actions that always stop for approval in unattended sessions.
- `work-followed-to-the-finish.png` (sample): cards following their pull requests, with checks and review.
- `review-phone.png` (sample): a finished session's review at phone width: the pull request, its comment, Approve and merge, and Send back.
- `kill-switch-pauses-triggers.png` (sample): the board after the kill switch, saying triggers are paused, with Resume.
- `while-you-were-away.png` (sample): the digest: what finished, what shipped, what is stuck, and what needs you first.
- `housekeeping-worktrees.png` (sample): the worktrees made for sessions, which can go and which stay, with the disk space and the clean-up rule.

Installing and updating on Windows, with a made-up new version (`--sample-sessions`).

- `settings-new-version-ready.png` (sample): Settings > About, with a new version downloaded and Restart to update.
- `restart-to-update.png` (sample): the board offering to restart into the new version.

## 2026-12-29

Phase 5, polish: keyboard and screen readers, high contrast and reduced motion, the first-run welcome, the final Settings, and pop-out windows. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI checks (`XTREMEAGENTDECK_UI_SHOTS`); the high contrast ones also with `--high-contrast`.

- `welcome-first-run.png`: the welcome beside the board: Claude Code found, the hooks and pairing still to do (each with Skip), the sample feeds connected.
- `settings-sections.png`: Settings with a link to each section at the top, then Getting started and Connections.
- `settings-phone.png`: Settings at phone width: every field and button fits.
- `settings-display.png`: Settings > Display: what the system asks for, and "Always reduce motion" turned on.
- `high-contrast-board.png`: the board in the system's high contrast theme: status marks, unread dots and the agent mark in system colours, no light/dark switch.
- `high-contrast-settings-display.png`: Settings > Display in high contrast.
- `popped-out-details.png`: a card's details in a window of their own, following the card opened on the board.
- `popped-out-feed.png`: the Feed in a window of its own, live.

## 2026-12-29-dashboard

Phase 6, the productivity dashboard, built the same day as Phase 5, so in a folder of its own to leave the Phase 5 shots as they were. All shots use the made-up sample sessions and their six weeks of made-up history (`--sample-sessions`), taken by the app's own UI checks (`XTREMEAGENTDECK_UI_SHOTS`); the high contrast one also with `--high-contrast`.

- `dashboard.png`: the dashboard beside the Feed: the range, the scope and the key figures.
- `dashboard-tickets-closed.png`: tickets closed per day with the average, and a picked day's tickets listed.
- `dashboard-opened-closed.png`: tickets opened and closed each day, with the open backlog as a line.
- `dashboard-sessions.png`: agent sessions started and finished, the most at once, and how they ended.
- `dashboard-pull-requests.png`: pull requests opened and merged, and how often checks passed on the first run.
- `dashboard-time-to-finish.png`: ticket cycle time and session length: median, middle half and slowest.
- `dashboard-waiting-on-you.png`: time sessions waited on you each day, and the ones that waited longest.
- `dashboard-cost.png`: agent cost per day with the daily limit, agent hours, and cost per project.
- `dashboard-by-project.png`: the same measures by project.
- `dashboard-weekly-summary.png`: the summary of the week to copy into a check-in.
- `dashboard-phone-key-figures.png`: the Dashboard tab on a narrow screen, key figures first.
- `dashboard-phone-chart.png`: the next page: one chart per screen, with Previous and Next.
- `high-contrast-dashboard.png`: a chart in the system's high contrast theme: filled and outlined bars tell the series apart.

## 2026-12-29-settings-menu

Settings' section menu stays at the top while the sections scroll under it, marks the section you are in, and takes you to the one you pick. Taken later the same day, so in a folder of its own. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI checks (`XTREMEAGENTDECK_UI_SHOTS`); the high contrast ones also with `--high-contrast`.

- `settings-menu-wide-connections.png`: partway down Connections: the title bar and the menu stay put, with Connections marked.
- `settings-menu-wide-about.png`: after choosing About in the menu: the page at About, with About marked.
- `settings-menu-dark-connections.png` and `settings-menu-dark-about.png`: the same in the dark theme.
- `settings-menu-phone-connections.png`: at phone width: the menu stays one row and scrolls sideways.
- `settings-menu-phone-about.png`: About chosen at phone width: the menu has scrolled sideways to show About, marked.
- `high-contrast-settings-menu-wide-connections.png`, `high-contrast-settings-menu-wide-about.png`, `high-contrast-settings-menu-phone-connections.png` and `high-contrast-settings-menu-phone-about.png`: the same in high contrast, with the mark in the system's text colour.

## 2026-12-29-app-icon

The new app icon and splash screen: two crossed cards and an orange dot, the orange the board uses for "needs you", on navy. In a folder of its own, so the day's other shots stay as they were. None of these shows any sessions or data.

- `icon-sizes-light-dark.png`: the desktop `icon.ico` from the build at 16, 32 and 256 pixels, actual size and zoomed, on light and dark backgrounds. The file now holds 16, 24, 32, 48, 64 and 256 pixel images, so Windows doesn't have to shrink or blow up one size.
- `mobile-masks.png`: the generated Android and iOS icons cut to the shapes those systems use: Android's round and rounded-square masks, the full Android layer with the part a launcher shows, iOS's rounded corners, and the older Android icon. Nothing of the X is cut off.
- `title-bar.png`: the window's title bar on the desktop, from the app running with the sample sessions, enlarged three times.
- `splash-desktop.png`: the generated splash image drawn on its new navy background at window size. A drawing of the build's output, not a screenshot of the app.

## 2026-12-29-details-and-popups

Fixes to the details panel and the notifications, in a folder of their own beside the day's other shots. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI checks: the "before" ones are the checks failing on the old layout, the "after" ones are `XTREMEAGENTDECK_UI_SHOTS` pictures from the passing run.

- `before-details-header-beside.png`: before: a finished worktree session's details beside the board; the header buttons push the title and run past the panel's edge.
- `before-notifications-over-details.png`: before: the title squeezed to a syllable per line, and two notifications over the reply box and the Reply button.
- `after-details-header-beside.png`: after: the title on a line of its own, the buttons wrapping under it, all inside the panel.
- `after-details-header-phone.png`: after: the same on a phone, as a page of its own.
- `after-notifications-beside-details.png`: after: the notifications sit left of the details panel, clear of its reply box.
- `after-notifications-phone-details.png`: after: on a phone the details page is on top, and the notifications show again when it closes.

## 2026-12-30-notification-dock

Notifications get a dock of their own at the right or the bottom edge of the window. It takes its own room in the layout, so the board, the feed and the details make way for it instead of sitting under it. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `notification-dock-right.png`: docked at the right beside an open card's details, with Go ahead, Stop here, Open the card, dismiss and Clear all. The dock is still lit by the brief highlight a new notification gets, and the count is in the accent colour because both are new.
- `notification-dock-bottom.png`: docked at the bottom, under the board and the details, notifications side by side.
- `notification-dock-folded-bottom.png`: folded to a strip at the bottom; a third notification came while folded, so the count stands out.
- `notification-dock-folded-right.png`: folded to a narrow strip at the right, with the count.
- `notification-dock-dark.png`: the dock at the right in the dark theme.
- `notification-dock-phone-details.png`: on a phone, a card's details page with the notifications folded to a strip under it, never over it.
- `notification-dock-phone-sheet.png`: the same strip opened as a sheet; the details page makes room above it.

## 2026-12-30-conversation

A session's details now show its conversation like a chat, instead of a list of messages and a timeline of every step. Your prompts are bubbles on the right; the agent's replies are text on the left with their markdown (bold, inline code, code blocks, lists, links); each run of tool calls folds into one quiet line such as "Searched twice, read 3 files" that opens to list the calls, with a failed call kept in view. Each turn has its time, and a screen reader hears each one as who said it and when. The details open at the end of the conversation and follow it as the session goes on, unless you have scrolled up to read. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI checks with `XTREMEAGENTDECK_UI_SHOTS`.

- `conversation-beside-board.png`: a working session's details, at the end of its conversation: a run with its failed call in view, a code block, a list and a link.
- `conversation-tool-run-open.png`: the same run opened, every call listed with what it did, the failed one marked.
- `conversation-phone.png`: on a phone, the details page opens at the end of the conversation, with the wait as a quiet note.
- `conversation-other-theme.png`: the conversation beside the board in the dark theme.
- `conversation-popped-out.png`: the details in a window of their own: your prompt as a bubble, the agent's name and time over its reply, its numbered plan and folded runs.
- `conversation-show-earlier.png`: a long session opens at its latest 30 turns, with Show earlier turns at the top.

## 2026-12-30-capacity-strip

A capacity strip in the board header: one dot per agent slot, up to the agent limit, so you can see at a glance whether there is room to start more work. A hollow ring is a free slot, a filled dot an agent at work, a filled square an agent stopped mid-turn on you. Each dot names its slot and session for a screen reader and in its tooltip, and leads to its card; each card holding a slot says which one. A session takes a slot only while its agent is at work or blocked on you, so an idle session whose process stays open takes none, and the strip, the limit and the "more than you allow" warning count the same sessions. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `capacity-strip.png`: six of the eight sample slots taken, three by sessions waiting on a permission or a question and three by agents at work; every card holding a slot shows its number.
- `capacity-strip-overflow.png`: the limit lowered to three: "3 of 3 + 3 over" with a caution mark instead of more dots, three cards marked "Over the limit", and the warning banner counting the same six.
- `capacity-strip-phone.png`: the strip at phone width, under the counts, with the slot on each card.
- `capacity-strip-dark.png`: the dark theme, later in the run, with more sample sessions at work (9 of 12).

## 2026-12-30-slot-pools

The agent slots split into three pools, each with its own size in Autopilot → Limits: **Start** for sessions you start (from the board, a ticket or a feed item, and any the app can't tell apart, such as one started outside it), **Long** for long-lasting sessions on the Shelf, and **Auto** for sessions the Autopilot starts from its trigger rules. The header shows one pill per pool on a row of its own, wrapping onto another row when they don't fit: the pool's name, one numbered dot per slot (a ring for free, a filled dot at work, a filled square for needs you), how many are free, and its own "+ N over". Waiting for a free slot is per pool, so Autopilot work never uses up the slots for work you start, and shelving a session moves its slot from Start to Long. Each card says its pool and slot ("Auto 2 of 3"), and the "more than you allow" warning names the pool that is over. Settings saved with the single agent limit load with it as the Start size. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `slot-pools.png`: the samples' three pools on one row: Start 4 of 6 (three stopped on you), Long 2 of 4 (the two on the Shelf), Auto 2 of 3 (the two the Autopilot started); the cards say "Start 1 of 6", "Auto 2 of 3".
- `slot-pools-shelved.png`: a running session shelved: Start frees a slot (3 free) and Long takes it (1 free).
- `slot-pools-overflow.png`: the Start size lowered to three: the Start pill says "0 free" and "+ 1 over" with a caution mark, the other pills keep their room, one card says "Over the limit", and the warning names the Start pool.
- `slot-pools-phone.png`: the pills at phone width, Long and Auto wrapped onto a second row.
- `slot-pools-dark.png`: the dark theme, later in the run: the Autopilot has started two more sessions, so Auto (raised to 12 by an earlier check) has four taken, one of them waiting on you.

## 2026-12-30-slot-pool-colours

A card's coloured left edge now says its pool of agent slots instead of repeating its column: magenta for Start, teal for Long, gold for Auto, and a faint edge for a card that holds no slot, so the cards in a slot stand out. The pills in the header use the same colours (a mark beside each pool's name, and its dots), so a card and its dot match. The pool colours are apart from the status colours of the columns (orange, blue, grey, purple, green). Colour is never the only cue: each card still says "Start 1 of 6" or "Auto 2 of 3", and its spoken name says the pool; in high contrast the edges take the system's colours and the words tell the pools apart. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `slot-pools-card-edges.png`: the sample board: four magenta edges (Start), two gold (Auto), and faint edges on the finished cards; the pills' dots in the same colours.
- `slot-pools.png`: the three pills, each with its colour mark and dots.
- `slot-pools-overflow.png`: the Start size lowered to three, with one card over the limit, still magenta.
- `slot-pools-phone.png`: the pills and the cards' edges at phone width.
- `slot-pools-dark.png`: the dark theme, later in the run, with the Autopilot's sessions in gold.

## 2026-12-30-panel-resize

The side panels resize by their inside edges: the feed column, the details beside the board, and the notification dock at the right (or its top edge when docked at the bottom). Drag a handle, or reach it with Tab and move it with the arrow keys (Shift for bigger steps, Home and End for the smallest and largest size, Enter for the default); a double-click puts the panel back to its default size. The pointer shows a resize cursor and the handle a faint line, and a screen reader reads it as a splitter, such as "Resize the details panel". Each panel stays within its limits, the board always keeps room for a column, and in a smaller window the panels make way so nothing runs off the screen. The sizes are kept for the next start; pop-out windows keep their own, and on a phone the panels are pages with no handles. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `panel-resize-details.png`: the details dragged wider than their default, beside the board.
- `panel-resize-notifications-right.png`: the details and the notification dock, both made wider, the board keeping its column.
- `panel-resize-notifications-bottom.png`: the dock at the bottom, dragged taller.

## 2026-12-30-markdown-tables

Tables in an agent's reply now show as tables, not as lines of pipes (XAD-178). Each has a header row set apart, columns aligned as its separator row says (`:---`, `:---:`, `---:`), and the cells' own markdown: inline code, bold, links. A table wider than the message scrolls sideways inside its own box, and its cells wrap at a readable width. Pipes that don't make a table show as a code block. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI checks with `XTREMEAGENTDECK_UI_SHOTS`.

- `conversation-wide-table.png`: a finished session's details, scrolled to a six-column table in the agent's reply. Long cells are wrapped, and the columns past the panel's edge are reached by scrolling the table.
- `conversation-wide-table-scrolled.png`: the same table scrolled to its last column, while the conversation stays where it was.

## 2026-12-31-toolbar-wrap

The board's header no longer cuts off its buttons when the window is too narrow for them. When the title, the search box and every button fit on one line, they stay there, the buttons at the right end. When they don't, the buttons move to a line of their own under the title and wrap onto more rows as the window narrows, so every button stays whole and in reach at any width; before, they scrolled sideways out of sight. On a phone the search box keeps its own line and the buttons wrap under it. The buttons keep their order, names and tab order. A UI check resizes the window from 2400 down to 380 wide and checks that every button lies whole inside the window and the header. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `toolbar-wrap-2400.png`: a very wide window: title, search box and every button on one line.
- `toolbar-wrap-1440.png`: a usual desktop width: the buttons on a line of their own under the title, the last two wrapped onto a second row.
- `toolbar-wrap-820.png`: a narrow desktop window: the search box on its own line, the buttons in two rows.
- `toolbar-wrap-380.png`: phone width: the buttons in four rows, none cut off.

## 2026-12-31-repository-settings

Settings per repository, in a new **Repositories** section. Each repository the Deck knows is listed by folder with what is set for it, and Edit fills the form below. A repository can name an instructions file that every Autopilot session started there reads first and follows, as the repository owner's rules; when it is set but missing, nothing starts and the Autopilot log says why. New worktrees now start from the latest main branch of the remote (fetched first), and a repository can add the setup a new worktree needs: setup steps run in order, local files git ignores copied from the main checkout, and a block of development ports of its own. Remote, main branch and branch prefix default to what git reports and today's naming. A setup step that fails keeps the worktree and still starts the agent, and the card says what went wrong. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `repository-settings.png`: the Repositories section after saving a made-up repository with an instructions file, two setup steps and ports from 5100; the other rows are the sample board's repositories, with nothing set.
- `repository-settings-setup.png`: the rest of the form: setup steps, local files, ports, remote, main branch and prefix, with the summary of what will be saved and the Saved message.
- `repository-settings-again.png`: Settings opened anew and Edit pressed: the saved instructions, steps and port read back into the form.
- `card-setup-failed.png`: a sample card whose worktree setup failed: the card says which step and why, under its ticket.

## 2026-12-31-folder-pools

A session started outside the Deck used to count against the Start pool, whatever it was. Autopilot → Limits now has two boxes beside the pool sizes, "Folders that count as Auto" and "Folders that count as Long", for folder-name patterns such as `auto-*` or `long-*`, separated by commas. A pattern matches the session's working folder name or its worktree name, case ignored, with `*` for any characters. The rules go in this order: on the Shelf, Long; started by the Autopilot's own trigger, Auto; then the folder patterns (Auto's first, then Long's); anything else, Start. Both boxes are empty by default, so nothing changes until someone fills one in. The card's slot, its edge colour, the header's pills, the limits and the over-limit warning all go through the same rule, and saving the patterns moves the cards and pills at once, without a restart. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`; the sample session "Arrow keys move between cards" works in a worktree named `pool-check-keyboard`, made for the check.

- `folder-pools-limits.png`: Limits with `Pool-Check-*` saved as a folder that counts as Auto; the saved message names it.
- `folder-pools-board.png`: the board right after: "Arrow keys move between cards" shows "Auto 3 of 3" with the Auto edge, the Auto pill is full and Start has one more free slot.

Later the same day, the slot rule changed: only an agent at work holds a slot. A session stopped mid-turn on your permission or question holds none, so its card no longer shows "Start N of M" and its edge is faint until it works again; the header's dots are now only free (a ring) or running (a filled dot), and a pill's spoken name and tooltip say free means no agent is at work in it now. With the sample sessions that makes Start 1 of 6. The shots above stay as they were taken; these show the new rule.

- `waiting-holds-no-slot.png`: the board with the new rule: Start 1 of 6, "Feed panel beside the board" (stopped on a permission) with no slot and a faint edge, "Arrow keys move between cards" in Start 1 of 6.
- `folder-pools-board-at-work-only.png`: `Pool-Check-*` saved again under the new rule: "Arrow keys move between cards" in Auto 3 of 3, and Start 0 of 6.
- `auto-pool-overflow.png`: the Auto size set to one with two Autopilot sessions at work: "+ 1 over" on the Auto pill, a card over the limit, and the warning naming the pool.

## 2026-12-31-ticket-from-card

A session can now become a ticket from its card or its details, with labels, in two or three clicks. The tag button on a card (or Create ticket in the details) opens a short form in the session's details, in place of the conversation, filled in from the session: the summary from its title, the description from its task and the agent's latest summary with its branch and folder, the project from the board's scope (blank means the project reports go to), and the issue type. Labels are typed freely; the ones used lately, the defaults and those on the feed's tickets are offered as one-click suggestions, and "Make these the defaults" sets the labels every new ticket starts with. The host files the ticket with its own connection, so it works the same from a companion, and ties it to the card, which shows it like any other ticket, with its link. No connection, no permission, a refused label or issue type all show in the form in plain words. All shots use the made-up sample sessions (`--sample-sessions`) and the sample ticket source, taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `ticket-form.png`: the form opened from a card, filled in from the session, with two labels typed and Story picked as the issue type.
- `ticket-form-labels.png`: the same form scrolled to the labels, read back one by one under the box, and the description filled in from the session.
- `ticket-created.png`: the ticket created: its new key with a link in the form, and the same key on the session's card.
- `card-shows-new-ticket.png`: the board again, the card showing the new ticket, and the ticket in the Feed, ready to be picked up.

## 2026-12-31-numbered-slots

A session started outside the Deck in a folder or worktree named `auto-N`, `long-N` or `start-N` (case ignored) now counts in that pool with nothing set, and holds slot N of it: a scheduled task that runs in a worktree named `auto-3` shows as Auto slot 3, on its card ("Auto 3 of 10") and as the third dot of the Auto pill. The rules still go Shelf (Long), then the Autopilot's own trigger (Auto), then the folder's name (the built-in names first, then the Limits' patterns), then Start. Sessions with no number fill the lowest free slots around the numbered ones. When two sessions ask for the same number, the one already in that slot keeps it (else the one at work longer), and the other takes the next free slot; a number beyond the pool's size does the same, and when the pool is full it runs over. A shelved `auto-2` counts as Long, in no particular Long slot. The patterns in Autopilot → Limits still work as before, and the text beside them says these names count automatically. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`; the sample session "Pair a phone with the host" now runs in a worktree named `auto-2` instead of being started by the Autopilot.

- `numbered-slots-board.png`: the sample board searched for "Pair a phone", with no folder patterns set: that session, in its `auto-2` worktree, shows "Auto 2 of 3" with the Auto edge, and the Auto pill has its first two dots taken (the first is "Settings page with Connections", started by the Autopilot).
- `numbered-slots-limits.png`: Autopilot → Limits with both pattern boxes empty (their placeholders now suggest `bot-*` and `watch-*`), and the text below them saying folders named `auto-N`, `long-N` or `start-N` count automatically.

## 2026-12-31-slot-menu

A slot dot in the header's pills (Auto, Start, Long) now opens a small menu instead of going straight to the session's details: **Open in the Deck** opens its details beside the board, as the dot did before, and **Open in its agent** opens it in the agent tool it runs in, such as Claude Desktop, the same way the card's open button does. When the agent can't take the session (it runs in a terminal, or this is a companion away from the desktop that runs it), that item is greyed out and says why. The menu is built from one list of slot actions, so more can be added. A click, a tap, Enter or Space opens it; the arrow keys move through it and Escape closes it, giving the focus back to the dot. Free dots do nothing. All shots use the made-up sample sessions (`--sample-sessions`), driven from the keyboard.

- `01-enter-on-a-dot-opens-its-menu.png`: Enter on the first Start dot opens its menu under it, with both choices.
- `02-open-in-its-agent-sample-reports.png`: Open in its agent, picked with Down and Enter: the sample opener reports at the bottom right that it opened the session (and runs nothing).
- `03-open-in-the-deck-details.png`: Open in the Deck, picked with Enter: the session's details open beside the board.
- `04-phone-menu.png`: the same menu opened from a Long dot on a phone-wide window (opened through the dot's click, the path a tap takes).

## 2026-12-31-feed-new-ticket

New work often starts as an idea rather than a ticket. The Feed's header now has a **New ticket** button, on the desktop, on a phone and in the popped-out feed. It opens the same ticket form as a session's card, blank, at the top of the Feed: summary, project, issue type, labels with their suggestions and defaults, and a description. The filters step aside while it is open, so the form has room on a phone too. With **Start an agent on it** left off, the ticket is filed and shows in the Feed just below the form. With it on, the form asks for the repository (the scope's, or the last one used, to begin with), and once the ticket is filed, work starts on it at once, the way Start work does: a branch and worktree of its own named after the new key, the ticket as the task (after the repository's instructions, when it has any), and a Start slot, or a wait for one. The ticket moves to In Progress, and the session's card links to it. The host does all of it, so a companion does the same. Autopilot › Triggers gains an **auto-start label**, blank by default: a ticket filed with the choice on also gets it, so trigger rules treat it the same way whoever files it, and the Autopilot never starts it a second time. All shots use the made-up sample sessions (`--sample-sessions`) and the sample ticket source, taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`, in the dark theme the test machine was set to.

- `feed-new-ticket-form.png`: the form opened from the Feed's New ticket button, blank, with a summary and a label typed; the filters step aside while it is open.
- `feed-new-ticket-filed.png`: filed with the choice off: its key with a link in the form, and the new ticket in the Feed just below, ready to start work on.
- `feed-new-ticket-start-agent.png`: the next ticket with Start an agent on it ticked: what it does, and the repository the agent will work in.
- `feed-new-ticket-started-message.png`: filed and started: the new key, the branch and worktree the work started in.
- `feed-new-ticket-started.png`: the board right after: a session for the new ticket in Working, in a Start slot, its card linked to the ticket.
- `feed-new-ticket-phone.png`: the Feed tab at phone width with the form open from the same button.
- `feed-new-ticket-popped-out.png`: the popped-out feed, with New ticket in its header.

## 2026-12-31-open-card-border

The card of the session you have open in Claude Desktop gets a border, so with many cards on the board you can see at a glance which one you are working in. The host reads which session Claude Desktop has selected from its window's title, every second and a half on Windows (elsewhere it does nothing), and marks that one card; the mark travels to every companion with the card. Select another session and the border moves to its card; close Claude Desktop or leave no session selected and it goes. The border is more than twice as thick as a card's usual edge, so it shows by its shape and not by colour alone: near-black in the light theme, white in the dark one, and the system's highlight colour in high contrast. A screen reader says "open in Claude Desktop" in the card's name. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`; the check stands in for Claude Desktop by setting the selection on the sample host.

- `open-card-border-dark.png`: "Feed panel beside the board" selected: its card in Needs you has the white border.
- `open-card-border-light.png`: the same in the light theme, with a near-black border.
- `open-card-border-moved.png`: "Settings page with Connections" selected instead: the border has moved to its card in Working.
- `open-card-border-high-contrast.png`: high contrast, where the thicker border marks the card.

## 2026-12-31-notification-replies

A "needs you" notification offers **Go ahead** and **Stop here** only when the reply can actually reach the session. The host now works that out for every card and sends it to every companion with the card: a reply reaches a session the Deck's hooks hold for an answer, or one at work (it gets the reply at its next stop), or a session started in a terminal that has ended (the reply picks it up again there, as before). A session waiting in its own window can't be reached. Neither can a session that belongs to Claude Desktop (started there, or open there now) unless the hooks hold it: its notification says to answer it in Claude Desktop and offers **Open in Claude Desktop** and **Open the card** instead, and its details swap the reply box for the same button. No reply, from any route, picks a Claude Desktop session up in a terminal any more, so the same conversation is never open in two places. The notification shows the whole question, scrolling when it is long, where it used to show the card's one line, cut short. It goes as soon as its session no longer waits for an answer or the process it waited in ends, and a button press checks again on the device and on the host, so an old notification sends nothing. All shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`. The "before" shots come from the previous main with only a shot-taking check added; the "Screenshots for the README" sample stands for an ended session started in Claude Desktop.

- `notification-replies-before-desktop.png`: before: the ended Claude Desktop session's notification offers Go ahead and Stop here, which would have picked it up in a terminal.
- `notification-replies-before-details-desktop.png`: before: its details offer a reply box that does the same.
- `notification-replies-before-question.png`: before: the question as the card's one line, cut at 130 characters.
- `notification-replies-after-desktop.png`: after: no quick reply; it says to answer it in Claude Desktop, with Open in Claude Desktop and Open the card.
- `notification-replies-after-details-desktop.png`: after: its details say the same, with Open in Claude Desktop where the reply box was.
- `notification-replies-after-deliverable.png`: after: a session the hooks hold for an answer offers Go ahead and Stop here under the whole question, which scrolls.

## 2026-12-31-background-work

A Claude Code session often ends its turn while work of its own runs on in the background, such as a test run or a build. Its agent picks up again by itself when that work reports back. The board used to count any ended turn as waiting for you, so such sessions filled Needs you, sent "waits for you" notifications and joined "N sessions need you". Now the board reads the session's transcript, where Claude Code records the start of each background task and the notice that reports it finished. While work started in the turn that just ended still runs, the session sits in Working with a detail line such as "Running in the background: tests". It keeps its agent slot and raises no notification. It goes to Needs you once that work has finished and the agent has stopped, or at once when it asks you something. Companions see the same state, because it travels with the card. Both shots use the made-up sample sessions (`--sample-sessions`) and were taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `01-working-in-the-background.png`: "Arrow keys move between cards" in Working, holding Start slot 1, its detail "Running in the background: tests", with no notification.
- `02-finished-needs-you.png`: the same session once its tests have reported back and the agent has stopped. It is in Needs you, and its "waits for you" notification is in the dock.

## 2026-12-31-numbered-slot-holds

A session in a folder or worktree named `start-N`, `auto-N` or `long-N` now holds slot N of that pool until its session is archived. That holds while it works, while it waits on you or on someone else, when it is paused or put on the Shelf, and after its process has ended: the folder is still there, so the slot stays taken. Any other session still holds a slot only while its agent works. Several sessions open in the same numbered folder share its one slot. A card that holds its slot without working says why after the slot: "Start 4 of 6 · waiting", "· paused" or "· archive to free". Both shots use the made-up sample sessions (`--sample-sessions`), where "Encrypt messages end to end" waits for its review in a `start-4` worktree, taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `01-before-start-4-free-while-its-session-waits.png`: before. The Start pill shows 1 of 6 (5 free): the session in `start-4` isn't working, so its slot showed as free.
- `02-after-start-4-held-until-archived.png`: after. Start shows 2 of 6 (4 free): dot 1 is the session at work, and dot 4 is held by the session waiting in `start-4`.

## 2026-12-31-slot-tags

A card whose session works in a numbered slot's folder (`start-N`, `auto-N`, `long-N`) now shows the slot as a tag, in the colour of its pool, in any column. Its tooltip and screen-reader name say "Works in slot start-4 (the start-4 folder)", the card's spoken name says "works in slot start-4", and search finds the card by the slot's name. The same card template is used on the desktop, on a companion and at phone width. Both shots use the made-up sample sessions (`--sample-sessions`), taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `slot-tag-search.png`: search for "start-4" narrows the board to "Encrypt messages end to end", waiting in Ready to review, with its pink `start-4` tag above its "Start 4 of 6 · waiting" slot line.
- `slot-tag-phone.png`: at phone width, the card of "Pair a phone with the host" with its yellow `auto-2` tag (the card alone, drawn on a transparent background, since the header fills a phone's first screen).

## 2026-12-31-desktop-helper

Archiving a card can now archive its session in Claude Desktop too, and putting a card back can put it back there. Slot sessions get their slot-first names in Claude Desktop the same way. Claude Desktop can only be changed by Claude's own session tools, so a helper does it: a Claude Code session in Claude Desktop, started from the instructions the Autopilot page copies. It waits in a background command that writes a heartbeat and uses no agent usage, wakes when the board asks something, acts only on checked requests, and says how each went. The Autopilot page shows whether a helper is listening. Archiving in Claude Desktop is off until it is turned on there, under a warning about worktrees and side sessions. The shot uses the made-up sample sessions (`--sample-sessions`) and was taken by the app's own UI check with `XTREMEAGENTDECK_UI_SHOTS`.

- `desktop-helper-autopilot.png`: the Claude Desktop section of the Autopilot page. No helper runs in the samples; the setting is off, with its warning, the helper's instructions, and the buttons to copy them and save.

## 2027-01-01-feed-unread-dot

The blue unread dot in the feed stays level with the first line of the title, beside the ticket key. It used to be centered on the whole title, so it dropped between the lines when a title wrapped. It follows the first line at any Windows text size. All shots use the made-up sample sessions (`--sample-sessions`).

- `01-before.png`: before. The dot of "Outlook inbox as a feed source" sits between its two lines, lower than DECK-38.
- `02-after.png`: after. The dot is level with DECK-38, one-line titles look as they did, and read items have no dot.
- `03-after-larger-text.png`: after, with text at 150%.
