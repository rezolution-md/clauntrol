package sessions

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

type sandbox struct {
	t       *testing.T
	config  string
	desktop string
	dead    map[int]bool
	jobs    map[int]int
}

func newSandbox(t *testing.T) *sandbox {
	root := t.TempDir()
	s := &sandbox{t: t, config: filepath.Join(root, "claude"), desktop: filepath.Join(root, "desktop"),
		dead: map[int]bool{}, jobs: map[int]int{}}
	must(t, os.MkdirAll(filepath.Join(s.config, "sessions"), 0o755))
	must(t, os.MkdirAll(filepath.Join(s.desktop, "a", "b"), 0o755))
	return s
}

func must(t *testing.T, err error) {
	t.Helper()
	if err != nil {
		t.Fatal(err)
	}
}

func writeJSON(t *testing.T, path string, v any) {
	t.Helper()
	b, _ := json.Marshal(v)
	must(t, os.WriteFile(path, b, 0o644))
}

func (s *sandbox) live(pid int, extra map[string]any) {
	d := map[string]any{"pid": pid, "sessionId": fmt.Sprintf("sess-%d", pid), "cwd": fmt.Sprintf("/home/x/proj%d", pid),
		"status": "idle", "name": fmt.Sprintf("name%d", pid), "updatedAt": 1_000_000 + pid, "entrypoint": "cli"}
	for k, v := range extra {
		d[k] = v
	}
	writeJSON(s.t, filepath.Join(s.config, "sessions", fmt.Sprintf("%d.json", pid)), d)
}

func (s *sandbox) desktopRecord(id string, extra map[string]any) {
	d := map[string]any{"sessionId": id, "title": "Title " + id, "cwd": "/home/x/work", "isArchived": false,
		"lastFocusedAt": 2000, "lastTurnEdgeAt": 1000, "lastActivityAt": 1000}
	for k, v := range extra {
		d[k] = v
	}
	writeJSON(s.t, filepath.Join(s.desktop, "a", "b", id+".json"), d)
}

// transcript writes a transcript for session pid in the folder Claude Code would use.
func (s *sandbox) transcript(pid int, lines ...map[string]any) {
	dir := filepath.Join(s.config, "projects", ProjectDirName(fmt.Sprintf("/home/x/proj%d", pid)))
	must(s.t, os.MkdirAll(dir, 0o755))
	var b strings.Builder
	for _, l := range lines {
		j, _ := json.Marshal(l)
		b.Write(j)
		b.WriteString("\n")
	}
	must(s.t, os.WriteFile(filepath.Join(dir, fmt.Sprintf("sess-%d.jsonl", pid)), []byte(b.String()), 0o644))
}

func assistant(text string, at string) map[string]any {
	return map[string]any{"type": "assistant", "timestamp": at,
		"message": map[string]any{"content": []any{map[string]any{"type": "text", "text": text}}}}
}

func userPrompt(text string) map[string]any {
	return map[string]any{"type": "user", "message": map[string]any{"content": text}}
}

func toolResult() map[string]any {
	return map[string]any{"type": "user", "message": map[string]any{"content": []any{map[string]any{"type": "tool_result"}}}}
}

func (s *sandbox) load() []Row {
	r := &Reader{ConfigDir: s.config, DesktopDir: s.desktop,
		Alive: func(pid int) bool { return !s.dead[pid] }, Jobs: func() map[int]int { return s.jobs }}
	rows, err := r.Load()
	must(s.t, err)
	return rows
}

func byID(rows []Row) map[string]Row {
	m := map[string]Row{}
	for _, r := range rows {
		m[r.ID] = r
	}
	return m
}

var blocked = map[string]any{"status_category": "blocked", "status_detail": "detail", "needs_action": "Ship it?"}

func TestBusyWins(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"status": "busy", "hostSessionId": "local_a", "entrypoint": "claude-desktop"})
	s.desktopRecord("local_a", map[string]any{"postTurnSummary": blocked})
	rows := s.load()
	if len(rows) != 1 || rows[0].Group != Working || rows[0].Detail != "" {
		t.Fatalf("got %+v", rows)
	}
}

func TestDesktopBlockedIsNeedsYou(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"hostSessionId": "local_a"})
	s.desktopRecord("local_a", map[string]any{"postTurnSummary": blocked})
	r := s.load()[0]
	if r.Group != NeedsYou || r.Detail != "Ship it?" || r.Title != "Title local_a" || r.Folder != "work" || r.DesktopID != "local_a" {
		t.Fatalf("got %+v", r)
	}
}

