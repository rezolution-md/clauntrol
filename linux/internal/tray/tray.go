// Package tray shows Clauntrol as a StatusNotifierItem tray icon with a menu.
package tray

import (
	"fmt"
	"strings"
	"sync"
	"time"

	"fyne.io/systray"

	"github.com/rezolution-md/clauntrol/linux/internal/output"
	"github.com/rezolution-md/clauntrol/linux/internal/sessions"
	"github.com/rezolution-md/clauntrol/linux/internal/usage"
)

// Deps are what the tray reads from; main wires the real ones.
type Deps struct {
	Reader     *sessions.Reader
	Snoozes    sessions.SnoozeStore
	Claude     usage.ClaudeSettings
	Executable string // this program, which Claude Code runs as its status line
}

type app struct {
	deps      Deps
	mu        sync.Mutex
	rows      []sessions.Row
	rowsErr   error
	state     usage.State
	signature string
	done      chan struct{}
	notice    string
	noticeAt  time.Time
}

// Run starts the tray and blocks until Quit.
func Run(d Deps) {
	a := &app{deps: d}
	systray.Run(a.ready, func() {})
}

func (a *app) ready() {
	systray.SetTitle("Clauntrol")
	a.refreshSessions()
	a.render()

	go func() {
		// Sessions and limits are both small local files, so they refresh together.
		for range time.NewTicker(5 * time.Second).C {
			a.refreshSessions()
			a.render()
		}
	}()
}

func (a *app) refreshSessions() {
	rows, err := a.deps.Reader.Load()
	rows = a.deps.Snoozes.Apply(rows, time.Now())
	st := usage.Load(a.deps.Claude, time.Now())
	a.mu.Lock()
	a.rows, a.rowsErr, a.state = rows, err, st
	a.mu.Unlock()
}

func (a *app) setNotice(s string) {
	a.mu.Lock()
	a.notice, a.noticeAt = s, time.Now()
	a.mu.Unlock()
	a.render()
}

// render updates the icon and tooltip, and rebuilds the menu only when its contents changed,
// so an open menu is not rebuilt under the user every few seconds.
func (a *app) render() {
	a.mu.Lock()
	rows, st, rowsErr := a.rows, a.state, a.rowsErr
	notice := a.notice
	if time.Since(a.noticeAt) > 8*time.Second {
		notice = ""
	}
	a.mu.Unlock()
	now := time.Now()

	var pct *float64
	if st.Snapshot != nil {
		if h := st.Snapshot.Headline(); h != nil {
			p := h.Percent
			pct = &p
		}
	}
	_, needs := output.Counts(rows)
	systray.SetIcon(Icon(44, pct, needs > 0))
	title := output.Title(rows, st)
	systray.SetTitle(title)
	systray.SetTooltip(title + "\n" + strings.TrimSpace(output.Text(rows, st, rowsErr, now)))

	items := buildMenu(rows, st, rowsErr, notice, now)
	sig := signature(items)
	a.mu.Lock()
	unchanged := sig == a.signature
	a.signature = sig
	a.mu.Unlock()
	if unchanged {
		return
	}
	a.rebuild(items)
}

type itemKind int

const (
	kindInfo itemKind = iota
	kindSession
	kindSeparator
	kindRefresh
	kindConnect
	kindDisconnect
	kindQuit
	kindAbout
	kindSnooze
	kindWake
)

type menuItem struct {
	kind    itemKind
	label   string
	tooltip string
	checked bool
	row     sessions.Row
	hours   []int // snooze choices, for kindSnooze
}

