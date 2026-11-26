package sessions

import (
	"encoding/json"
	"fmt"
	"io"
	"math"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"time"
)

// ETA is a finish estimate a session recorded for its background work with the eta skill,
// in ~/.claude/eta/<sessionId>.json:
//
//	{"version": 1, "sessionId": "…", "updatedAt": <ms>,
//	 "tasks": [{"label": "Import rows", "startedAt": <ms>, "etaAt": <ms>,
//	            "done": 412, "total": 1000, "pid": 12345,
//	            "watch": {"file": "/path/out.log", "pattern": "(\\d+)/(\\d+)"}}]}
//
// Everything except label is optional. With watch, progress is re-read from the command's
// output, so the estimate stays current without the session doing anything.
type ETA struct {
	Label string
	// State is "at" (FinishesAt is set), "unknown" or "finished".
	State      string
	FinishesAt time.Time
	// Fraction is 0…1 when progress is known, else -1.
	Fraction float64
}

// ETATask is one task as recorded in the file.
type ETATask struct {
	Label        string
	StartedAt    time.Time
	ETAAt        time.Time
	Done, Total  *float64
	PID          int
	WatchFile    string
	WatchPattern string
}

// ETAStaleAfter: a file nobody updated for this long, with nothing to re-read, is left out.
const ETAStaleAfter = 6 * time.Hour

// DefaultETADir is where the eta skill writes: ~/.claude/eta.
func DefaultETADir() string {
	home, _ := os.UserHomeDir()
	return filepath.Join(home, ".claude", "eta")
}

// ETATasks reads a session's recorded tasks.
func ETATasks(dir, sessionID string, now time.Time) []ETATask {
	if dir == "" || sessionID == "" {
		return nil
	}
	var file struct {
		UpdatedAt float64 `json:"updatedAt"`
		Tasks     []struct {
			Label     string   `json:"label"`
			StartedAt float64  `json:"startedAt"`
			ETAAt     float64  `json:"etaAt"`
			Done      *float64 `json:"done"`
			Total     *float64 `json:"total"`
			PID       float64  `json:"pid"`
			Watch     *struct {
				File    string `json:"file"`
				Pattern string `json:"pattern"`
			} `json:"watch"`
		} `json:"tasks"`
	}
	b, err := os.ReadFile(filepath.Join(dir, sessionID+".json"))
	if err != nil || json.Unmarshal(b, &file) != nil {
		return nil
	}
	updated := msTime(file.UpdatedAt)
	var out []ETATask
	for _, t := range file.Tasks {
		if t.Label == "" {
			continue
		}
		task := ETATask{Label: t.Label, StartedAt: msTime(t.StartedAt), ETAAt: msTime(t.ETAAt),
			Done: t.Done, Total: t.Total, PID: int(t.PID)}
		if t.Watch != nil {
			task.WatchFile, task.WatchPattern = t.Watch.File, t.Watch.Pattern
		}
		if task.WatchFile == "" && task.PID == 0 && !updated.IsZero() && now.Sub(updated) > ETAStaleAfter {
			continue
		}
		out = append(out, task)
	}
	return out
}

// Estimate works out when a task will finish: from fresh progress in its output if there
// is any, otherwise from the progress or finish time the session last reported.
func Estimate(t ETATask, now time.Time, alive func(int) bool, tail func(string) (string, bool)) ETA {
	if alive == nil {
		alive = processAlive
	}
	if tail == nil {
		tail = Tail
	}
	if t.PID != 0 && !alive(t.PID) {
		return ETA{Label: t.Label, State: "finished", Fraction: 1}
	}
	done, total := t.Done, t.Total
	if t.WatchFile != "" {
		if text, ok := tail(t.WatchFile); ok {
			if d, tot, found := LastProgress(text, t.WatchPattern); found {
				done = &d
				if tot != nil {
					total = tot
				}
			}
		}
	}
	fraction := -1.0
	if done != nil && total != nil && *total > 0 {
		fraction = math.Min(math.Max(*done / *total, 0), 1)
	}
	// Average rate since the start: steady enough for a countdown, and needs no history.
	if done != nil && total != nil && !t.StartedAt.IsZero() && *done > 0 && *total > *done {
		if elapsed := now.Sub(t.StartedAt).Seconds(); elapsed > 0 {
			remaining := (*total - *done) / (*done / elapsed)
			return ETA{Label: t.Label, State: "at", FinishesAt: now.Add(time.Duration(remaining * float64(time.Second))), Fraction: fraction}
		}
	}
	if !t.ETAAt.IsZero() {
		return ETA{Label: t.Label, State: "at", FinishesAt: t.ETAAt, Fraction: fraction}
	}
	return ETA{Label: t.Label, State: "unknown", Fraction: fraction}
}

