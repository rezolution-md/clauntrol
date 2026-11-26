// Package sessions lists live Claude Code sessions and works out which ones are working,
// running something in the background, waiting on the user, unread or idle.
package sessions

import (
	"encoding/json"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"syscall"
	"time"
)

// Group is where a session is shown. The order of the constants is the display order.
type Group int

const (
	Working Group = iota
	Background
	NeedsYou
	Unseen
	Idle
	Snoozed
)

func (g Group) String() string {
	return [...]string{"working", "background", "needsYou", "unseen", "idle", "snoozed"}[g]
}

// Title is the heading shown above the group.
func (g Group) Title() string {
	return [...]string{"Working now", "Running in background", "Needs you", "Finished · not seen", "Idle", "Snoozed"}[g]
}

// Row is one session as shown to the user.
type Row struct {
	ID             string // desktop local_… id when known, else the session id
	SessionID      string // Claude Code session id (transcript name, --resume)
	DesktopID      string // desktop app id, empty when not a desktop session
	Title          string
	Folder         string
	Cwd            string
	Detail         string
	Entrypoint     string
	Tmux           string
	Group          Group
	LastActivity   time.Time
	BackgroundJobs int
	SnoozedUntil   time.Time // set only for rows in the Snoozed group
	ETAs           []ETA     // finish estimates recorded with the eta skill
}

// Reader loads sessions. Zero-valued function fields use the real system.
type Reader struct {
	ConfigDir  string // ~/.claude or $CLAUDE_CONFIG_DIR
	DesktopDir string // the desktop app's claude-code-sessions folder; may not exist
	ETADir     string // where the eta skill records estimates; empty to skip
	Alive      func(pid int) bool
	Jobs       func() map[int]int

	desktopPaths map[string]string
}

// DefaultConfigDir follows Claude Code: $CLAUDE_CONFIG_DIR, else ~/.claude.
func DefaultConfigDir() string {
	if d := os.Getenv("CLAUDE_CONFIG_DIR"); d != "" {
		return d
	}
	home, _ := os.UserHomeDir()
	return filepath.Join(home, ".claude")
}

// DefaultDesktopDir is where the Claude desktop app (productName "Claude") keeps its
// per-session files: Electron's userData folder, which is $XDG_CONFIG_HOME/Claude on Linux.
func DefaultDesktopDir() string {
	base := os.Getenv("XDG_CONFIG_HOME")
	if base == "" {
		home, _ := os.UserHomeDir()
		base = filepath.Join(home, ".config")
	}
	return filepath.Join(base, "Claude", "claude-code-sessions")
}

func processAlive(pid int) bool {
	err := syscall.Kill(pid, 0)
	return err == nil || err == syscall.EPERM
}

// Load returns the live sessions, sorted by group and then most recent activity. It fails
// only when the sessions folder itself cannot be read; bad individual files are skipped.
func (r *Reader) Load() ([]Row, error) {
	alive := r.Alive
	if alive == nil {
		alive = processAlive
	}
	jobsFn := r.Jobs
	if jobsFn == nil {
		jobsFn = func() map[int]int { return ParseJobs("/proc") }
	}
	entries, err := os.ReadDir(filepath.Join(r.ConfigDir, "sessions"))
	if err != nil {
		if os.IsNotExist(err) {
			return nil, nil
		}
		return nil, err
	}
	jobs := jobsFn()
	var rows []Row
	seen := map[string]bool{}
	for _, e := range entries {
		if e.IsDir() || !strings.HasSuffix(e.Name(), ".json") {
			continue
		}
		live := readObject(filepath.Join(r.ConfigDir, "sessions", e.Name()))
		if live == nil {
			continue
		}
		pid, ok := number(live["pid"])
		if !ok || !alive(int(pid)) {
			continue
		}
		hostID := str(live["hostSessionId"])
		var desktop map[string]any
		if hostID != "" {
			desktop = r.desktopRecord(hostID)
		}
		if b, _ := desktop["isArchived"].(bool); b {
			continue
		}
		id := hostID
		if id == "" {
			id = str(live["sessionId"])
		}
		if id == "" {
			id = e.Name()
		}
		if seen[id] {
			continue
		}
		seen[id] = true
		row := r.makeRow(id, live, desktop, jobs[int(pid)])
		now := time.Now()
		for _, t := range ETATasks(r.ETADir, row.SessionID, now) {
			row.ETAs = append(row.ETAs, Estimate(t, now, alive, nil))
		}
		rows = append(rows, row)
	}
	sort.SliceStable(rows, func(i, j int) bool {
		if rows[i].Group != rows[j].Group {
			return rows[i].Group < rows[j].Group
		}
		return rows[i].LastActivity.After(rows[j].LastActivity)
	})
	return rows, nil
}

