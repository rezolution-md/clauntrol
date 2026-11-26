// Package output formats sessions and limits for terminals, bars and the tray.
package output

import (
	"encoding/json"
	"fmt"
	"math"
	"strings"
	"time"

	"github.com/rezolution-md/clauntrol/linux/internal/sessions"
	"github.com/rezolution-md/clauntrol/linux/internal/usage"
)

// StaleAfter is when shown numbers count as old.
const StaleAfter = 15 * time.Minute

// Counts of sessions that are running something, and waiting on the user.
func Counts(rows []sessions.Row) (running, needsYou int) {
	for _, r := range rows {
		if r.Group == sessions.Working || r.BackgroundJobs > 0 {
			running++
		}
		if r.Group == sessions.NeedsYou {
			needsYou++
		}
	}
	return
}

// Title is the short summary, e.g. "64% ▶2 ?2".
func Title(rows []sessions.Row, st usage.State) string {
	parts := []string{"–"}
	if st.Snapshot != nil {
		if h := st.Snapshot.Headline(); h != nil {
			parts[0] = fmt.Sprintf("%d%%", int(math.Round(h.Percent)))
		}
	}
	running, needs := Counts(rows)
	if running > 0 {
		parts = append(parts, fmt.Sprintf("▶%d", running))
	}
	if needs > 0 {
		parts = append(parts, fmt.Sprintf("?%d", needs))
	}
	return strings.Join(parts, " ")
}

// LimitLine is one limit as text: "5-hour   64%  resets in 1h 41m".
func LimitLine(w usage.Window, now time.Time) string {
	line := fmt.Sprintf("%-16s %3d%%", w.Label, int(math.Round(w.Percent)))
	if r := usage.ResetText(w.ResetsAt, now); r != "" {
		line += "  resets in " + r
	}
	return line
}

// Ago is "just now", "12m ago", "3h ago" or "2d ago".
func Ago(t, now time.Time) string {
	d := now.Sub(t)
	switch {
	case t.IsZero():
		return ""
	case d < time.Minute:
		return "just now"
	case d < time.Hour:
		return fmt.Sprintf("%dm ago", int(d.Minutes()))
	case d < 24*time.Hour:
		return fmt.Sprintf("%dh ago", int(d.Hours()))
	}
	return fmt.Sprintf("%dd ago", int(d.Hours()/24))
}

// Text is the full readable summary for a terminal.
func Text(rows []sessions.Row, st usage.State, sessionsErr error, now time.Time) string {
	var b strings.Builder
	if st.Snapshot != nil {
		for _, w := range st.Snapshot.Windows {
			b.WriteString(LimitLine(w, now) + "\n")
		}
		if st.Snapshot.Extra != nil {
			b.WriteString(LimitLine(*st.Snapshot.Extra, now) + "\n")
		}
		fmt.Fprintf(&b, "(limits updated %s)\n", Ago(st.Snapshot.FetchedAt, now))
	}
	if st.Problem != "" {
		b.WriteString("! " + st.Problem + "\n")
	}
	if st.SaveWarning {
		b.WriteString("! A renewed login couldn't be saved yet; it will be retried on the next check.\n")
	}
	if sessionsErr != nil {
		b.WriteString("! Couldn't read Claude Code's session files.\n")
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
		fmt.Fprintf(&b, "\n%s (%d)\n", strings.ToUpper(g.Title()), len(group))
		for _, r := range group {
			line := "  " + r.Title + "  (" + r.Folder + ")"
			if r.Group == sessions.NeedsYou || r.Group == sessions.Snoozed {
				line += "  [" + sessions.ShortID(r) + "]"
			}
			if r.Group == sessions.Snoozed {
				line += "  until " + Until(r.SnoozedUntil, now)
			} else if a := Ago(r.LastActivity, now); a != "" && r.Group != sessions.Working {
				line += "  " + a
			}
			b.WriteString(line + "\n")
			if r.Detail != "" {
				b.WriteString("    " + Truncate(r.Detail, 100) + "\n")
			}
			for _, e := range r.ETAs {
				b.WriteString("    " + Truncate(e.Line(now), 100) + "\n")
			}
			if r.BackgroundJobs > 0 {
				fmt.Fprintf(&b, "    ↻ %s running\n", plural(r.BackgroundJobs, "command"))
			}
		}
	}
	if len(rows) == 0 && sessionsErr == nil {
		b.WriteString("\nNo open Claude Code sessions.\n")
	}
	return b.String()
}

// Until is a wake-up time: "16:54" today, "Thu 09:30" later.
func Until(t, now time.Time) string {
	t = t.Local()
	if t.Sub(now) < 20*time.Hour {
		return t.Format("15:04")
	}
	return t.Format("Mon 15:04")
}

// Waybar is the JSON object Waybar's custom module expects.
func Waybar(rows []sessions.Row, st usage.State, sessionsErr error, now time.Time) []byte {
	out := struct {
		Text       string   `json:"text"`
		Tooltip    string   `json:"tooltip"`
		Class      []string `json:"class"`
		Percentage int      `json:"percentage"`
	}{Text: markupTitle(rows, st), Tooltip: strings.TrimSpace(Text(rows, st, sessionsErr, now))}
	out.Class = Classes(rows, st, now)
	if st.Snapshot != nil {
		if h := st.Snapshot.Headline(); h != nil {
			out.Percentage = int(math.Round(h.Percent))
		}
	}
	b, _ := json.Marshal(out)
	return b
}

// ClaudeOrange is the colour of the waiting count.
const ClaudeOrange = "#D97757"

// markupTitle is Title with the waiting count in Claude's orange, as Pango markup, which
// Waybar renders in a custom module's text (unless "escape" is turned on).
func markupTitle(rows []sessions.Row, st usage.State) string {
	t := Title(rows, st)
	if _, needs := Counts(rows); needs > 0 {
		count := fmt.Sprintf("?%d", needs)
		t = strings.TrimSuffix(t, count) + fmt.Sprintf("<span color='%s'>%s</span>", ClaudeOrange, count)
	}
	return t
}

// Classes are the CSS classes for bars: normal|warn|critical by the 5-hour limit, plus
// needs-you, stale, or error when there are no numbers at all.
func Classes(rows []sessions.Row, st usage.State, now time.Time) []string {
	var classes []string
	if st.Snapshot == nil || st.Snapshot.Headline() == nil {
		classes = append(classes, "error")
	} else {
		switch usage.LevelFor(st.Snapshot.Headline().Percent) {
		case usage.Critical:
			classes = append(classes, "critical")
		case usage.Warn:
			classes = append(classes, "warn")
		default:
			classes = append(classes, "normal")
		}
		if now.Sub(st.Snapshot.FetchedAt) > StaleAfter {
			classes = append(classes, "stale")
		}
	}
	if _, needs := Counts(rows); needs > 0 {
		classes = append(classes, "needs-you")
	}
	return classes
}

// Line is one plain line for Polybar or i3blocks.
func Line(rows []sessions.Row, st usage.State) string { return Title(rows, st) }

// Truncate shortens s to at most n characters, ending in "…".
func Truncate(s string, n int) string {
	r := []rune(s)
	if len(r) <= n {
		return s
	}
	return strings.TrimSpace(string(r[:n-1])) + "…"
}

func plural(n int, word string) string {
	if n == 1 {
		return "1 " + word
	}
	return fmt.Sprintf("%d %ss", n, word)
}
