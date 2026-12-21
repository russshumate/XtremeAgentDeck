# AgentDeck

**One board for every AI coding agent you have running, on every device you own.**

AgentDeck is a cross-platform app, built with [Uno Platform](https://platform.uno), for developers who run several AI coding agents (such as Claude Code) at once. It shows each agent as a card on a board, tells you which ones are waiting for you, and lets you start, steer and finish their work from your desk or from your phone.

> Working title. AgentDeck is our entry for **UNO TANK** (Uno Platform, finals at UNOCONF 2027). It is a new project, started from scratch after the contest launched on December 18, 2026.

---

## Why we're building it

Coding with agents has changed what a developer's day looks like. You no longer write one change at a time: you hand out five or six tasks, each agent works in its own branch, and your job becomes keeping them all moving.

That new job has no good tool yet:

- **You lose track.** Agents live in separate terminal tabs or app windows. Which one finished? Which one is stuck on a question? Which one is still running tests?
- **Agents wait on you, and you don't know it.** An agent that needs an answer sits idle until you happen to look. The more agents you run, the more time is lost this way.
- **You're tied to your desk.** Agents keep working when you walk away, but you can't see them or unblock them from your phone.
- **Finishing is manual.** Every finished task leaves a branch, a folder and a session behind to review, ship and clean up.

A Kanban board solves this for teams of people. AgentDeck applies the same idea to a team of agents: **every agent is a card, every card is in a column that tells you what it needs, and the cards that need you are always on top.**

## Why Uno Platform

The problem is cross-platform by nature, so the app has to be too:

| Device | What you do there |
|---|---|
| **Desktop** (Windows, macOS, Linux) | The full board, next to your editor and your agents. Start new agents, review finished work, clean up. |
| **Phone** (iOS, Android) | See what needs you, answer a question, approve the next step, while away from the desk. |
| **Web** (WebAssembly) | The same board from any browser. |

One C# and XAML codebase covers all of them. That is exactly what Uno Platform is for, and it lets a small team build the desktop app and its mobile companion together.

## What it does

- **The board.** Columns by state: *Needs you*, *Working*, *Ready to review*, *Done*. Cards show the agent's task, its branch, how long it has been running and its latest message.
- **Lanes.** Group cards by project, by repository or by person, and fold the lanes you don't care about right now.
- **Needs-you first.** A card that is waiting for an answer jumps to the top, with a notification on desktop and phone.
- **Start an agent.** Pick a task, and AgentDeck creates an isolated branch and folder for it and starts an agent there.
- **Finish the work.** From a finished card: open the change, then archive the session and clean up its folder.
- **Search and filter** across every card.
- **Phone companion.** Pair your phone with your desktop by scanning a code, then follow and answer your agents from anywhere.

It reads what the agent tools already write on your machine. It needs no cloud service of its own, and your code never leaves your computer.

## Phased plan

The plan is set against the UNO TANK dates: final submission **January 20, 2027**, finals **January 27, 2027**.

### Phase 0: Foundation (Dec 21 – Dec 23)

- New Uno Platform solution (Uno.Sdk, MVUX, Material theme) targeting desktop, WebAssembly, Android and iOS.
- Board screen with its columns and sample cards, light and dark themes.
- Build in GitHub Actions for desktop and WebAssembly.
- **Contest:** Step 1, the first screen.

### Phase 1: The live board (Dec 24 – Jan 2)

- Discover running and recent agent sessions on the desktop, and work out each one's state.
- Live updates: cards move between columns as agents work, with no refresh.
- Card details: task, branch, folder, timeline, latest messages.
- Lanes (fold and unfold) and search.
- **Contest:** Step 2, the screen collage.

### Phase 2: Acting on agents (Jan 3 – Jan 9)

- Start a new agent on a task, in its own branch and folder.
- Open, stop, archive and clean up from the card.
- Desktop notifications when an agent needs you.
- **Contest:** Step 3, the app video (official entry), then weekly check-ins.

### Phase 3: Away from the desk (Jan 10 – Jan 16)

- Phone and web companion: a focused *Needs you* view and card details.
- Pair a phone with the desktop app by scanning a QR code. The desktop app is the only source of truth; the phone talks to it directly and securely.
- Answer a waiting agent and approve its next step from the phone.

### Phase 4: Polish and submit (Jan 17 – Jan 20)

- Accessibility (keyboard, screen readers, high contrast), reduced-motion support, animation polish.
- First-run experience and settings.
- Final video, screen collage and submission.

### Later (after the contest)

- Plug-ins for issue trackers (cards linked to tickets) and team views (several developers' agents on one board).
- Support for more agent tools.

## How we're building it

AgentDeck is built with AI-assisted development, the subject of the contest:

- **Claude Code** (Anthropic), with our own Anthropic account.
- **Uno Platform MCPs**: the documentation MCP and the App MCP, so the agent can run the app, inspect its visual tree and verify each change in the running app.

Every AI tool used is listed in the final submission, as the contest asks.

## Status

Phase 0, just starting. Follow along in this repository.
