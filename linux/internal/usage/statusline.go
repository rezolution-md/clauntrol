package usage

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"
)

// Claude Code includes `rate_limits` in the JSON it sends its status line command (for
// claude.ai subscribers, after the session's first reply):
//
//	"rate_limits": {"five_hour": {"used_percentage": 23.5, "resets_at": 1738425600},
//	                "seven_day": {"used_percentage": 41.2, "resets_at": 1738857600}}
//
// Clauntrol runs as that command, saves the limits to a small file, and reads them from
// there, so it never touches a login.

// Dir is ~/.claude/clauntrol, where the saved limits and the previous status line live.
func Dir() string {
	home, _ := os.UserHomeDir()
	return filepath.Join(home, ".claude", "clauntrol")
}

// LimitsFile is where the limits from the last status line update are saved.
func LimitsFile() string { return filepath.Join(Dir(), "limits.json") }

var labels = map[string]string{"five_hour": "5-hour", "seven_day": "Weekly"}

type savedWindow struct {
	UsedPercentage float64  `json:"used_percentage"`
	ResetsAt       *float64 `json:"resets_at,omitempty"`
}

type savedLimits struct {
	Version   int                    `json:"version"`
	UpdatedAt int64                  `json:"updatedAt"`
	Windows   map[string]savedWindow `json:"windows"`
}

// Record saves the limits from one status line update. Input without limits (before the
// first reply, or an API-key login) leaves the saved ones alone. It reports whether it saved.
func Record(statusLineInput []byte, now time.Time, file string) bool {
	var in struct {
		RateLimits map[string]struct {
			UsedPercentage *float64 `json:"used_percentage"`
			ResetsAt       *float64 `json:"resets_at"`
		} `json:"rate_limits"`
	}
	if json.Unmarshal(statusLineInput, &in) != nil || len(in.RateLimits) == 0 {
		return false
	}
	out := savedLimits{Version: 1, UpdatedAt: now.UnixMilli(), Windows: map[string]savedWindow{}}
	for key, w := range in.RateLimits {
		if w.UsedPercentage != nil {
			out.Windows[key] = savedWindow{UsedPercentage: *w.UsedPercentage, ResetsAt: w.ResetsAt}
		}
	}
	if len(out.Windows) == 0 {
		return false
	}
	b, _ := json.Marshal(out)
	return writeAtomic(file, b, 0o644) == nil
}

// Read is the saved limits, without windows whose reset time has passed (their number is no
// longer true). Nil when nothing was saved yet or nothing current is left.
func Read(file string, now time.Time) *Snapshot {
	b, err := os.ReadFile(file)
	if err != nil {
		return nil
	}
	var saved savedLimits
	if json.Unmarshal(b, &saved) != nil || saved.UpdatedAt == 0 {
		return nil
	}
	snap := &Snapshot{FetchedAt: time.UnixMilli(saved.UpdatedAt)}
	for key, w := range saved.Windows {
		var reset *time.Time
		if w.ResetsAt != nil {
			t := time.Unix(int64(*w.ResetsAt), 0)
			if !t.After(now) {
				continue
			}
			reset = &t
		}
		label, ok := labels[key]
		if !ok {
			label = readable(key)
		}
		snap.Windows = append(snap.Windows, Window{ID: key, Label: label, Percent: w.UsedPercentage, ResetsAt: reset})
	}
	if len(snap.Windows) == 0 {
		return nil
	}
	sort.Slice(snap.Windows, func(i, j int) bool {
		ri, rj := rank(snap.Windows[i].ID), rank(snap.Windows[j].ID)
		if ri != rj {
			return ri < rj
		}
		return snap.Windows[i].ID < snap.Windows[j].ID
	})
	return snap
}

func rank(id string) int {
	switch id {
	case "five_hour":
		return 0
	case "seven_day":
		return 1
	}
	return 2
}

func readable(key string) string {
	var words []string
	for _, w := range strings.Split(key, "_") {
		if w != "" {
			words = append(words, strings.ToUpper(w[:1])+w[1:])
		}
	}
	return strings.Join(words, " ")
}

// State is what the tray and the status command show about limits.
type State struct {
	Snapshot  *Snapshot
	Connected bool
	// Problem explains why there are no numbers, when there are none.
	Problem string
}

// Load reads the saved limits and whether Clauntrol is connected to Claude Code.
func Load(s ClaudeSettings, now time.Time) State {
	st := State{Snapshot: Read(LimitsFile(), now), Connected: s.IsConnected()}
	switch {
	case !st.Connected:
		st.Problem = "Not connected to Claude Code, so no plan limits. Run: clauntrol connect"
	case st.Snapshot == nil:
		st.Problem = "Limits appear after your next message in a Claude Code session that shows a status line."
	}
	return st
}

// ClaudeSettings connects Clauntrol to Claude Code by making it the status line command in
// Claude Code's settings.json. A status line that was there before is kept, still run by
// Clauntrol, and put back on disconnect. Only ever done when the user asks for it.
type ClaudeSettings struct {
	SettingsFile string // Claude Code's settings.json
	PreviousFile string // the status line that was set before Clauntrol
}

