// Package config holds Clauntrol's own settings.
package config

import (
	"encoding/json"
	"os"
	"path/filepath"
)

type Config struct {
	// RenewLogin lets Clauntrol renew an expired Claude Code login and save it back.
	RenewLogin bool `json:"renewLogin"`
	// DesktopSessionsDir overrides where the Claude desktop app keeps its session files.
	DesktopSessionsDir string `json:"desktopSessionsDir,omitempty"`
}

// Path is $XDG_CONFIG_HOME/clauntrol/config.json, else ~/.config/clauntrol/config.json.
func Path() string {
	base := os.Getenv("XDG_CONFIG_HOME")
	if base == "" {
		home, _ := os.UserHomeDir()
		base = filepath.Join(home, ".config")
	}
	return filepath.Join(base, "clauntrol", "config.json")
}

// Load returns the settings; a missing or unreadable file gives the defaults.
func Load() Config {
	var c Config
	if b, err := os.ReadFile(Path()); err == nil {
		_ = json.Unmarshal(b, &c)
	}
	return c
}

func (c Config) Save() error {
	p := Path()
	if err := os.MkdirAll(filepath.Dir(p), 0o700); err != nil {
		return err
	}
	b, _ := json.MarshalIndent(c, "", "  ")
	return os.WriteFile(p, append(b, '\n'), 0o600)
}
