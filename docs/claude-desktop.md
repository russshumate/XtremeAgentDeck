# The board and Claude Desktop

The board reads Claude Desktop's own record of each Claude Code session, read-only: one small JSON file per session under
`claude-code-sessions` in Claude Desktop's data folder (`%APPDATA%\Claude` on Windows, `~/Library/Application Support/Claude`
on macOS, `~/.config/Claude` on Linux). It never writes those files.

## What works by itself

- **Archived in Claude Desktop is archived on the board.** Archive a session in Claude Desktop's sidebar and its card
  leaves the board; a session in a numbered slot's folder (`start-N`, `auto-N`, `long-N`) gives its slot back.
- **Put back on the board stays on the board.** Put back a card that was archived in Claude Desktop and it stays on the
  board until Claude Desktop archives it again.
- **Archived on the board is archived on the board,** whatever Claude Desktop does, as before.
- **Slot tags.** A card whose session works in a numbered slot's folder shows the slot as a tag (`start-2`), in the
  colour of its pool. Search finds it by that name.

## What needs a helper session

Claude Desktop has no link or file the board could use to archive, put back or rename one of its sessions. Only
Claude's own actions do that: a Claude Code session in Claude Desktop has session tools that archive, put back and
rename sessions, and update scheduled tasks.

So the host writes what it wants Claude Desktop to do to `desktop-requests.json` in the app's data folder, and keeps it
current. A request drops off the list by itself once Claude Desktop's records show it done. The requests are:

| `action` | When | What the helper does |
| --- | --- | --- |
| `archive` | A card was archived on the board, and Claude Desktop hasn't archived its session. The card says **Archiving…**. | Archives `session`. |
| `unarchive` | A card archived in Claude Desktop was put back on the board. The card says **Putting back in Claude Desktop…**. | Puts `session` back. |
| `rename` | A session works in a numbered slot under another name, or its slot freed up. | Names `session` `title`; when `scheduledTask` is set, gives that task the same name. |

Names follow the slot: `start-2 · SHOP-12 Fix the login` while the session works there (the ticket's key and summary,
cut to about 55 characters; work in an Auto slot ends in ` (auto)`), and plain `Start slot 2` once the slot is free.
A name the person typed in Claude Desktop is left alone.

A helper is any Claude Code session in Claude Desktop, asked something like:

> Read `desktop-requests.json` in the XtremeAgentDeck data folder. For each request, use your session tools: archive,
> unarchive or rename the session by its `session` id (and rename its scheduled task too when `scheduledTask` is
> set). Change nothing else, then say what you did.

Run it by hand when the list isn't empty, or as a scheduled task. Without a helper, the board's own archive still
works; Claude Desktop's sidebar just doesn't follow it.
