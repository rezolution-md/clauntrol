package sessions

import (
	"bytes"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

// ParseJobs counts, per parent process, the shell commands Claude Code started. Claude Code
// runs every command through a shell that first sources a file in .claude/shell-snapshots/,
// which is what marks a process as one of its commands. procRoot is normally "/proc".
func ParseJobs(procRoot string) map[int]int {
	jobs := map[int]int{}
	entries, err := os.ReadDir(procRoot)
	if err != nil {
		return jobs
	}
	for _, e := range entries {
		if _, err := strconv.Atoi(e.Name()); err != nil {
			continue
		}
		cmdline, err := os.ReadFile(filepath.Join(procRoot, e.Name(), "cmdline"))
		if err != nil || !bytes.Contains(cmdline, []byte("/.claude/shell-snapshots/")) {
			continue
		}
		if ppid, ok := parentPID(filepath.Join(procRoot, e.Name(), "stat")); ok {
			jobs[ppid]++
		}
	}
	return jobs
}

// parentPID reads field 4 of /proc/<pid>/stat. Field 2 is the command name in parentheses
// and may itself contain spaces or parentheses, so parsing starts after the last ")".
func parentPID(statPath string) (int, bool) {
	b, err := os.ReadFile(statPath)
	if err != nil {
		return 0, false
	}
	s := string(b)
	i := strings.LastIndexByte(s, ')')
	if i < 0 {
		return 0, false
	}
	fields := strings.Fields(s[i+1:])
	if len(fields) < 2 {
		return 0, false
	}
	ppid, err := strconv.Atoi(fields[1])
	return ppid, err == nil
}
