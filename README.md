# Clauntrol

A small menu bar app for people who run several Claude Code sessions at once. One glance
shows how much of your plan's usage limits is left, which sessions are working and when their
background work should finish, and which ones are waiting for you. For macOS, for [Windows](#windows) as a tray icon with a panel, and
for [Linux](#linux) as a tray icon, bar module or terminal command.

<img src="docs/popover.png" width="360" alt="Clauntrol popover: usage limits at the top, then sessions grouped as working now, running in background (with ETA countdowns), needs you, finished but not seen, idle and snoozed">

> Clauntrol is an unofficial community tool. It is not made, endorsed or supported by
> Anthropic. Claude and Claude Code are trademarks of Anthropic.

## What it shows

**In the menu bar:** a ring for your 5-hour limit and a short summary such as
`64% ▶2 ?2`: 64 % of the 5-hour limit used, 2 sessions running something, 2 waiting on you,
with the waiting count in Claude's orange. The ring turns orange from 80 % and red from 95 %.

**When you click it:**

| Section | What's in it |
|---|---|
| Limits | Every limit on your plan's usage card (5-hour, weekly, per-model weekly), with time until reset |
| Working now | Sessions in the middle of a turn |
| Running in background | Sessions between turns that left a shell command running |
| Needs you | Sessions whose last turn ended with a question for you, with the question |
| Finished · not seen | Sessions that finished a turn since you last opened them |
| Idle | Everything else, collapsed |
| Snoozed | Waiting sessions you put aside, with when they come back, collapsed |

Under a session that is running something long, an **ETA countdown** such as
"⏱ ~4 min · Building pages" with a progress bar (see [ETA countdowns](#eta-countdowns)).

Click a session to open it in the Claude desktop app.

**Snoozing:** a session you're leaving to wait on purpose can be snoozed for 2, 6 or
24 hours with the moon button next to it. It moves to "Snoozed" and stops counting in the
menu bar. It comes back when the time is up, or earlier if it asks something new or stops
waiting. The bell button wakes it straight away.

## Requirements (macOS)

- macOS 14 or later.
- Claude Code, logged in with a Claude subscription (`claude` in a terminal). The limits
  come from that login.
- The Claude desktop app, for the session details (titles, questions, "not seen"). Sessions
  started only from a terminal are still listed, with less detail.
- Xcode or the Xcode Command Line Tools (`xcode-select --install`) to build it.

## Build and install (macOS)

```bash
git clone https://github.com/rezolution-md/clauntrol.git
```

```bash
cd clauntrol && scripts/build-app.sh
```

```bash
cp -R build/Clauntrol.app /Applications/ && open /Applications/Clauntrol.app
```

There are no prebuilt downloads yet; building it yourself avoids macOS warnings about an
unidentified developer. Run the tests with `scripts/test.sh`.

In the `…` menu at the bottom of the popover you can turn on **Launch at login**.

## Linux

The Linux version is one program, `clauntrol`, with three ways to use it:

- **Tray icon** (`clauntrol`): the same ring, with an orange dot when a session needs you.
  Its menu lists the limits and your sessions in the same groups as on macOS, with ETA
  countdowns under sessions running something long. Works on
  desktops with StatusNotifierItem trays: KDE Plasma, Ubuntu (GNOME with its AppIndicator
  extension, on by default), Cinnamon, XFCE, MATE and others. Stock GNOME, as on Fedora or
  Debian, needs the [AppIndicator extension](https://extensions.gnome.org/extension/615/appindicator-support/).
- **Bar module** (`clauntrol status --waybar` or `--line`) for Waybar, Polybar, i3blocks
  and similar.
- **Terminal** (`clauntrol status`): a readable summary.

Snoozing works here too: each waiting session in the tray menu has a "Snooze" submenu
(2, 6 or 24 hours), and snoozed ones have "Wake now". From a terminal or bar setup:

```bash
clauntrol snooze 9f8e7d6c 6h
```

```bash
clauntrol wake 9f8e7d6c
```

The id is the one `clauntrol status` shows in brackets; part of the session's title works
too. Snoozes are kept in `~/.local/state/clauntrol/snoozes.json`.

### Where your sessions run

| Where | What Clauntrol shows | Clicking it in the tray |
|---|---|---|
| Claude desktop app ([Linux beta](https://code.claude.com/docs/en/desktop-linux), Ubuntu/Debian) | Same as macOS: title, the session's question, "Finished · not seen" | Opens the session in the app |
| VS Code with the Claude Code extension | Last message; a session whose last message is a question is under "Needs you" | Opens or focuses it in VS Code |
| Terminal `claude` (also JetBrains) | Same as VS Code | Jumps to its tmux pane if it has one, otherwise copies `cd … && claude --resume …`, otherwise opens its folder |

Outside the desktop app, "Needs you" is a guess from the session's last message, and
"Finished · not seen" doesn't exist.

### Install

Download the program from the [latest release](https://github.com/rezolution-md/clauntrol/releases/latest)
(one file, nothing else to install; use `arm64` instead of `amd64` on ARM machines):

```bash
mkdir -p ~/.local/bin && curl -fL -o ~/.local/bin/clauntrol https://github.com/rezolution-md/clauntrol/releases/latest/download/clauntrol-linux-amd64 && chmod +x ~/.local/bin/clauntrol
```

The release also lists SHA256 checksums if you want to verify the file.

To start the tray when you log in:

```bash
mkdir -p ~/.config/autostart && curl -fL -o ~/.config/autostart/clauntrol.desktop https://github.com/rezolution-md/clauntrol/releases/latest/download/clauntrol.desktop
```

The autostart entry runs `clauntrol`, so `~/.local/bin` must be on your `PATH`.

To build it yourself instead, with Go 1.23 or later: clone the repository, then in `linux/`
run `CGO_ENABLED=0 go build -o ~/.local/bin/clauntrol ./cmd/clauntrol`.

Waybar module (in `~/.config/waybar/config`, then add `"custom/clauntrol"` to a module list):

```json
"custom/clauntrol": {
  "exec": "clauntrol status --waybar",
  "return-type": "json",
  "interval": 10
}
```

The waiting count in `text` is coloured Claude's orange with Pango markup, which Waybar
shows unless the module has `"escape": true`. The output's `class` is `normal`, `warn` or `critical` by the 5-hour limit, plus `needs-you`,
`stale` (numbers older than 15 minutes) or `error` (no numbers at all), for styling.

Polybar: a `custom/script` module with `exec = clauntrol status --line` and `interval = 10`.

Bars can run it as often as they like: every Clauntrol process shares one cache
(`~/.cache/clauntrol/`), so the usage service is asked at most once a minute in total.

### Settings

```bash
clauntrol config
```

```bash
clauntrol config renew on
```

Renewal works as on macOS (see below) and is also a checkbox in the tray menu. Clauntrol
reads the login from `~/.claude/.credentials.json` (or `$CLAUDE_CONFIG_DIR`). If the desktop
app keeps its sessions somewhere other than `~/.config/Claude/claude-code-sessions`, set
`desktopSessionsDir` in `~/.config/clauntrol/config.json`.

### What has and hasn't been tested on Linux

Tested in Debian containers:
- the unit tests;
- a real terminal Claude Code session (found, with its question);
- the bar and terminal output;
- the tray registering over D-Bus with the menu shown above.

Not yet tested:
- the tray's look on real desktops;
- the Claude desktop app's Linux beta;
- VS Code's open link (documented by Anthropic; untried in forks like Cursor).

Reports welcome.

## Windows

A tray icon (the same ring, with a Claude-orange dot when a session needs you) that opens a
panel like the macOS one when you click it: limits, sessions in the same groups, ETA
countdowns, snooze and wake buttons, and a `…` menu with **Launch at login** and **Renew login automatically**.
Right-click the icon for Open, Refresh and Quit. Windows 10 and 11; the panel's translucent
background needs Windows 11.

<img src="docs/windows-panel.png" width="360" alt="Clauntrol's Windows panel in dark mode, with made-up sessions">

### Where your sessions run

| Where | What Clauntrol shows | Clicking it |
|---|---|---|
| Claude desktop app | Same as macOS: title, the session's question, "Finished · not seen" | Opens the session in the app |
| VS Code with the Claude Code extension | Last message; a session whose last message is a question is under "Needs you" | Opens or focuses it in VS Code |
| Terminal `claude` | Same as VS Code | Copies `cd /d "…" && claude --resume …` to paste in a terminal |

Sessions inside WSL live in Linux; use the Linux build there.

### Install

Download `Clauntrol-windows-x64.zip` (or `-arm64` for ARM PCs) from the
[latest release](https://github.com/rezolution-md/clauntrol/releases/latest), unzip it, and
run `Clauntrol.exe`. It is one file with nothing else to install: a 70 MB download, about
175 MB unzipped, because it carries its own .NET.

The download isn't signed, so the first time Windows shows **"Windows protected your PC"**:
click **More info**, then **Run anyway**. You can check the file against `SHA256SUMS` in the
release (`Get-FileHash Clauntrol.exe`).

Clauntrol reads the login from `%USERPROFILE%\.claude\.credentials.json` (or
`%CLAUDE_CONFIG_DIR%`) and keeps its own state in `%LOCALAPPDATA%\Clauntrol` and settings in
`%APPDATA%\Clauntrol\settings.json`. If the desktop app keeps its sessions somewhere unusual,
set `"desktopSessionsDir"` there.

### What has and hasn't been tested on Windows

Tested on GitHub's Windows machines:
- the unit tests;
- the panel and icons rendered with made-up data;
- reading a profile laid out like Claude Code's (a terminal session with a question and a
  background command, a desktop-app session waiting on you);
- starting the tray app, and a second start handing over to the first.

Not tested yet, because nobody on the project runs Windows:
- how the tray icon and panel look and feel on a real desktop: placement next to the
  taskbar (bottom, top, sides), several monitors, display scaling, light and dark mode;
- the Claude desktop app's real session folder;
- the links that open sessions;
- the ARM build.

If you try it, an issue saying what worked and what didn't is very welcome.

## ETA countdowns

A session running something long in the background can record how long it expects it to
take, and Clauntrol shows a countdown under that session, on every platform:
"⏱ ~4 min · Building pages" with a progress bar. If the session points Clauntrol at the
command's output, Clauntrol keeps re-reading the latest `done/total` from it, so the
countdown stays current with no further effort from the session.

Sessions record estimates with the `eta` skill in [`claude-skill/eta`](claude-skill/eta).
Install it for your Claude Code:

```bash
mkdir -p ~/.claude/skills && cp -R claude-skill/eta ~/.claude/skills/
```

On Windows, copy the `claude-skill\eta` folder into `%USERPROFILE%\.claude\skills\`. The
skill needs Python 3. Claude then uses it on its own when it starts long background work,
or when you ask for an ETA (`/eta`). Estimates are kept in `~/.claude/eta/<session>.json`.

## How it works and what it touches

Everything happens on your Mac, apart from one request to Anthropic.

- **Sessions** are read every 5 seconds from local files: `~/.claude/sessions/` (which
  Claude Code sessions are alive and busy) and
  `~/Library/Application Support/Claude/claude-code-sessions/` (the desktop app's titles and
  end-of-turn summaries). Background commands are spotted from the process list.
- **Limits** come from `https://api.anthropic.com/api/oauth/usage`, the endpoint behind
  Claude Code's usage display, using the login Claude Code keeps in your Keychain
  (`Claude Code-credentials`; on Linux, `~/.claude/.credentials.json`). The app asks at most once a minute, normally every
  5 minutes, and backs off for 5 to 30 minutes when told it is asking too often. The last
  numbers are kept on screen in the meantime.
- Nothing else is sent anywhere. There is no analytics.

The first time it reads the Keychain, macOS may ask you to allow access.

### Login renewal (off by default)

Claude Code's login expires every few hours and is renewed whenever you use `claude`. If you
only use the desktop app, it can stay expired, and Clauntrol will then say so instead of
showing limits.

Turning on **Renew login automatically** in the `…` menu lets Clauntrol renew it itself,
the same way `claude` does, and save it back to the Keychain. The new login replaces the one
`claude` uses. Clauntrol checks the save, keeps retrying it if it fails, and warns you. But
if it were quit before a failed save succeeded, `claude` would ask you to log in again.

### Things that can break

The usage endpoint and the desktop app's session files are undocumented and can change with
any Claude update. If the limits stop loading, the session list keeps working, and the
other way round.

## Command-line checks (macOS)

```bash
/Applications/Clauntrol.app/Contents/MacOS/Clauntrol --dump
```

prints your sessions and limits as text. Also available:

- `--snapshot <path>` writes the popover and menu bar item as PNG files (add `--demo` to
  use made-up data).
- `--selfcheck <file.png>` runs the real app, opens its own popover and saves it.

Each of these, except `--demo`, asks for the limits once.

## Known gaps

- A session paused on a permission prompt shows as "Working now".
- No notifications.

## Tests

macOS: `scripts/test.sh`. Linux: `cd linux && go test ./...`. Windows logic (runs on any
OS with the .NET 10 SDK): `cd windows && dotnet test Clauntrol.Core.Tests`.

## License

MIT. See [LICENSE](LICENSE).