func (r *Reader) makeRow(id string, live, desktop map[string]any, jobs int) Row {
	cwd := firstNonEmpty(str(desktop["cwd"]), str(live["cwd"]))
	row := Row{
		ID:         id,
		SessionID:  str(live["sessionId"]),
		Title:      firstNonEmpty(str(desktop["title"]), str(live["name"]), filepath.Base(cwd), "Untitled session"),
		Cwd:        cwd,
		Folder:     filepath.Base(cwd),
		Entrypoint: str(live["entrypoint"]),
		Tmux:       str(live["tmux"]),
	}
	if desktop != nil {
		row.DesktopID = id
	}
	busy := str(live["status"]) == "busy"
	row.LastActivity = firstTime(millis(desktop["lastActivityAt"]), millis(live["updatedAt"]))

	var question, detail string
	blocked, unseen := false, false
	if desktop != nil {
		question, detail, blocked, unseen = desktopState(desktop)
	} else if text, at, ok := r.lastAssistant(row.SessionID, cwd); ok {
		if q, isQ := QuestionLine(text); isQ {
			question, blocked = q, true
		} else {
			detail = FirstLine(text)
		}
		if at.After(row.LastActivity) {
			row.LastActivity = at
		}
	}

	switch {
	case busy:
		row.Group = Working
	case blocked:
		row.Group = NeedsYou
		row.Detail = firstNonEmpty(question, detail)
	case jobs > 0:
		row.Group = Background
		row.Detail = detail
	case unseen:
		row.Group = Unseen
		row.Detail = detail
	default:
		row.Group = Idle
		row.Detail = detail
	}
	if !busy {
		row.BackgroundJobs = jobs // a busy session's shell is just its current step
	}
	return row
}

// desktopState applies the macOS rules to a desktop-app session record.
func desktopState(d map[string]any) (question, detail string, blocked, unseen bool) {
	summary, _ := d["postTurnSummary"].(map[string]any)
	wrap, _ := d["turnWrapUp"].(map[string]any)
	// A summary only counts if it describes the latest assistant message.
	if summary != nil {
		last, sum := str(d["lastAssistantUuid"]), str(summary["summarizes_uuid"])
		if last != "" && sum != "" && last != sum {
			summary = nil
		}
	}
	question = firstNonEmpty(str(wrap["needsUser"]), str(summary["needs_action"]))
	blocked = str(summary["status_category"]) == "blocked" || (summary == nil && str(wrap["needsUser"]) != "")
	detail = firstNonEmpty(str(summary["status_detail"]), str(wrap["description"]))
	if end, focus := millis(d["lastTurnEdgeAt"]), millis(d["lastFocusedAt"]); !end.IsZero() && !focus.IsZero() {
		unseen = end.After(focus)
	}
	return
}

func (r *Reader) desktopRecord(id string) map[string]any {
	if r.DesktopDir == "" {
		return nil
	}
	if p, ok := r.desktopPaths[id]; ok {
		if obj := readObject(p); obj != nil {
			return obj
		}
	}
	r.desktopPaths = map[string]string{}
	_ = filepath.WalkDir(r.DesktopDir, func(p string, d os.DirEntry, err error) error {
		if err != nil {
			return nil
		}
		name := d.Name()
		if !d.IsDir() && strings.HasPrefix(name, "local_") && strings.HasSuffix(name, ".json") {
			r.desktopPaths[strings.TrimSuffix(name, ".json")] = p
		}
		return nil
	})
	if p, ok := r.desktopPaths[id]; ok {
		return readObject(p)
	}
	return nil
}

func readObject(path string) map[string]any {
	b, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	var m map[string]any
	if json.Unmarshal(b, &m) != nil {
		return nil
	}
	return m
}

func str(v any) string {
	s, _ := v.(string)
	return strings.TrimSpace(s)
}

func number(v any) (float64, bool) {
	switch n := v.(type) {
	case float64:
		return n, true
	case string:
		f, err := strconv.ParseFloat(n, 64)
		return f, err == nil
	}
	return 0, false
}

func millis(v any) time.Time {
	n, ok := number(v)
	if !ok || n <= 0 {
		return time.Time{}
	}
	return time.UnixMilli(int64(n))
}

func firstNonEmpty(values ...string) string {
	for _, v := range values {
		if v != "" {
			return v
		}
	}
	return ""
}

func firstTime(values ...time.Time) time.Time {
	for _, t := range values {
		if !t.IsZero() {
			return t
		}
	}
	return time.Time{}
}
