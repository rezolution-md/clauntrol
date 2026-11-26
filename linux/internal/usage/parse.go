// Package usage fetches and interprets the Claude plan limits.
package usage

import (
	"encoding/json"
	"errors"
	"fmt"
	"regexp"
	"sort"
	"strings"
	"time"
)

// Window is one limit, e.g. the 5-hour or the weekly one.
type Window struct {
	ID       string     `json:"id"`
	Label    string     `json:"label"`
	Percent  float64    `json:"percent"`
	ResetsAt *time.Time `json:"resetsAt,omitempty"`
}

// Snapshot is one reading of all limits.
type Snapshot struct {
	Windows   []Window  `json:"windows"`
	Extra     *Window   `json:"extra,omitempty"`
	FetchedAt time.Time `json:"fetchedAt"`
}

// Headline is the 5-hour window if present, otherwise the first one.
func (s Snapshot) Headline() *Window {
	for i := range s.Windows {
		if s.Windows[i].ID == "five_hour" {
			return &s.Windows[i]
		}
	}
	if len(s.Windows) > 0 {
		return &s.Windows[0]
	}
	return nil
}

// ErrNotUsage means the reply was not a usage reply.
var ErrNotUsage = errors.New("not a usage reply")

// Parse reads the usage reply. The `limits` list (what Claude's own usage card is drawn
// from, including per-model limits) is used when present; otherwise the per-window objects.
func Parse(b []byte, now time.Time) (Snapshot, error) {
	var root map[string]json.RawMessage
	if json.Unmarshal(b, &root) != nil {
		return Snapshot{}, ErrNotUsage
	}
	windows := limitsList(root["limits"])
	if len(windows) == 0 {
		for key, raw := range root {
			if key == "extra_usage" {
				continue
			}
			var obj map[string]any
			if json.Unmarshal(raw, &obj) != nil {
				continue
			}
			pct, ok := number(obj["utilization"])
			if !ok {
				continue
			}
			windows = append(windows, Window{ID: key, Label: labelFor(key), Percent: pct, ResetsAt: parseTime(obj["resets_at"])})
		}
	}
	sort.SliceStable(windows, func(i, j int) bool {
		ri, rj := rank(windows[i].ID), rank(windows[j].ID)
		if ri != rj {
			return ri < rj
		}
		return windows[i].ID < windows[j].ID
	})
	if len(windows) == 0 {
		return Snapshot{}, ErrNotUsage
	}
	snap := Snapshot{Windows: windows, FetchedAt: now}
	var extra map[string]any
	if json.Unmarshal(root["extra_usage"], &extra) == nil {
		if on, _ := extra["is_enabled"].(bool); on {
			pct, _ := number(extra["utilization"])
			snap.Extra = &Window{ID: "extra_usage", Label: "Extra usage", Percent: pct}
		}
	}
	return snap, nil
}

func limitsList(raw json.RawMessage) []Window {
	var list []map[string]any
	if json.Unmarshal(raw, &list) != nil {
		return nil
	}
	var out []Window
	for _, e := range list {
		kind, _ := e["kind"].(string)
		pct, ok := number(e["percent"])
		if kind == "" || !ok {
			continue
		}
		scopeName := ""
		if scope, _ := e["scope"].(map[string]any); scope != nil {
			if m, _ := scope["model"].(map[string]any); m != nil {
				scopeName, _ = m["display_name"].(string)
			}
			if scopeName == "" {
				if s, _ := scope["surface"].(map[string]any); s != nil {
					scopeName, _ = s["display_name"].(string)
				} else {
					scopeName, _ = scope["surface"].(string)
				}
			}
		}
		var id, label string
		switch kind {
		case "session":
			id, label = "five_hour", "5-hour"
		case "weekly_all":
			id, label = "seven_day", "Weekly"
		case "weekly_scoped":
			name := scopeName
			if name == "" {
				name = "Other"
			}
			id, label = "seven_day_"+strings.ToLower(name), "Weekly · "+name
		default:
			id, label = kind, labelFor(kind)
			if scopeName != "" {
				label += " · " + scopeName
			}
		}
		out = append(out, Window{ID: id, Label: label, Percent: pct, ResetsAt: parseTime(e["resets_at"])})
	}
	return out
}

func labelFor(key string) string {
	switch key {
	case "five_hour":
		return "5-hour"
	case "seven_day":
		return "Weekly"
	}
	weekly := strings.HasPrefix(key, "seven_day_")
	rest := strings.TrimPrefix(key, "seven_day_")
	var words []string
	for _, w := range strings.Split(rest, "_") {
		if w != "" {
			words = append(words, strings.ToUpper(w[:1])+w[1:])
		}
	}
	if weekly {
		return "Weekly · " + strings.Join(words, " ")
	}
	return strings.Join(words, " ")
}

func rank(id string) int {
	switch {
	case id == "five_hour":
		return 0
	case id == "seven_day":
		return 1
	case strings.HasPrefix(id, "seven_day_"):
		return 2
	}
	return 3
}

func number(v any) (float64, bool) {
	n, ok := v.(float64) // JSON booleans decode as bool, so they never pass here
	return n, ok
}

var fraction = regexp.MustCompile(`\.\d+`)

func parseTime(v any) *time.Time {
	s, ok := v.(string)
	if !ok || s == "" {
		return nil
	}
	for _, layout := range []string{time.RFC3339Nano, time.RFC3339} {
		if t, err := time.Parse(layout, s); err == nil {
			return &t
		}
	}
	if t, err := time.Parse(time.RFC3339, fraction.ReplaceAllString(s, "")); err == nil {
		return &t
	}
	return nil
}

// ResetText is the time left until t: "27m", "1h 27m", "2d 14h", "now", or "" if unknown.
func ResetText(t *time.Time, now time.Time) string {
	if t == nil {
		return ""
	}
	d := t.Sub(now)
	if d <= 0 {
		return "now"
	}
	minutes := int(d.Minutes())
	if minutes < 1 {
		minutes = 1
	}
	if minutes < 60 {
		return fmt.Sprintf("%dm", minutes)
	}
	hours := minutes / 60
	if hours < 24 {
		return fmt.Sprintf("%dh %dm", hours, minutes%60)
	}
	return fmt.Sprintf("%dd %dh", hours/24, hours%24)
}

// Level is how close a limit is to full.
type Level int

const (
	Normal Level = iota
	Warn
	Critical
)

func LevelFor(percent float64) Level {
	switch {
	case percent >= 95:
		return Critical
	case percent >= 80:
		return Warn
	}
	return Normal
}