// DefaultClaudeSettings uses Claude Code's settings in its config folder.
func DefaultClaudeSettings(configDir string) ClaudeSettings {
	return ClaudeSettings{
		SettingsFile: filepath.Join(configDir, "settings.json"),
		PreviousFile: filepath.Join(Dir(), "previous-statusline.json"),
	}
}

// ErrUnreadableSettings means settings.json isn't valid JSON, so it is left alone.
var ErrUnreadableSettings = errors.New("Claude Code's settings.json isn't valid JSON; not changing it")

// StatusLineCommand is the command that makes Clauntrol record limits.
func StatusLineCommand(executable string) string { return `"` + executable + `" statusline` }

func isOurs(command string) bool {
	return strings.Contains(strings.ToLower(command), "clauntrol") &&
		(strings.HasSuffix(command, " statusline") || strings.Contains(command, "--statusline"))
}

func (s ClaudeSettings) load() (map[string]any, error) {
	b, err := os.ReadFile(s.SettingsFile)
	if os.IsNotExist(err) {
		return map[string]any{}, nil
	}
	if err != nil {
		return nil, err
	}
	var m map[string]any
	if json.Unmarshal(b, &m) != nil || m == nil {
		return nil, ErrUnreadableSettings
	}
	return m, nil
}

func statusLine(m map[string]any) map[string]any {
	sl, _ := m["statusLine"].(map[string]any)
	return sl
}

// IsConnected reports whether Clauntrol is Claude Code's status line command.
func (s ClaudeSettings) IsConnected() bool {
	m, err := s.load()
	if err != nil {
		return false
	}
	cmd, _ := statusLine(m)["command"].(string)
	return isOurs(cmd)
}

// PreviousCommand is the status line command that was set before Clauntrol.
func (s ClaudeSettings) PreviousCommand() string {
	b, err := os.ReadFile(s.PreviousFile)
	if err != nil {
		return ""
	}
	var m map[string]any
	if json.Unmarshal(b, &m) != nil {
		return ""
	}
	cmd, _ := m["command"].(string)
	return cmd
}

// Connect makes Clauntrol the status line command, keeping the previous one.
func (s ClaudeSettings) Connect(executable string) error {
	m, err := s.load()
	if err != nil {
		return err
	}
	current := statusLine(m)
	if cmd, _ := current["command"].(string); current != nil && !isOurs(cmd) {
		b, _ := json.MarshalIndent(current, "", "  ")
		if err := writeAtomic(s.PreviousFile, b, 0o644); err != nil {
			return err
		}
	}
	line := map[string]any{"type": "command", "command": StatusLineCommand(executable)}
	if p, ok := current["padding"]; ok {
		line["padding"] = p
	}
	m["statusLine"] = line
	if err := s.backupOnce(); err != nil {
		return err
	}
	return s.save(m)
}

// Disconnect puts back the previous status line, or removes Clauntrol's.
func (s ClaudeSettings) Disconnect() error {
	if !s.IsConnected() {
		return nil
	}
	m, err := s.load()
	if err != nil {
		return err
	}
	delete(m, "statusLine")
	if b, err := os.ReadFile(s.PreviousFile); err == nil {
		var prev map[string]any
		if json.Unmarshal(b, &prev) == nil && prev != nil {
			m["statusLine"] = prev
		}
	}
	if err := s.save(m); err != nil {
		return err
	}
	_ = os.Remove(s.PreviousFile)
	return nil
}

func (s ClaudeSettings) save(m map[string]any) error {
	b, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		return err
	}
	mode := os.FileMode(0o644)
	if info, err := os.Stat(s.SettingsFile); err == nil {
		mode = info.Mode().Perm()
	}
	return writeAtomic(s.SettingsFile, append(b, '\n'), mode)
}

// backupOnce keeps a copy of settings.json from before Clauntrol first changed it.
func (s ClaudeSettings) backupOnce() error {
	backup := s.SettingsFile + ".before-clauntrol"
	if _, err := os.Stat(backup); err == nil {
		return nil
	}
	b, err := os.ReadFile(s.SettingsFile)
	if os.IsNotExist(err) {
		return nil
	}
	if err != nil {
		return err
	}
	return os.WriteFile(backup, b, 0o600)
}

func writeAtomic(path string, data []byte, mode os.FileMode) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	tmp, err := os.CreateTemp(filepath.Dir(path), ".tmp-*")
	if err != nil {
		return err
	}
	defer os.Remove(tmp.Name())
	if err := tmp.Chmod(mode); err != nil {
		tmp.Close()
		return err
	}
	if _, err := tmp.Write(data); err != nil {
		tmp.Close()
		return err
	}
	if err := tmp.Close(); err != nil {
		return err
	}
	return os.Rename(tmp.Name(), path)
}
