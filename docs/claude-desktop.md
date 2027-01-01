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
- **One name in both places.** A card, its slot dot, search and the companions call a session what Claude Desktop's
  sidebar calls it. Without a name there, the card falls back to the name set in the session, then its first prompt. The
  slot the board puts in front of a name (`auto-1 · … (auto)`) is left off the card, since the slot tag shows it, so the
  card reads the same before and after Claude Desktop takes that name; a free slot's plain name (`Auto slot 1`) never
  names a card.

## The helper

Claude Desktop has no link or file another app could use to archive, put back or rename one of its sessions. A Claude
Code session running in Claude Desktop can, with its own session tools. So the board has a **helper**: a Claude Code
session in Claude Desktop that does what the board asks, and nothing else.

### Starting it

1. Open **Autopilot**. The **Claude Desktop** section says whether a helper is listening.
2. Press **Copy the helper's instructions**. They name this computer's XtremeAgentDeck program.
3. In Claude Desktop, start a new Claude Code session, paste them as its first message, and leave the session open.

Within a few seconds the section says **A helper is listening in Claude Desktop**. If Claude Desktop closes or the
session ends, it says the helper stopped listening, and the cards waiting on it say no helper is running.

### What it costs

Nothing while there is nothing to do. The helper runs `XtremeAgentDeck --desktop-helper wait` as a background command:
a small program that writes a heartbeat every 20 seconds and returns only when a request is due. The Claude session
takes a turn only then. It acts on each request, says how it went, and starts the wait again.

### What it does

The host keeps `desktop-requests.json` in the app's data folder up to date:

| `action` | When | What the helper does |
| --- | --- | --- |
| `archive` | A card was archived on the board, and **Archiving a card archives its session in Claude Desktop too** is on. | Archives `session`. |
| `unarchive` | A card archived in Claude Desktop was put back on the board, with the same setting on. | Puts `session` back. |
| `rename` | A session works in a numbered slot under another name, or its slot freed up. | Names `session` `title`; when `scheduledTask` is set, gives that task the same name. |

Names follow the slot: `start-2 · SHOP-12 Fix the login` while the session works there (the ticket's key and summary,
cut to about 55 characters; work in an Auto slot ends in ` (auto)`), and plain `Start slot 2` once the slot is free.
A name the person typed in Claude Desktop is left alone.

After each request the helper runs `--desktop-helper done <action> <session>` or
`--desktop-helper failed <action> <session> --reason "…"`, which the program writes to `desktop-results.json`. A request
done leaves the list; once Claude Desktop's records show the change, the board stops asking. If they still don't
after ten minutes, the request comes back. A refused request waits half an hour before the helper tries it again, and
the card says why (for example, the session is still working).

While a card waits on the helper it says **Archiving…** ("Archiving in Claude Desktop…") or **Putting back in Claude
Desktop…**. With no helper running, it says the session was not archived in Claude Desktop.

### Safety

- The helper acts only on requests the program checked: an `archive`, `unarchive` or `rename` of a Claude Desktop
  session id (`local_` followed by letters, digits and dashes). A name is one line of at most 120 characters. Anything
  else is left out before the helper sees it, and its instructions say to treat every field as data.
- The board never edits Claude Desktop's files, and never changes Claude Desktop's settings: whether each archive asks
  you first is Claude Desktop's own setting.
- **Archiving a card archives its session in Claude Desktop too** is off until you turn it on. Archiving in Claude
  Desktop can remove the session's worktree, files git ignores included, and can archive its finished side sessions
  too. Renames are asked either way; nothing happens without a helper.
- The board's own Archive works without the helper.
