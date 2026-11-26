// Package usage holds the Claude plan limits, as Claude Code hands them to its status line.
package usage

import (
	"fmt"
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