func TestStaleDesktopSummaryIgnoredButWrapUpQuestionCounts(t *testing.T) {
	s := newSandbox(t)
	old := map[string]any{"status_category": "blocked", "needs_action": "old?", "summarizes_uuid": "old"}
	s.live(1, map[string]any{"hostSessionId": "local_a"})
	s.desktopRecord("local_a", map[string]any{"postTurnSummary": old, "lastAssistantUuid": "new"})
	s.live(2, map[string]any{"hostSessionId": "local_b"})
	s.desktopRecord("local_b", map[string]any{"postTurnSummary": old, "lastAssistantUuid": "new",
		"turnWrapUp": map[string]any{"needsUser": "Go ahead?"}})
	rows := byID(s.load())
	if rows["local_a"].Group != Idle {
		t.Errorf("a: %+v", rows["local_a"])
	}
	if rows["local_b"].Group != NeedsYou || rows["local_b"].Detail != "Go ahead?" {
		t.Errorf("b: %+v", rows["local_b"])
	}
}

func TestUnseenOnlyForDesktop(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"hostSessionId": "local_a"})
	s.desktopRecord("local_a", map[string]any{"lastFocusedAt": 1000, "lastTurnEdgeAt": 5000,
		"postTurnSummary": map[string]any{"status_category": "completed", "status_detail": "all done"}})
	s.live(2, nil)
	s.transcript(2, userPrompt("go"), assistant("All done.", "2026-01-01T10:00:00Z"))
	rows := byID(s.load())
	if r := rows["local_a"]; r.Group != Unseen || r.Detail != "all done" {
		t.Errorf("desktop: %+v", r)
	}
	if r := rows["sess-2"]; r.Group != Idle || r.Detail != "All done." {
		t.Errorf("terminal: %+v", r)
	}
}

func TestTranscriptQuestionIsNeedsYou(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	s.transcript(1, userPrompt("fix it"), assistant("thinking", "2026-01-01T10:00:00Z"), toolResult(),
		assistant("I found two causes.\n\n**Should I fix both, or only the first?**", "2026-01-01T10:05:00Z"))
	r := s.load()[0]
	if r.Group != NeedsYou || r.Detail != "Should I fix both, or only the first?" {
		t.Fatalf("got %+v", r)
	}
	if !r.LastActivity.Equal(time.Date(2026, 1, 1, 10, 5, 0, 0, time.UTC)) {
		t.Errorf("last activity %v", r.LastActivity)
	}
}

func TestQuestionAnsweredByNewPromptIsNotNeedsYou(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	s.transcript(1, assistant("Go ahead?", "2026-01-01T10:00:00Z"),
		map[string]any{"type": "user", "message": map[string]any{"content": []any{map[string]any{"type": "text", "text": "yes"}}}})
	if r := s.load()[0]; r.Group != Idle || r.Detail != "" {
		t.Fatalf("got %+v", r)
	}
}

func TestMetaUserEntryDoesNotEndTheTurn(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	s.transcript(1, assistant("Go ahead?", "2026-01-01T10:00:00Z"),
		map[string]any{"type": "user", "isMeta": true, "message": map[string]any{"content": "note"}})
	if r := s.load()[0]; r.Group != NeedsYou {
		t.Fatalf("got %+v", r)
	}
}

func TestMissingTranscriptIsIdle(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	if r := s.load()[0]; r.Group != Idle || r.Detail != "" || r.Title != "name1" {
		t.Fatalf("got %+v", r)
	}
}

func TestTranscriptFoundByScan(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"cwd": "/home/x/weird ünïcode dir"})
	dir := filepath.Join(s.config, "projects", "some-other-encoding")
	must(t, os.MkdirAll(dir, 0o755))
	b, _ := json.Marshal(assistant("Which one?", "2026-01-01T10:00:00Z"))
	must(t, os.WriteFile(filepath.Join(dir, "sess-1.jsonl"), b, 0o644))
	if r := s.load()[0]; r.Group != NeedsYou {
		t.Fatalf("got %+v", r)
	}
}

func TestDeadPidDropped(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	s.live(2, nil)
	s.dead[2] = true
	rows := s.load()
	if len(rows) != 1 || rows[0].ID != "sess-1" {
		t.Fatalf("got %+v", rows)
	}
}

func TestMalformedSkipped(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	must(t, os.WriteFile(filepath.Join(s.config, "sessions", "2.json"), []byte(`{"pid": 2, "sess`), 0o644))
	s.live(3, map[string]any{"hostSessionId": "local_c"})
	must(t, os.WriteFile(filepath.Join(s.desktop, "a", "b", "local_c.json"), []byte("nope"), 0o644))
	rows := byID(s.load())
	if len(rows) != 2 || rows["local_c"].Title != "name3" {
		t.Fatalf("got %+v", rows)
	}
}

func TestArchivedDropped(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"hostSessionId": "local_a"})
	s.desktopRecord("local_a", map[string]any{"isArchived": true})
	if rows := s.load(); len(rows) != 0 {
		t.Fatalf("got %+v", rows)
	}
}

func TestBackgroundFromJobs(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	s.transcript(1, assistant("Download is 25% done.", "2026-01-01T10:00:00Z"))
	s.jobs[1] = 2
	r := s.load()[0]
	if r.Group != Background || r.BackgroundJobs != 2 || r.Detail != "Download is 25% done." {
		t.Fatalf("got %+v", r)
	}
}