func buildMenu(rows []sessions.Row, st usage.State, rowsErr error, notice string, now time.Time) []menuItem {
	var items []menuItem
	info := func(s string) { items = append(items, menuItem{kind: kindInfo, label: s}) }
	info(output.Title(rows, st))
	if notice != "" {
		info("✓ " + notice)
	}
	items = append(items, menuItem{kind: kindSeparator})
	if st.Snapshot != nil {
		for _, w := range st.Snapshot.Windows {
			info(output.LimitLine(w, now))
		}
		if st.Snapshot.Extra != nil {
			info(output.LimitLine(*st.Snapshot.Extra, now))
		}
		// Rounded to the minute, so the menu is not rebuilt every 5 seconds just for this.
		info("Limits from Claude Code " + output.Ago(st.Snapshot.FetchedAt.Truncate(time.Minute), now.Truncate(time.Minute)))
	}
	if st.Problem != "" && st.Connected {
		info(output.Truncate(st.Problem, 80))
	}
	if !st.Connected {
		info("Plan limits come from Claude Code's status line.")
		items = append(items, menuItem{kind: kindConnect, label: "Connect to Claude Code",
			tooltip: "Adds Clauntrol as the status line in Claude Code's settings.json, keeping any status line you already have."})
	}
	if rowsErr != nil {
		info("⚠ Couldn't read Claude Code's session files")
	}
	for g := sessions.Working; g <= sessions.Snoozed; g++ {
		var group []sessions.Row
		for _, r := range rows {
			if r.Group == g {
				group = append(group, r)
			}
		}
		if len(group) == 0 {
			continue
		}
		items = append(items, menuItem{kind: kindSeparator})
		info(fmt.Sprintf("%s (%d)", strings.ToUpper(g.Title()), len(group)))
		for _, r := range group {
			label := sessionLabel(r)
			if g == sessions.Snoozed {
				label += "  · until " + output.Until(r.SnoozedUntil, now)
			}
			items = append(items, menuItem{kind: kindSession, label: label, tooltip: r.Detail, row: r})
			if r.Detail != "" && g != sessions.Idle {
				info("      " + output.Truncate(r.Detail, 70))
			}
			for _, e := range r.ETAs {
				// Minute precision keeps the menu from being rebuilt every few seconds.
				info("      " + output.Truncate(e.Line(now.Truncate(time.Minute)), 70))
			}
			switch g {
			case sessions.NeedsYou:
				items = append(items, menuItem{kind: kindSnooze, label: "      Snooze", row: r, hours: sessions.SnoozeChoices})
			case sessions.Snoozed:
				items = append(items, menuItem{kind: kindWake, label: "      Wake now", row: r})
			}
		}
	}
	if len(rows) == 0 && rowsErr == nil {
		items = append(items, menuItem{kind: kindSeparator})
		info("No open Claude Code sessions")
	}
	items = append(items,
		menuItem{kind: kindSeparator},
		menuItem{kind: kindRefresh, label: "Refresh"})
	if st.Connected {
		items = append(items, menuItem{kind: kindDisconnect, label: "Disconnect from Claude Code",
			tooltip: "Removes Clauntrol from Claude Code's status line and puts back the one you had before."})
	}
	items = append(items, menuItem{kind: kindAbout, label: "Made by Less Work"},
		menuItem{kind: kindQuit, label: "Quit Clauntrol"})
	return items
}

func sessionLabel(r sessions.Row) string {
	label := r.Title + "  —  " + r.Folder
	if r.BackgroundJobs > 0 {
		label += fmt.Sprintf("  ↻%d", r.BackgroundJobs)
	}
	return label
}

func signature(items []menuItem) string {
	var b strings.Builder
	for _, it := range items {
		fmt.Fprintf(&b, "%d|%s|%t|%s\n", it.kind, it.label, it.checked, it.row.ID)
	}
	return b.String()
}

func (a *app) rebuild(items []menuItem) {
	a.mu.Lock()
	if a.done != nil {
		close(a.done) // stop the listeners of the previous menu
	}
	done := make(chan struct{})
	a.done = done
	a.mu.Unlock()

	systray.ResetMenu()
	for _, it := range items {
		it := it
		switch it.kind {
		case kindSeparator:
			systray.AddSeparator()
		case kindInfo:
			systray.AddMenuItem(it.label, "").Disable()
		case kindSession:
			m := systray.AddMenuItem(it.label, it.tooltip)
			a.listen(m, done, func() {
				if res := Open(execRunner{}, it.row, nil); res != Nothing && res != OpenedApp {
					a.setNotice(it.row.Title + ": " + string(res))
				}
			})
		case kindRefresh:
			a.listen(systray.AddMenuItem(it.label, ""), done, func() {
				a.refreshSessions()
				a.render()
			})
		case kindConnect:
			a.listen(systray.AddMenuItem(it.label, it.tooltip), done, func() {
				if err := a.deps.Claude.Connect(a.deps.Executable); err != nil {
					a.setNotice("Couldn't connect: " + err.Error())
				} else {
					a.setNotice("Connected. Limits appear after your next Claude Code message.")
				}
				a.refreshSessions()
				a.render()
			})
		case kindDisconnect:
			a.listen(systray.AddMenuItem(it.label, it.tooltip), done, func() {
				if err := a.deps.Claude.Disconnect(); err != nil {
					a.setNotice("Couldn't disconnect: " + err.Error())
				}
				a.refreshSessions()
				a.render()
			})
		case kindAbout:
			a.listen(systray.AddMenuItem(it.label, "less-work.com"), done, func() {
				_ = execRunner{}.Run("xdg-open", "", "https://less-work.com")
			})
		case kindQuit:
			a.listen(systray.AddMenuItem(it.label, ""), done, systray.Quit)
		case kindSnooze:
			parent := systray.AddMenuItem(it.label, "Hide from Needs you and the count for a while")
			for _, h := range it.hours {
				h := h
				a.listen(parent.AddSubMenuItem(fmt.Sprintf("For %d hours", h), ""), done, func() {
					_ = a.deps.Snoozes.SnoozeRow(it.row, h, time.Now())
					a.refreshSessions()
					a.render()
				})
			}
		case kindWake:
			a.listen(systray.AddMenuItem(it.label, "Move back to Needs you"), done, func() {
				_ = a.deps.Snoozes.Wake(it.row.ID)
				a.refreshSessions()
				a.render()
			})
		}
	}
}

func (a *app) listen(m *systray.MenuItem, done chan struct{}, f func()) {
	go func() {
		for {
			select {
			case <-m.ClickedCh:
				f()
			case <-done:
				return
			}
		}
	}()
}
