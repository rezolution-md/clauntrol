//go:build linux

package sessions

import (
	"os"
	"os/exec"
	"path/filepath"
	"testing"
	"time"
)

// On a real Linux /proc: a command started the way Claude Code starts one is counted
// under the process that started it.
func TestParseJobsOnRealProc(t *testing.T) {
	snap := filepath.Join(t.TempDir(), ".claude", "shell-snapshots", "snap.sh")
	must(t, os.MkdirAll(filepath.Dir(snap), 0o755))
	must(t, os.WriteFile(snap, nil, 0o644))
	cmd := exec.Command("/bin/sh", "-c", ". "+snap+" && sleep 5")
	must(t, cmd.Start())
	defer cmd.Process.Kill()
	time.Sleep(200 * time.Millisecond)
	if got := ParseJobs("/proc")[os.Getpid()]; got != 1 {
		t.Fatalf("jobs under this process: %d", got)
	}
}
