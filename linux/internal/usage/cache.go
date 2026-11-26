package usage

import (
	"context"
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"syscall"
	"time"
)

// State is what every Clauntrol process on the machine shares: the last numbers, the pace
// of requests, and the reason the last fetch failed, if it did.
type State struct {
	Snapshot *Snapshot `json:"snapshot,omitempty"`
	Pacer    Pacer     `json:"pacer"`
	Problem  string    `json:"problem,omitempty"`
	// ProblemKind is a short machine-readable reason: no-login, login-expired, offline,
	// rate-limited, renewal-failed, error.
	ProblemKind string `json:"problemKind,omitempty"`
	SaveWarning bool   `json:"saveWarning,omitempty"`
}

// DefaultCacheDir is $XDG_CACHE_HOME/clauntrol, else ~/.cache/clauntrol.
func DefaultCacheDir() string {
	base := os.Getenv("XDG_CACHE_HOME")
	if base == "" {
		home, _ := os.UserHomeDir()
		base = filepath.Join(home, ".cache")
	}
	return filepath.Join(base, "clauntrol")
}

// Load reads the shared state without fetching.
func Load(dir string) State {
	var s State
	if b, err := os.ReadFile(filepath.Join(dir, "usage.json")); err == nil {
		_ = json.Unmarshal(b, &s)
	}
	return s
}

// Refresh fetches the limits if the shared pace allows, and returns the shared state.
// Everything happens under one file lock, so however many processes call it at once, at
// most one request is made and at most one login renewal happens.
func Refresh(ctx context.Context, dir string, c *Client, manual bool) (State, error) {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return State{}, err
	}
	lock, err := os.OpenFile(filepath.Join(dir, "lock"), os.O_CREATE|os.O_RDWR, 0o600)
	if err != nil {
		return State{}, err
	}
	defer lock.Close()
	if err := syscall.Flock(int(lock.Fd()), syscall.LOCK_EX); err != nil {
		return State{}, err
	}
	defer syscall.Flock(int(lock.Fd()), syscall.LOCK_UN)

	state := Load(dir)
	now := c.now()
	if !state.Pacer.Begin(now, manual) {
		return state, nil
	}
	pendingPath := filepath.Join(dir, "pending-login.json")
	if b, err := os.ReadFile(pendingPath); err == nil {
		c.Pending = b
	}

	snap, err := c.Fetch(ctx)
	now = c.now()
	if err == nil {
		state.Snapshot = &snap
		state.Problem, state.ProblemKind = "", ""
		state.Pacer.Finish(Success, now)
	} else {
		state.ProblemKind = kindOf(err)
		if state.ProblemKind == "rate-limited" {
			state.Pacer.Finish(RateLimited, now)
		} else {
			state.Pacer.Finish(Failed, now)
		}
		state.Problem = Describe(err, state, now)
	}

	if c.Pending != nil {
		_ = writeFile(pendingPath, c.Pending, 0o600)
	} else {
		_ = os.Remove(pendingPath)
	}
	state.SaveWarning = c.Pending != nil
	b, _ := json.Marshal(state)
	if err := writeFile(filepath.Join(dir, "usage.json"), b, 0o600); err != nil {
		return state, err
	}
	return state, nil
}

func kindOf(err error) string {
	var h HTTPError
	var r RenewalFailed
	switch {
	case errors.Is(err, ErrNoLogin):
		return "no-login"
	case errors.Is(err, ErrLoginExpired):
		return "login-expired"
	case errors.Is(err, ErrOffline):
		return "offline"
	case errors.As(err, &h) && h.Code == 429:
		return "rate-limited"
	case errors.As(err, &r):
		return "renewal-failed"
	}
	return "error"
}

// Describe turns a fetch error into a sentence for the user.
func Describe(err error, s State, now time.Time) string {
	var h HTTPError
	var r RenewalFailed
	switch {
	case errors.Is(err, ErrNoLogin):
		return "No Claude Code login found. Run claude and log in."
	case errors.Is(err, ErrLoginExpired):
		return "Your Claude Code login has expired. Run claude to renew it, or turn on renewal: clauntrol config renew on"
	case errors.Is(err, ErrOffline):
		return "Offline. Will try again."
	case errors.As(err, &h) && h.Code == 429:
		wait := int(s.Pacer.HeldUntil.Sub(now).Minutes() + 0.999)
		if wait < 1 {
			wait = 1
		}
		msg := "Anthropic is limiting how often usage can be checked."
		if s.Snapshot != nil {
			msg += " Showing the last known numbers."
		}
		return msg + " Trying again in " + itoa(wait) + " min."
	case errors.As(err, &r):
		return "Couldn't renew the login (" + itoa(r.Code) + "). Run claude to log in again."
	case errors.As(err, &h):
		return "Anthropic returned an error (" + itoa(h.Code) + "). Will try again."
	}
	return "Couldn't load limits."
}

func itoa(n int) string {
	b, _ := json.Marshal(n)
	return string(b)
}

func writeFile(path string, data []byte, mode os.FileMode) error {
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
