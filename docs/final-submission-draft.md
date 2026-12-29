# UNO TANK final submission (draft, to be sent by hand)

A draft only: nothing here is sent by the app, a workflow or an agent. Fill in the three placeholders marked `<…>`, check every link opens, then send it yourself before **January 20, 2027, 11:59 pm ET**.

**To:** info@platform.uno
**Subject:** [UNO TANK] Final submission – `<the email the entry is registered under>`

---

Hi Uno Platform team,

Here is our final submission for UNO TANK: **XtremeAgentDeck**, one board for every AI coding agent session you have running.

**What it is.** Each agent session is a card in a column that says what it waits for: you, a review, a test run, a free slot. Beside the board, a feed holds the work waiting to be started (tickets, email that needs you, issues, teammates' hand-offs). Approvals from agents working unattended land in one inbox, triggers start agents on new work within limits and guardrails you set, and a "while you were away" digest says what finished, what shipped and what is stuck. It runs on your desktop next to your agents, and the same app is its companion on a laptop, a phone or in a browser, paired end to end.

**Why Uno Platform.** One C# and XAML codebase (Uno.Sdk, Fluent, MVUX) for Windows, macOS, Linux, Android, iOS and WebAssembly: the host and its companions are the same app.

**The submission:**

- **Build:** the live web demo, the whole app running on made-up sample sessions in your browser: https://russshumate.github.io/XtremeAgentDeck/
- **Video** (90 seconds or less, sample data): `<video link>`
- **Collage** of every screen (sample data): `<collage link>`
- **Repository** (public, MIT): https://github.com/russshumate/XtremeAgentDeck
- **Description and every AI tool used:** https://github.com/russshumate/XtremeAgentDeck/blob/main/docs/ai-tools.md

**AI tools used to build it:** Claude Code (Anthropic) with the Claude Opus 5.5 and Claude Opus 5.6 models, and the Uno Platform MCPs (the documentation MCP and the App MCP). The app checks itself: its own UI checks drive the running app on every push, alongside the unit tests.

**Built since the last check-in:** keyboard and screen reader support everywhere, high contrast and reduced motion that follow the system, a first-run welcome, a final pass on Settings, pop-out windows for the board, the feed, the approvals and a session's details across several screens, Release builds for every platform, and the web demo.

Thanks for running UNO TANK. See you at UNOCONF.

Russ

---

## Before sending

- [ ] The web demo is live: Pages is turned on and `DEPLOY_PAGES` is set (see [hosting.md](hosting.md)), and the link opens the board with sample sessions.
- [ ] The video and collage links are filled in (they come from the pitch-and-demo phase) and open without signing in.
- [ ] The subject has the email the entry is registered under.
- [ ] Links only, no attachments (contest rule).
- [ ] The AI tools line matches [ai-tools.md](ai-tools.md), with anything else used for the video or collage added to both.
- [ ] Optional: a Release builds run, if you want to mention downloadable builds; its artifacts need a GitHub sign-in, so the web demo stays the build link.
