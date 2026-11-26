// Package login reads and writes the Claude Code login file.
package login

import (
	"bytes"
	"errors"
	"os"
	"path/filepath"
)

// FileStore is Claude Code's credentials file, ~/.claude/.credentials.json on Linux.
type FileStore struct{ Path string }

// Default is the credentials file in the given Claude Code config folder.
func Default(configDir string) FileStore {
	return FileStore{Path: filepath.Join(configDir, ".credentials.json")}
}

func (f FileStore) Read() ([]byte, error) { return os.ReadFile(f.Path) }

// Write replaces the file atomically with mode 0600 and checks the result by reading it back.
func (f FileStore) Write(data []byte) error {
	tmp, err := os.CreateTemp(filepath.Dir(f.Path), ".credentials-*.tmp")
	if err != nil {
		return err
	}
	defer os.Remove(tmp.Name())
	if err := tmp.Chmod(0o600); err != nil {
		tmp.Close()
		return err
	}
	if _, err := tmp.Write(data); err != nil {
		tmp.Close()
		return err
	}
	if err := tmp.Sync(); err != nil {
		tmp.Close()
		return err
	}
	if err := tmp.Close(); err != nil {
		return err
	}
	if err := os.Rename(tmp.Name(), f.Path); err != nil {
		return err
	}
	back, err := os.ReadFile(f.Path)
	if err != nil {
		return err
	}
	if !bytes.Equal(back, data) {
		return errors.New("credentials file did not read back as written")
	}
	return nil
}
