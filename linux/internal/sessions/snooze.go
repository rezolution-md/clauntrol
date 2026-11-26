package sessions

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"
)

// SnoozeChoices are the lengths offered to the user, in hours.
var SnoozeChoices = []int{2, 6, 24}

// Snooze hides a waiting session from "Needs you" until a time. Question is what the session
// was waiting on; a different question means something new happened and ends the snooze.
type Snooze struct {
	Until    time.Time `json:"until"`
	Question string    `json:"question"`
}

// ApplySnoozes moves snoozed sessions from NeedsYou to Snoozed and returns the snoozes still
// in force. A snooze ends when its time is up, the session stops waiting, or it asks
// something new. A snooze for a session that isn't open right now is kept until it expires.
func ApplySnoozes(rows []Row, snoozes map[string]Snooze, now time.Time) ([]Row, map[string]Snooze) {
	kept := map[string]Snooze{}
	present := map[string]bool{}
	out := make([]Row, len(rows))
	for i, r := range rows {
		present[r.ID] = true
		out[i] = r
		s, ok := snoozes[r.ID]
		if !ok || r.Group != NeedsYou || !s.Until.After(now) || s.Question != r.Detail {
			continue
		}
		kept[r.ID] = s
		out[i].Group = Snoozed
		out[i].SnoozedUntil = s.Until
	}
	for id, s := range snoozes {
		if !present[id] && s.Until.After(now) {
			kept[id] = s
		}
	}
	sort.SliceStable(out, func(i, j int) bool { return out[i].Group < out[j].Group })
	return out, kept
}

// SnoozeStore keeps snoozes in a file shared by the tray and the commands.
type SnoozeStore struct{ Path string }

// DefaultSnoozeStore is $XDG_STATE_HOME/clauntrol/snoozes.json, else ~/.local/state/….
func DefaultSnoozeStore() SnoozeStore {
	base := os.Getenv("XDG_STATE_HOME")
	if base == "" {
		home, _ := os.UserHomeDir()
		base = filepath.Join(home, ".local", "state")
	}
	return SnoozeStore{Path: filepath.Join(base, "clauntrol", "snoozes.json")}
}

func (s SnoozeStore) Load() map[string]Snooze {
	m := map[string]Snooze{}
	if b, err := os.ReadFile(s.Path); err == nil {
		_ = json.Unmarshal(b, &m)
	}
	return m
}

func (s SnoozeStore) Save(m map[string]Snooze) error {
	if err := os.MkdirAll(filepath.Dir(s.Path), 0o700); err != nil {
		return err
	}
	b, _ := json.Marshal(m)
	tmp := s.Path + ".tmp"
	if err := os.WriteFile(tmp, b, 0o600); err != nil {
		return err
	}
	return os.Rename(tmp, s.Path)
}

// Apply loads the snoozes, applies them to rows, and saves the ones still in force.
func (s SnoozeStore) Apply(rows []Row, now time.Time) []Row {
	current := s.Load()
	out, kept := ApplySnoozes(rows, current, now)
	if len(kept) != len(current) {
		_ = s.Save(kept)
	}
	return out
}

// SnoozeRow snoozes a waiting session for some hours.
func (s SnoozeStore) SnoozeRow(r Row, hours int, now time.Time) error {
	m := s.Load()
	m[r.ID] = Snooze{Until: now.Add(time.Duration(hours) * time.Hour), Question: r.Detail}
	return s.Save(m)
}

// Wake ends a snooze now.
func (s SnoozeStore) Wake(id string) error {
	m := s.Load()
	delete(m, id)
	return s.Save(m)
}

// ShortID is the short handle shown in `clauntrol status` and accepted by the commands.
func ShortID(r Row) string {
	id := strings.TrimPrefix(firstNonEmpty(r.SessionID, r.ID), "local_")
	if len(id) > 8 {
		id = id[:8]
	}
	return id
}

// Find picks the session a user means: a short id or id prefix, or a part of the title.
func Find(rows []Row, query string) (Row, error) {
	q := strings.ToLower(strings.TrimSpace(query))
	if q == "" {
		return Row{}, errors.New("say which session: a short id from `clauntrol status`, or part of its title")
	}
	var matches []Row
	for _, r := range rows {
		ids := []string{strings.ToLower(r.ID), strings.ToLower(r.SessionID), strings.ToLower(ShortID(r))}
		for _, id := range ids {
			if id != "" && strings.HasPrefix(strings.TrimPrefix(id, "local_"), q) {
				matches = append(matches, r)
				break
			}
		}
	}
	if len(matches) == 0 {
		for _, r := range rows {
			if strings.Contains(strings.ToLower(r.Title), q) {
				matches = append(matches, r)
			}
		}
	}
	switch len(matches) {
	case 0:
		return Row{}, fmt.Errorf("no open session matches %q", query)
	case 1:
		return matches[0], nil
	}
	var names []string
	for _, m := range matches {
		names = append(names, fmt.Sprintf("%s (%s)", m.Title, ShortID(m)))
	}
	return Row{}, fmt.Errorf("%q matches %d sessions: %s", query, len(matches), strings.Join(names, ", "))
}