func TestQuestionBeatsBackgroundButKeepsCount(t *testing.T) {
	s := newSandbox(t)
	s.live(1, nil)
	s.transcript(1, assistant("Keep going?", "2026-01-01T10:00:00Z"))
	s.live(2, map[string]any{"status": "busy"})
	s.jobs[1], s.jobs[2] = 1, 1
	rows := byID(s.load())
	if r := rows["sess-1"]; r.Group != NeedsYou || r.BackgroundJobs != 1 {
		t.Errorf("1: %+v", r)
	}
	if r := rows["sess-2"]; r.Group != Working || r.BackgroundJobs != 0 {
		t.Errorf("2: %+v", r)
	}
}

func TestSortOrder(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"updatedAt": 10})
	s.live(2, map[string]any{"updatedAt": 99})
	s.live(3, map[string]any{"status": "busy"})
	s.live(4, nil)
	s.transcript(4, assistant("OK?", "2026-01-01T10:00:00Z"))
	s.live(5, nil)
	s.jobs[5] = 1
	var ids []string
	for _, r := range s.load() {
		ids = append(ids, r.ID)
	}
	if got := strings.Join(ids, ","); got != "sess-3,sess-5,sess-4,sess-2,sess-1" {
		t.Fatalf("order %s", got)
	}
}

func TestEntrypointAndTmuxCarried(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"entrypoint": "claude-vscode", "tmux": "s:@0.%3"})
	r := s.load()[0]
	if r.Entrypoint != "claude-vscode" || r.Tmux != "s:@0.%3" || r.SessionID != "sess-1" {
		t.Fatalf("got %+v", r)
	}
}

func TestMissingSessionsFolderIsEmptyNotError(t *testing.T) {
	r := &Reader{ConfigDir: filepath.Join(t.TempDir(), "nothing")}
	rows, err := r.Load()
	if err != nil || len(rows) != 0 {
		t.Fatalf("rows %v err %v", rows, err)
	}
}

func TestQuestionLine(t *testing.T) {
	cases := []struct {
		in   string
		want string
		ok   bool
	}{
		{"Done.\n\nShould I push?", "Should I push?", true},
		{"**Go ahead with A?**", "Go ahead with A?", true},
		{"Want the `fast` path?\n\n", "Want the fast path?", true},
		{"He asked \"why?\"", "He asked \"why?\"", true},
		{"(Ready to merge?)", "(Ready to merge?)", true},
		{"Is it ok? Yes, it is.", "", false},
		{"The next step is the check. It takes a minute. Should I run it now, or hold off?", "Should I run it now, or hold off?", true},
		{"Two options: keep it, or drop it?", "Two options: keep it, or drop it?", true},
		{"Version 2.1 is out. Upgrade?", "Upgrade?", true},
		{"All set.", "", false},
		{"", "", false},
	}
	for _, c := range cases {
		got, ok := QuestionLine(c.in)
		if ok != c.ok || got != c.want {
			t.Errorf("QuestionLine(%q) = %q, %v; want %q, %v", c.in, got, ok, c.want, c.ok)
		}
	}
}

func TestFirstLine(t *testing.T) {
	if got := FirstLine("\n## Summary\n- one"); got != "Summary" {
		t.Errorf("got %q", got)
	}
}

func TestProjectDirName(t *testing.T) {
	if got := ProjectDirName("/Users/x/news2music/.claude/worktrees/a_b"); got != "-Users-x-news2music--claude-worktrees-a-b" {
		t.Errorf("got %q", got)
	}
}

func TestParseJobs(t *testing.T) {
	root := t.TempDir()
	proc := func(pid, ppid int, comm, cmd string) {
		d := filepath.Join(root, fmt.Sprint(pid))
		must(t, os.MkdirAll(d, 0o755))
		must(t, os.WriteFile(filepath.Join(d, "stat"), []byte(fmt.Sprintf("%d (%s) S %d 1 1 0", pid, comm, ppid)), 0o644))
		must(t, os.WriteFile(filepath.Join(d, "cmdline"), []byte(strings.ReplaceAll(cmd, " ", "\x00")), 0o644))
	}
	proc(10, 501, "zsh", "/bin/zsh -c source /home/x/.claude/shell-snapshots/snapshot-zsh-1.sh && sleep 9")
	proc(11, 777, "weird) name (x", "/bin/bash -c source /home/x/.claude/shell-snapshots/s.sh && make")
	proc(12, 777, "bash", "/bin/bash -c source /home/x/.claude/shell-snapshots/s.sh && make test")
	proc(13, 501, "node", "node server.js")
	must(t, os.MkdirAll(filepath.Join(root, "self"), 0o755))
	got := ParseJobs(root)
	if len(got) != 2 || got[501] != 1 || got[777] != 2 {
		t.Fatalf("got %v", got)
	}
}
