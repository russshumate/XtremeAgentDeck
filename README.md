# AgentDeck

**Run your AI coding agents from anywhere: one board for every session, everything that feeds them, and everything waiting on you.**

AgentDeck is a cross-platform app, built with [Uno Platform](https://platform.uno), for developers who work through several AI coding agents (such as Claude Code) at once. It runs next to your agents on your desktop and puts them on a board you can see and drive from your phone, a browser or another computer.

> Working title. AgentDeck is our entry for **UNO TANK** (Uno Platform, finals at UNOCONF 2027). The idea comes from a prototype we built for ourselves; AgentDeck is a new app, written from scratch with Uno Platform after the contest launched on December 18, 2026.

---

## The story

We spent two weeks on a cruise, with our agents still working at home. The desktop session kept running, but keeping it moving from a phone on ship Wi-Fi was painful: we couldn't tell at a glance which sessions were done, stuck or waiting on us. New tickets and teammates' messages piled up unseen. Agents that could have started on new work sat idle until we got back to a keyboard.

Coding with agents changed the developer's job from writing changes to keeping several agents moving. AgentDeck is the tool for that job, and it has to work wherever you are.

## The problems it solves

1. **Driving your desktop agents from anywhere.** Your agents and your code stay on your desktop. From a phone, a browser or another machine you can follow a session, answer it, steer it and start new ones, over a slow, unreliable connection: AgentDeck sends small updates instead of streaming a screen, keeps working through dropouts and catches up when the connection returns.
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

## How it fits together

- **The host** is the desktop app. It discovers agent sessions on the machine, reads what the agent tools already write locally, starts and stops agents, polls the feeds and runs the triggers. It is the single source of truth.
- **Companions** (phone, web, another desktop) show the host's board and send it commands. They hold no state of their own.
- **The link** between them is a paired, end-to-end encrypted connection through a relay. The relay only passes messages; it cannot read them. Your code never leaves your desktop.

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

## How we're building it

AgentDeck is built with AI-assisted development, the subject of the contest:

- **Claude Code** (Anthropic), on our own Anthropic account.
- **Uno Platform MCPs**: the documentation MCP and the App MCP, so the agent can run the app, inspect its visual tree and verify each change in the running app.

Every AI tool used is listed in the final submission, as the contest asks.

## Status

Phase 0, just starting. Follow along in this repository.
