# XtremeAgentDeck: a short description, and every AI tool used to build it

## The app

XtremeAgentDeck is one board for every AI coding agent session you run. Each session is a card in a column that says what it waits for (you, a review, a free slot), next to a feed of the work waiting to be started: tickets, email that needs you, issues and teammates' hand-offs. Approvals from unattended agents land in one inbox, triggers start agents on new work within limits and guardrails you set, and a "while you were away" digest says what finished, what shipped and what is stuck. It runs on your desktop next to your agents, and the same app, built with Uno Platform from one C# and XAML codebase, is its companion on a laptop, a phone or in a browser, paired end to end.

## AI tools used to build it

| Tool | Maker | What it did |
|---|---|---|
| **Claude Code** (desktop app) | Anthropic | Wrote the code, tests, workflows and docs. Each phase ran as a coordinating session that started a session per area of work, each in its own git worktree and branch, then reviewed their work before it was merged. |
| **Claude Opus 5.5** and **Claude Opus 5.6** | Anthropic | The models behind those Claude Code sessions (named in each commit's `Co-Authored-By` line). |
| **Uno Platform MCP** (documentation server) | Uno Platform | Gave the agent the current Uno Platform docs: multi-window support, packaging, WebAssembly hosting, high contrast on Skia and more, looked up rather than recalled. |
| **Uno Platform App MCP** | Uno Platform | Let the agent start the app, read its visual tree and check a change in the running app. |

How the AI was kept honest:

- **The app checks itself.** `--ui-test` drives the running app the way a person would, by automation ids (44 checks, including screen-reader names, high contrast, pop-out windows and a phone-width layout), and CI runs it on Windows and Linux on every push. Over 790 unit tests cover the logic.
- **Every change landed as a reviewed pull request**, one ticket per commit, with the ticket key in the message.
- **People decide what leaves the desktop.** The agent never handled real credentials (tokens are entered in Settings by a person), never sent email, and never published a release.

The app itself works with AI agents too: it reads the sessions of Claude Code, an agent tool by Anthropic, and drives them through Claude Code's own hooks. That is what the app is for, not a tool used to build it.

<!-- Before sending: add any other AI tool used outside these sessions (for the video, the collage or the pitch, for example). -->
