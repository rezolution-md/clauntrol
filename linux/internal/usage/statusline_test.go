package usage

import (
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
	"time"
)

var t0 = time.Unix(1_800_000_000, 0)

const input = `{"session_id":"s","rate_limits":{"five_hour":{"used_percentage":39,"resets_at":1800003600},
 "seven_day":{"used_percentage":60.5,"resets_at":1800300000}}}`

func TestRecordAndRead(t *testing.T) {
	file := filepath.Join(t.TempDir(), "clauntrol", "limits.json")
	if !Record([]byte(input), t0, file) {
		t.Fatal("not recorded")
	}
	s := Read(file, t0)
	if s == nil || len(s.Windows) != 2 || s.Windows[0].Label != "5-hour" || s.Windows[1].Label != "Weekly" ||
		s.Windows[0].Percent != 39 || s.Windows[1].Percent != 60.5 || s.Headline().ID != "five_hour" || !s.FetchedAt.Equal(t0) {
		t.Fatalf("%+v", s)
	}
	if s.Windows[0].ResetsAt.Unix() != 1_800_003_600 {
		t.Fatal("reset time")
	}
}

func TestInputWithoutLimitsKeepsSaved(t *testing.T) {
	file := filepath.Join(t.TempDir(), "limits.json")
	Record([]byte(input), t0, file)
	if Record([]byte(`{"session_id":"s"}`), t0, file) || Record([]byte("nope"), t0, file) {
		t.Fatal("should not record")
	}
	if s := Read(file, t0); s == nil || len(s.Windows) != 2 {
		t.Fatalf("%+v", s)
	}
}

func TestWindowsPastResetDropped(t *testing.T) {
	file := filepath.Join(t.TempDir(), "limits.json")
	Record([]byte(input), t0, file)
	if s := Read(file, time.Unix(1_800_003_600, 0)); s == nil || len(s.Windows) != 1 || s.Windows[0].ID != "seven_day" {
		t.Fatalf("%+v", s)
	}
	if Read(file, time.Unix(1_900_000_000, 0)) != nil || Read(file+".missing", t0) != nil {
		t.Fatal("expected nil")
	}
}

func readJSON(t *testing.T, path string) map[string]any {
	t.Helper()
	b, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	var m map[string]any
	if err := json.Unmarshal(b, &m); err != nil {
		t.Fatal(err)
	}
	return m
}

func TestConnectKeepsOtherSettingsAndPreviousStatusLine(t *testing.T) {
	dir := t.TempDir()
	s := ClaudeSettings{SettingsFile: filepath.Join(dir, "settings.json"), PreviousFile: filepath.Join(dir, "c", "prev.json")}
	orig := `{"model":"opus","statusLine":{"type":"command","command":"~/bin/my-line.sh","padding":1},"hooks":{"x":[1]}}`
	if err := os.WriteFile(s.SettingsFile, []byte(orig), 0o600); err != nil {
		t.Fatal(err)
	}
	if s.IsConnected() {
		t.Fatal("connected too early")
	}
	if err := s.Connect("/home/x/.local/bin/clauntrol"); err != nil {
		t.Fatal(err)
	}
	m := readJSON(t, s.SettingsFile)
	line := m["statusLine"].(map[string]any)
	if line["command"] != `"/home/x/.local/bin/clauntrol" statusline` || line["padding"] != 1.0 || m["model"] != "opus" || m["hooks"] == nil {
		t.Fatalf("%v", m)
	}
	if !s.IsConnected() || s.PreviousCommand() != "~/bin/my-line.sh" {
		t.Fatal("state after connect")
	}
	if info, _ := os.Stat(s.SettingsFile); info.Mode().Perm() != 0o600 {
		t.Errorf("mode changed to %v", info.Mode())
	}
	if _, err := os.Stat(s.SettingsFile + ".before-clauntrol"); err != nil {
		t.Error("no backup")
	}
	// Connecting again doesn't record Clauntrol as the previous one.
	_ = s.Connect("/home/x/.local/bin/clauntrol")
	if s.PreviousCommand() != "~/bin/my-line.sh" {
		t.Fatal("previous overwritten")
	}
	if err := s.Disconnect(); err != nil {
		t.Fatal(err)
	}
	m = readJSON(t, s.SettingsFile)
	if m["statusLine"].(map[string]any)["command"] != "~/bin/my-line.sh" || s.IsConnected() || s.PreviousCommand() != "" {
		t.Fatalf("after disconnect %v", m)
	}
}

func TestConnectWithoutSettingsAndUnreadableSettings(t *testing.T) {
	dir := t.TempDir()
	s := ClaudeSettings{SettingsFile: filepath.Join(dir, "settings.json"), PreviousFile: filepath.Join(dir, "prev.json")}
	if err := s.Connect("/x/clauntrol"); err != nil || !s.IsConnected() {
		t.Fatal(err)
	}
	_ = s.Disconnect()
	if _, ok := readJSON(t, s.SettingsFile)["statusLine"]; ok {
		t.Fatal("statusLine left behind")
	}
	if err := os.WriteFile(s.SettingsFile, []byte("{ broken"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := s.Connect("/x/clauntrol"); err != ErrUnreadableSettings {
		t.Fatalf("err %v", err)
	}
	if b, _ := os.ReadFile(s.SettingsFile); string(b) != "{ broken" {
		t.Fatal("broken settings were overwritten")
	}
}

func TestLoadExplainsMissingNumbers(t *testing.T) {
	t.Setenv("HOME", t.TempDir())
	dir := t.TempDir()
	s := ClaudeSettings{SettingsFile: filepath.Join(dir, "settings.json"), PreviousFile: filepath.Join(dir, "prev.json")}
	if st := Load(s, t0); st.Connected || st.Snapshot != nil || st.Problem == "" {
		t.Fatalf("%+v", st)
	}
	_ = s.Connect("/x/clauntrol")
	st := Load(s, t0)
	if !st.Connected || st.Problem == "" {
		t.Fatalf("%+v", st)
	}
	Record([]byte(input), t0, LimitsFile())
	if st := Load(s, t0); st.Snapshot == nil || st.Problem != "" {
		t.Fatalf("%+v", st)
	}
}

func TestResetTextAndLevels(t *testing.T) {
	at := func(d time.Duration) *time.Time { x := t0.Add(d); return &x }
	for want, in := range map[string]*time.Time{"": nil, "now": at(-time.Second), "27m": at(27 * time.Minute), "1h 27m": at(87 * time.Minute), "2d 14h": at(62 * time.Hour)} {
		if got := ResetText(in, t0); got != want {
			t.Errorf("want %q got %q", want, got)
		}
	}
	if !reflect.DeepEqual([]Level{LevelFor(79.9), LevelFor(80), LevelFor(95)}, []Level{Normal, Warn, Critical}) {
		t.Error("levels")
	}
}
