# XtremeAgentDeck

**Run your AI coding agents from anywhere: one board for every session, everything that feeds them, and everything waiting on you.**

XtremeAgentDeck is a cross-platform app, built with [Uno Platform](https://platform.uno), for developers who work through several AI coding agents (such as Claude Code) at once. It runs next to your agents on your desktop and puts them on a board you can see and drive from your phone, a browser or another computer.

> XtremeAgentDeck is our entry for **UNO TANK** (Uno Platform, finals at UNOCONF 2027).

**[Try the live demo in your browser](https://russshumate.github.io/XtremeAgentDeck/)**: the whole app, running on made-up sample sessions, with nothing to install. ([How it's hosted](docs/hosting.md).)

![The XtremeAgentDeck board on desktop, light theme](docs/images/board-light.png)

<p>
  <img src="docs/images/board-dark.png" alt="The board in the dark theme" width="68%">
  <img src="docs/images/board-phone.png" alt="The board on a narrow screen, with Needs you on top" width="28%">
</p>

---

## The story

We spent two weeks on a cruise, with our agents still working at home. The ship's Wi-Fi was fine, and we reached the desktop with Remote Desktop from our laptops. The connection was never the problem. The problems were the same ones we have sitting at the desk:

- We couldn't tell at a glance which sessions were done, stuck or waiting on us.
- New tickets and teammates' messages piled up unseen.
- Agents that could have started on new work sat idle until we noticed.

Remoting back into the desktop only added a layer: a whole desktop squeezed into a laptop window, just to read one line or answer one question. A companion app running locally on the laptop would have been the better way to work: its own window, its own board and inbox, talking to the agents on the desktop.

Coding with agents changed the developer's job from writing changes to keeping several agents moving. That job needs organizing, at the desk or away from it. XtremeAgentDeck is the tool for that job, and it works wherever you are.

## The problems it solves

1. **One home for your sessions, reachable from anywhere.** Running an agent app on each of your devices gives you a separate set of sessions on each one, and none of them knows about the others. Remoting back into the desktop works, but it means driving a whole desktop through a window. XtremeAgentDeck keeps every session on one primary desktop, the single source of truth, where your agents and your code stay. On your laptop, phone or a browser it runs as a local companion app, a window onto that desktop: you follow a session, answer it, steer it and start new ones there. A slow or unreliable connection doesn't stop you either: the companion exchanges small updates instead of streaming a screen, keeps working through dropouts and catches up when the connection returns.
2. **Seeing where every session stands.** Every session is a card on a board, in a column that says what it is waiting for: you, a review, a test run, a free slot. Lanes group them by project, and the ones that need you are always on top.
3. **Seeing everything that feeds your work.** Issue trackers (Jira first), email (Outlook first) and messages from teammates' agents, in one feed next to the board. You can act on an item where it appears, and turn any item into work for an agent.
4. **Starting work without waiting for you.** Triggers start an agent when new work arrives, such as a ticket assigned to you. Rules decide which work starts on its own, which gets read and summarized first, and which waits for you.
5. **One inbox for approvals.** Agents working unattended stop at things only you can decide: a permission prompt, a push, a deploy, an email. They all land in one inbox, ranked by urgency, with enough context to decide from your phone.
6. **Catching up after time away.** A "while you were away" digest: what finished, what shipped, what is stuck and why, and what needs you first.
7. **Guardrails for unattended work.** Limits on how many agents run at once and how much they spend, actions an agent never takes without you, and a kill switch that stops everything from your phone.
8. **Remote control you can trust.** Each device is paired with your desktop by scanning a code and can be revoked at any time. Traffic is end-to-end encrypted, nothing is exposed without signing in, and every remote action is logged.
9. **Following work to the finish.** A card follows its work past the session: pull request opened, checks passed, merged, deployed, ticket closed. It is done when the work is.

## Why Uno Platform

The problem is cross-platform by nature, so the app is too:

| Device | What you do there |
|---|---|
| **Desktop** (Windows, macOS, Linux) | The host: runs next to your agents, owns the board, the feed and the triggers. The full board for when you're at your desk. |
| **Phone** (iOS, Android) | The approvals inbox, the *Needs you* view, answers and steering, the kill switch. |
| **Web** (WebAssembly) | The full board from any browser, on any machine. |

One C# and XAML codebase covers all of them. That is what Uno Platform is for, and it lets a small team build the host and its companions together.

## How it works

The board at the top, the search and the feed shots show the app at work on its own development: its real sessions and tickets, scoped to this project. The rest use made-up sample sessions (`--sample-sessions`), so no message, folder or account of a real session shows.

1. Every session is a card on the board, and the ones in **Needs you** say what they need: a permission to grant, a question to answer, or just your turn to reply.

   ![Needs you cards with Permission, Question and Your turn badges](docs/images/how-1-needs-you.png)

2. Click a card to open its details beside the board: branch, folder, times, and the session's conversation, read like a chat. Your prompts are bubbles on the right, the agent's replies are text with their formatting, and each run of tool calls folds into one line ("Read 3 files, ran 4 commands") that opens to list them, with any failure kept in view. It opens at the latest turn and follows the session as it goes on.

   ![A card's details open beside the board](docs/images/how-2-details-beside.png)

3. On a phone-sized window the same details open as a page of their own, with a back button.

   <img src="docs/images/how-3-details-phone.png" alt="The card details as a page on a narrow screen" width="320">

4. When a finished session no longer needs a place on the board, archive it from its details. Sessions whose branch is merged move to **Ready to archive** on their own, with an Archive button on the card, even while their Claude process is still open: once such a session has ended its turn without a question (other than whether to archive it), left nothing uncommitted and had work of its own merged (on any remote's main branch). One that has only just started stays in **Needs you**, and a worktree is never removed while a session runs in it. An ended session that left uncommitted changes, commits not merged or pushed, or an open ticket stays in **Ready to review**.

   ![The Archive button in the details of a finished session](docs/images/how-4-archive-button.png)

   Work that waits on something outside the agent (an answer to an email, a design review) can be **paused** from its details, with a note on what it waits for. It stays in **Paused**, showing how long, until you resume it or send it new work, and the board remembers it after a restart.

   ![A paused card with its note, and Resume in its details](docs/images/paused-card.png)

   Sessions meant to run for weeks (one that watches something, say) go on the **Shelf** instead: off the board, still running, and staying there whatever they do, unlike an archived card, which comes back when its session does something new. The Shelf button counts them and says how many need you, and one click puts a session back. The Shelf is remembered after a restart, on the device that keeps it.

5. Archived cards leave the board, and the archive button shows them again, dimmed, so you can put one back. A session archived in Claude Desktop leaves the board too, and gives back its numbered slot. To archive in Claude Desktop from the board too, and to name slot sessions after their slot there, turn it on in **Autopilot** and start the helper session it offers: see [The board and Claude Desktop](docs/claude-desktop.md).

   ![The board showing an archived card, dimmed](docs/images/how-5-archived-shown.png)

6. To start new work, open **New session**, pick a repository and describe the task: the agent starts in a new branch and worktree of its own.

   ![The New session form filled in with a repository and a task](docs/images/how-6-new-session.png)

7. The feed sits beside the board: the tickets assigned to you and the ones you watch that changed, in the board's scope, each with **Start work** and a link back. The **Feed** button hides it.

   ![The feed of tickets beside the board](docs/images/feed-beside-board.png)

8. **Start work** on a ticket opens New session already filled in: the ticket as the task, with a link back, and a branch named after its key. If the ticket already has a session, the form offers to go to it instead.

   ![New session filled in from a ticket](docs/images/feed-start-work.png)

9. On a phone-sized window the board and the feed are two tabs.

   <img src="docs/images/feed-phone-tab.png" alt="The Feed tab on a narrow screen" width="320">

10. **Settings** (the gear) holds the connections. Jira takes a site, an email and an API token; the token goes to the system's secure store, never to a file.

    ![Settings with the empty Jira connection form](docs/images/settings-connections.png)

Every card says which tickets its session works on, however it was started: the key from its Source link, from its branch name (`agent/shop-41-…`) or from its title, with the ticket's status and epic and a link to it. A key found only in a branch or title shows once the feed's sources know the ticket, so a branch like `fix-3-typos` shows nothing. Search finds a card by its ticket's key, status or epic.

The agent's icon on a card (or **Open** in its details, Ctrl+O) brings the session up in Claude Desktop, ready to type, whether it is running or ended, with `claude --desktop --resume` from the session's folder (Claude Code 2.1.285 or later, and a Claude subscription). A session still running in a terminal stays there. When Claude Desktop can't take a session, its details say why and offer **Resume in a terminal** instead.

Search narrows the board to the sessions that match, in every column at once, and the Feed to the items that match, with the same rule. Under the Feed's filters, a button per source shows only that source's items, and **Unread only** shows what changed since you last looked at it (acting on an item or starting work on it marks it seen; **Mark all read** clears them all). What you have seen is kept on this device.

The board works from the keyboard: Tab to a card, the arrow keys move between cards and columns (and on into the next project), Enter opens a card, Escape closes it, Ctrl+F or / jumps to the search box, and Ctrl+N starts a new session. A side panel takes the focus when it opens and gives it back to the card when it closes. Every control has a name for screen readers, and a card reads out its title, its column and what it waits for, its project and how long ago it last did something.

The app follows the system's **high contrast** theme and its **reduce motion** setting on Windows, macOS and Linux (GNOME), and Settings > Display can turn either on for the app alone. In high contrast the system's colours are used throughout, including the status colours and the agent marks.

![The board filtered by a search](docs/images/board-search.png)

## How it fits together

- **The host** runs on your primary desktop. It discovers agent sessions on the machine, reads what the agent tools already write locally, starts and stops agents, polls the feeds and runs the triggers. It is the single source of truth.
- **Companions** show the host's board and send it commands. They hold no state of their own. A companion runs on the host desktop too, because the board, the feed and the inbox are a better way to work than the agent app's own window alone. The same companion runs on a laptop, a phone or in a browser.
- **The link** between a remote companion and the host is a paired, end-to-end encrypted connection, directly on the local network or through a relay from anywhere else. The relay only passes messages; it cannot read them. On the host desktop the companion talks to the host directly. Your code never leaves your desktop.

## Plan

Four weeks, set against the UNO TANK dates: final submission **January 20, 2027**, finals **January 27, 2027**.

| Phase | Dates | What gets built | Problems | Contest |
|---|---|---|---|---|
| **0. Foundation** | Dec 21 – Dec 23 | Uno solution for desktop, WebAssembly, Android and iOS; the board screen; builds in GitHub Actions | | Step 1: first screen |
| **1. The board** | Dec 24 – Dec 29 | Session discovery and states, live updates, lanes, search, card details, starting and archiving sessions | 2 | |
| **2. Remote** | Dec 30 – Jan 4 | Host and companion link through the relay, device pairing, follow and answer a session from the phone, approvals inbox, kill switch | 1, 5, 8 | Step 2: screen collage |
| **3. The feed** | Jan 5 – Jan 10 | Jira, Outlook and teammates' agents in one feed; act on an item; turn an item into agent work | 3 | Step 3: app video |
| **4. On its own** | Jan 11 – Jan 15 | Triggers with rules, guardrails, follow-to-finish, the away digest | 4, 6, 7, 9 | Weekly check-in |
| **5. Polish and submit** | Jan 16 – Jan 20 | Accessibility, reduced motion, first-run experience, final video and collage | | Final submission |

Remote comes early on purpose: it is the part with the most unknowns (connections that drop, battery and background limits on phones) and the reason the app exists.

### After the contest

- More feeds: GitHub pull requests and checks, Teams and Slack, calendar.
- More agent tools beyond Claude Code.
- Team boards: several developers' agents on one board.
- Voice input on the phone, usage and cost per session.
- **Push instead of polling.** Jira (webhooks), Outlook (Microsoft Graph change notifications) and GitHub (webhooks) can notify on change. Each needs a public HTTPS endpoint, so a small cloud receiver (such as an Azure Function) does three things:
  - takes the webhook and checks its signature;
  - passes a short "source X changed" signal to the host, through the relay the app already uses for companions (or a hub such as Azure SignalR Service);
  - lets the host re-read only that source.

  The receiver also renews subscriptions: Graph mail subscriptions last about 3 days, and app-registered Jira webhooks 30 days. Until then the feed polls, about every minute for the issue tracker.
- **Watch local files instead of polling.** Agent session files and git folders are watched for changes rather than read on a timer.

## How we're building it

XtremeAgentDeck is built with AI-assisted development, the subject of the contest:

- **Claude Code** (Anthropic), with the **Claude Opus 5.5** and **Claude Opus 5.6** models: a coordinating session per phase, starting a session per area of work, each in its own worktree and branch.
- **Uno Platform MCPs**: the documentation MCP and the App MCP, so the agent can look up the current Uno Platform docs, run the app, inspect its visual tree and verify each change in the running app.

[docs/ai-tools.md](docs/ai-tools.md) is the short description for the submission, with every AI tool used and how the work was checked.

## Install on Windows

Download `XtremeAgentDeck.App-win-Setup.exe` from the newest [release](https://github.com/russshumate/XtremeAgentDeck/releases) and run it. It needs no administrator rights and no .NET, and adds a Start menu and a desktop shortcut. The installer isn't signed yet, so Windows may warn about it the first time: choose **More info**, then **Run anyway**.

The app looks for a new version when it starts and every four hours, and downloads it in the background. **Restart to update** then shows at the top of the board; the app never restarts by itself. **Settings > About** shows the version and has **Check for updates**. Agents keep running through the restart, but while the app is closed nothing stops them at the steps that need you, so it warns first when one is working on its own.

![Restart to update at the top of the board](docs/images/progress/2026-12-28/restart-to-update.png)

Uninstall it from Windows Settings like any other app. That also takes its hooks out of Claude Code's settings. Your settings and history stay, in `%LocalAppData%\XtremeAgentDeck`.

### Make a release

1. In GitHub, open **Actions > Windows installer > Run workflow** on `main`, and give a version higher than the last one, such as `0.1.0`.
2. It builds the installer, runs the UI checks on the packaged app, and puts the files in a **draft** release. Nobody gets it yet.
3. Try the installer from the draft, write the release notes, and choose **Publish release**. Installed copies find it on their next look.

To make an installer on your own machine, publishing nothing: `./installer/pack-windows.ps1 -Version 0.1.0`. The files land in `artifacts/installer`.

## Build and run

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and the Uno Platform tooling. Run [`uno-check`](https://aka.platform.uno/uno-check) once to install what is missing.

```shell
# Desktop (Windows, macOS, Linux)
dotnet run --project XtremeAgentDeck -f net10.0-desktop

# Browser (WebAssembly); needs: dotnet workload install wasm-tools
dotnet run --project XtremeAgentDeck -f net10.0-browserwasm

# Tests
dotnet test XtremeAgentDeck.Tests
```

Release builds for every platform (Windows, macOS, Linux, Android, iOS and the web) come from the **Release builds** workflow, started by hand; [docs/releasing.md](docs/releasing.md) says what each one is and which secrets sign it.

The solution:

| Project | What it holds |
|---|---|
| `XtremeAgentDeck` | The Uno Platform app (single project, Fluent theme, MVUX) for desktop, WebAssembly, Android and iOS |
| `XtremeAgentDeck.Core` | Plain .NET: sessions, board columns and the rules that arrange them, with no UI |
| `XtremeAgentDeck.Tests` | Unit tests for `XtremeAgentDeck.Core` |
| `XtremeAgentDeck.Hub` | The [Hub](#the-hub-the-host-without-a-window): the host as a program of its own, without a window |
| `XtremeAgentDeck.Relay` | The optional [relay](docs/relay.md) that passes encrypted messages between a host and companions on other networks |

**The first time it starts**, the app opens a welcome beside the board. It says whether it found Claude Code and how many sessions it put on the board (with none, the board shows made-up sample sessions to try things on), then offers the rest of the setup, each step skippable: install the hooks that let you answer sessions from anywhere, pair a phone or laptop, and connect the feeds. A box there swaps your own sessions for the sample ones from the next start, for a demo. Settings > Getting started shows the welcome again; `--first-run` shows it at start even on the sample sessions.

On a desktop with Claude Code the board shows its real sessions; run with `--sample-sessions` to see the made-up ones instead, or `--claude-home <folder>` to read another Claude Code data folder.

The board reads files Claude Code writes for itself, which are not a published format and can change with any update. The reader is checked against recorded files from several Claude Code versions (`XtremeAgentDeck.Tests/Recorded/claude-code`), skips record types it doesn't know, and falls back to what it can still read. A session whose file can't be read at all still gets a card, saying **Couldn't read this session** and why. When a Claude Code newer than the checked versions shows up, the header says so.

To focus the board on one part of your work, describe it in `scopes.json` in the app's data folder (`%LOCALAPPDATA%\XtremeAgentDeck` on Windows, `~/.local/share/XtremeAgentDeck` on Linux, `~/Library/Application Support/XtremeAgentDeck` on macOS), or point `--scopes <file>` or `XTREMEAGENTDECK_SCOPES` at another file. A session belongs to a scope when it works in one of the scope's repositories (worktrees included), or when its title, first prompt or branch mentions one of its ticket keys. A picker in the header switches between the scopes and all sessions, and the board remembers the choice.

```json
{
  "active": "Storefront",
  "scopes": [
    { "name": "Storefront", "repositories": ["~/code/storefront"], "keyPrefixes": ["SHOP-"] }
  ]
}
```

### The feed

The **Feed** is the board's first column on wide screens (the **Feed** button hides it) and a tab of its own on phones. It holds the open work waiting to be started in the board's scope, from every source, newest first: each item shows its source, why it is there (assigned to you, changed, or open), who and when, its status, and a link back. With Jira connected it shows every open ticket in the scope's projects (or the connection's), whoever has it, with no cap, and the tickets you watch that changed in the last week, read about once a minute; with no project to go by, only the open tickets assigned to you. **Mine** and **Changed** narrow the column to what is assigned to you or changed this week. Once a ticket has a session on the board it leaves the Feed, and the session's card takes its place (archiving the session gives it back). The footer says how each source is doing.

**Act** (the … button on an item) acts on it where it appears, and every action goes back to its source: comment on a ticket or issue, reply to a teammate (it becomes their turn), assign it to you, move a ticket to another status, label or close an issue, close a conversation. **Dismiss** takes an item out of the feed until it changes, and **Snooze** until later; those stay on this device. Outlook mail can be dismissed and snoozed; replying to mail is left to Outlook.

**Start work** on an item opens New session already filled in: the item's text as the task, a branch named after its key (`agent/shop-41-show-delivery-dates`), and the scope's repository. The task ends with a `Source:` link, so the session's card links back to the ticket.

Starting a ticket twice doesn't make a second copy of the work. When the ticket already has a session, the form shows it with **Go to it**. When a branch for the ticket already exists (yours, or one a teammate pushed to origin), the form offers **Start on that branch**, in its worktree if it has one; a second branch is made only when you ask for one. Once the agent starts, the ticket moves to In Progress in Jira, and the form says if that didn't work.

**GitHub** brings in, for the repositories you choose, the open issues assigned to you, the ones that mention you, pull requests you are asked to review, and issues you are part of that changed this week. Connect it with a fine-grained token (kept in the secure store, never sent to companions). Start work on an issue names the branch after it (`agent/storefront-12-…`) and links back, and an issue's repository ties it to the scope whose repository has that name.

**Teammates' agents** leave hand-offs, questions and bug reports in a folder you share with them (synced, or in a repository), one JSON file per conversation: `subject`, `kind` (`handoff`, `question`, `bug-report`, `fyi`), `from`, `to`, `closed`, and `messages` (each `from`, `at`, `text`). The feed shows the open ones you are in, tagged with who sent them and whose turn it is: whoever wrote last waits on the other. A session started from a conversation links back to it, and when a teammate replies, its card comes back to **Needs you**. Set the folder and your name in Settings > Connections.

**Report an issue** (the bug button in the header) files a problem with the app as a ticket in the app's own project: your words, the app's version, the screen and its last log lines, all masked like anything that leaves the desktop. The ticket shows in the Feed, so an agent can pick it up. Choose the project in Settings > Connections > Jira (**Project for reports**); blank uses the first project watched.

### Windows of their own

On the desktop, the board, the Feed, the approvals inbox, a card's details and the dashboard each have a pop-out button that opens them in a window of their own, to put on another screen: the board on one monitor, the Feed and a session on another. A popped-out view stays live, and the main window gives it up until its window closes. The details window shows whichever card you open on the board. The app remembers which views were out, where and how big, and opens them there on the next start; a window whose screen is gone comes back on the main screen (on Windows; elsewhere it goes back to its saved place). Browsers and phones keep one window, so the button isn't there.

### The dashboard

**Dashboard** (in the header, Ctrl+D; a tab of its own on a phone) shows how much work is getting done, and how, beside the Feed: pick a range (this week, the last 7 or 30 days, the period, or your own dates), and it follows the board's scope. The key figures sit on top (tickets closed, sessions run, pull requests merged, agent cost, checks passed first time, time to finish a ticket, time waiting on you), with the charts below:

- **Tickets closed** each day, from the Jira and GitHub sources, with the average; pick a day (tap it, or the arrow keys on the chart) to list its tickets.
- **Opened and closed**, with the open backlog as a line: is work being finished faster than it arrives?
- **Agent sessions** started and finished each day, the most that ran at once, and how they ended (merged, reviewed, abandoned).
- **Pull requests** opened and merged each day, and how often their checks passed on the first run.
- **Time to finish**: a ticket from its first session (or its opening) to done, and how long sessions run, as a median, the middle half and the slowest five.
- **Time waiting on you**: how long sessions sat in Needs you before you answered, per day and per session.
- **Usage and cost** per day, with the daily spend limit from Autopilot as a line and the agents' working hours over it, and the cost per project.
- **By project**: the same measures split by project (the first board scope the work falls in, else its own project).
- **Summary to copy**: the week in a few lines (what was closed, run and merged, the times, the cost, and what shipped), ready for a check-in.

The figures come from the daily history the host keeps in `history.json` in its data folder, beside the paused sessions: tickets with when they were opened and closed, sessions with when they started and ended, how they ended, their waits and their cost per day, and pull requests with when they were opened and merged and how their first checks went. The first run backfills 120 days of tickets from the ticket sources and dates sessions from their transcripts. Companions read it from the host, masked like everything else, and a teammate's read-only view gets only the scope shared with it. Every chart is drawn with plain shapes in the theme's colours (light, dark and high contrast) and says what it shows in words for screen readers. The period is named and dated in `settings.json`:

```json
{ "dashboard": { "periodName": "Contest period", "periodStart": "2026-12-01", "periodEnd": "2027-01-27" } }
```

### Settings and connections

**Settings** (the gear in the header) holds every setting, in sections, with a link to each at the top: **Getting started** (the welcome again), **Connections**, **Board**, **Display** (high contrast and less motion), **Agents** (the agent tool found, and the hooks for answering from anywhere), **Repositories** (instructions for unattended work, and how a new worktree is made ready, per repository), **Autopilot** (triggers and rules, limits and what never happens without you, summed up, with a button to the Autopilot screen where they are set), **Paired devices**, **Notifications** and **Privacy**. A list typed in a box (projects, repositories) says what it left out and how to write it. **Connections** lists the services the app reads from, starting with Jira (the one thing it writes there: a ticket you start work on moves to In Progress): enter the site, your email and an [API token](https://id.atlassian.com/manage-profile/security/api-tokens), and the app checks them with Jira before keeping them. The token goes to the operating system's secure store (Windows Credential Manager, the macOS Keychain, or the Secret Service through `secret-tool` on Linux) and is never written to a file or shown again; Disconnect removes it. **Outlook** brings in only mail that needs you: flagged for follow-up, unread and addressed to you (not just copied), or matching your rules (senders or domains, and words in a subject). You sign in with Microsoft on Microsoft's own page with a code the app shows (the device code flow), so the app never sees your password; the sign-in it keeps goes to the secure store. It needs the application (client) ID of an app registration in Microsoft Entra with public client flows allowed and the delegated `Mail.Read` and `User.Read` permissions. In a scope, mail shows when its subject names the scope or one of its ticket keys. **Board** holds the theme, the scope and how many days of ended sessions to show. Other settings are kept in `settings.json` in the app's data folder, one section per feature.

### Repositories and new worktrees

Every new worktree starts from the latest main branch: the Deck fetches the remote first and branches from it, and says so on the card when the fetch fails (the work then starts from what was fetched last). The remote is the one the default branch tracks and the branch is that remote's default, as git reports them, unless the repository's settings name others. **Settings › Repositories** lists the repositories the Deck knows, by folder, and holds for each:

- **Instructions for Autopilot sessions**: a file in the repository, such as `docs/agent-rules.md`. Every session a trigger rule starts there reads it first and follows it, as the repository owner's rules, both when it starts on its own and when it reads and summarizes first (and again with your go-ahead). It can add limits, such as which kinds of work to investigate and report on but not build; the built-in rules and the guardrails still apply. When it is set but missing from the new worktree, nothing starts and the Autopilot log says why. Sessions you start by hand are unchanged.
- **Setup steps**: commands run in each new worktree, in order, such as a restore or a first build. A step that fails stops the ones after it but keeps the worktree, and the agent still starts, told what failed; the card, the Autopilot log and a notification say so too. The setup log is kept in the worktree's own git folder.
- **Local files to copy**: files git ignores, such as a local config file, copied from the main checkout.
- **Development ports**: from a first port, each worktree gets the next block of its own (10 ports by default), so several can run at once. Setup steps read them from `WORKTREE_PORT` and `WORKTREE_PORTS`, and the agent is told them.
- **Remote**, **main branch** and **branch prefix**, when the defaults don't fit.

They are kept in the `repositories` section of `settings.json`, with no secrets.

### Companions: the board from another device

The app on your desktop is the **host**. To see its board on a laptop, a phone or in a browser:

1. On the desktop, open **Settings > Devices**. Companions are off until you choose **This computer only** or **Local network**; nothing is ever opened to the internet. From another network, add a [relay](docs/relay.md) address.
2. **Show a pairing code**: a QR code of an invite link, and the address and code to type. The code works once, for five minutes.
3. On the other device, open the app's **Connect** screen and paste the link (or type the address and code). Both screens show the desktop's key fingerprint to compare.

From then on the companion connects on its own and shows the host's board. Everything between them is end-to-end encrypted, secrets in session text are hidden before they leave the desktop (`[hidden: API key]`), and every remote action is logged on the desktop. **Remove** a device in Settings > Devices to cut it off at once.

From a companion (or the desktop) you can **reply** to a session, **steer** or **stop** one, start a new one, approve or deny steps in the **Inbox**, and stop every agent at once with **Stop all**. To reach Claude Code sessions, install the deck's hooks once (Settings > Answering from companions); turn on **Away** before you leave, and a session that stops waits for your answer from wherever you are. Notifications tell you when a session needs you, a step waits for your yes, or work finished, with quiet hours in Settings. They sit in a dock of their own at the right or the bottom edge, which the board and the details make room for, so they never cover anything: it folds to a strip with a count (Ctrl+Shift+N), the count stands out when one is new, and Clear all takes them all away. On a phone the dock is a strip at the bottom that opens as a sheet. A session paused from any device is paused on every device: the desktop keeps the list.

**A teammate's read-only view.** Settings > Devices > **Show a code for a teammate (read-only)** pairs another person's companion so it can watch: it sees the board and session details live, only for the scope the board shows when you make the code, and can never answer, approve, steer, start or stop anything. The host enforces that, whatever the companion sends. Decisions waiting and notifications are not sent to it, every look it takes is in the activity log, secrets are masked as for any device, and **Remove** cuts it off at once.

To try it on one machine, run a second copy as a companion with its own data folder:

```
XtremeAgentDeck --companion --data-dir <another folder> --pair "<the invite link>"
```

### The Hub: the host without a window

`XtremeAgentDeck.Hub` runs what the app runs as the host (sessions, hooks, approvals, paired devices, and the autopilot with its triggers, limits and guardrails), with no window. Closing the app then no longer cuts your phone off:

```
XtremeAgentDeck.Hub
XtremeAgentDeck.Hub --stop
```

It uses the app's own data folder, so settings, paired devices and history carry over and nothing needs pairing again. Hooks you installed from the app are pointed at the Hub when it starts. `hub.log` in the data folder says what it did, and the agents keep running when it stops.

A computer has one host per user and data folder: the Hub, or the app when no Hub is running. Open the app while the Hub runs and it is a Deck for it: no pairing, full control and nothing masked. The two find each other through `hub.json` in the data folder, a file only you can read, over a connection only this computer can use. The Deck connects again after the Hub restarts, and says so when the two are versions that don't fit together. For now, change paired devices, privacy words and hooks in the app with the Hub stopped.

`XtremeAgentDeck --local-hub` is a Deck only: it waits for a Hub instead of becoming the host.

### Checking the screens

`XtremeAgentDeck --sample-sessions --ui-test ui.xml` runs the app's own UI checks on the sample board (columns, folding, search, details, the feed, the inbox, Settings, light and dark, the narrow layout), writes a JUnit report with a screenshot of each failure, and exits with 1 if any fails. CI runs them on every push. Set `XTREMEAGENTDECK_UI_ONLY` to a few words to run only the checks whose names have them (and the first, which loads the board).

### Feed sources

Everything that feeds your work comes through a feed source (`IFeedSource` in `XtremeAgentDeck.Core/Feed`). A source has a name, says how often to ask it, and answers with the items in the board's scope. A source that can track work (`IWorkTracker`) is told when work on one of its items starts. The feed hub polls each source on its own schedule and merges their items, newest first; a source that fails keeps its last items and says what went wrong. Sessions work the same way: `CompositeSessionSource` puts the sessions of several agent tools on one board.

## License

[MIT](LICENSE)

## Status

Phase 0, just starting. Follow along in this repository.