var defaultProgress = regexp.MustCompile(`(\d[\d,]*)\s*/\s*(\d[\d,]*)`)

// LastProgress finds the last "done/total" in some output, or the last match of a custom
// pattern whose group 1 is done and optional group 2 is total.
func LastProgress(text, pattern string) (done float64, total *float64, ok bool) {
	re := defaultProgress
	if pattern != "" {
		var err error
		if re, err = regexp.Compile(pattern); err != nil {
			return 0, nil, false
		}
	}
	matches := re.FindAllStringSubmatch(text, -1)
	if len(matches) == 0 || len(matches[len(matches)-1]) < 2 {
		return 0, nil, false
	}
	m := matches[len(matches)-1]
	parse := func(s string) (float64, bool) {
		f, err := strconv.ParseFloat(strings.ReplaceAll(s, ",", ""), 64)
		return f, err == nil
	}
	d, ok := parse(m[1])
	if !ok {
		return 0, nil, false
	}
	if len(m) > 2 && m[2] != "" {
		if t, ok := parse(m[2]); ok {
			total = &t
		}
	}
	return d, total, true
}

// Tail is the last 64 KB of a file, with progress-bar redraws (carriage returns) as lines.
func Tail(path string) (string, bool) {
	f, err := os.Open(path)
	if err != nil {
		return "", false
	}
	defer f.Close()
	if info, err := f.Stat(); err == nil && info.Size() > 65536 {
		_, _ = f.Seek(-65536, io.SeekEnd)
	}
	b, err := io.ReadAll(f)
	if err != nil {
		return "", false
	}
	return strings.ReplaceAll(string(b), "\r", "\n"), true
}

// Describe is "~4 min", "~1 h 20 min", "any moment", "overdue 3 min", "done" or "no estimate".
func (e ETA) Describe(now time.Time) string {
	switch e.State {
	case "finished":
		return "done"
	case "unknown":
		return "no estimate"
	}
	s := e.FinishesAt.Sub(now).Seconds()
	switch {
	case s < -60:
		return "overdue " + etaDuration(-s)
	case s < 45:
		return "any moment"
	}
	return "~" + etaDuration(s)
}

// Line is the one-line form used in menus and text output: "⏱ ~4 min · Building pages (42%)".
func (e ETA) Line(now time.Time) string {
	icon := "⏱"
	if e.State == "finished" {
		icon = "✓"
	}
	line := fmt.Sprintf("%s %s · %s", icon, e.Describe(now), e.Label)
	if e.Fraction >= 0 && e.State != "finished" {
		line += fmt.Sprintf(" (%d%%)", int(math.Round(e.Fraction*100)))
	}
	return line
}

func etaDuration(seconds float64) string {
	minutes := int(math.Max(1, math.Round(seconds/60)))
	if minutes < 60 {
		return fmt.Sprintf("%d min", minutes)
	}
	if minutes%60 == 0 {
		return fmt.Sprintf("%d h", minutes/60)
	}
	return fmt.Sprintf("%d h %d min", minutes/60, minutes%60)
}

func msTime(ms float64) time.Time {
	if ms <= 0 {
		return time.Time{}
	}
	return time.UnixMilli(int64(ms))
}
