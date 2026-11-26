package output

import (
	"encoding/json"
	"reflect"
	"strings"
	"testing"
	"time"

	"github.com/rezolution-md/clauntrol/linux/internal/sessions"
	"github.com/rezolution-md/clauntrol/linux/internal/usage"
)

var now = time.Unix(1_800_000_000, 0)

func state(pct float64, age time.Duration) usage.State {
	reset := now.Add(101 * time.Minute)
	return usage.State{Snapshot: &usage.Snapshot{FetchedAt: now.Add(-age), Windows: []usage.Window{
		{ID: "five_hour", Label: "5-hour", Percent: pct, ResetsAt: &reset},
		{ID: "seven_day", Label: "Weekly", Percent: 41},
	}}}
}

var rows = []sessions.Row{
	{ID: "1", Title: "Refactor", Folder: "api", Group: sessions.Working},
	{ID: "2", Title: "Blog", Folder: "blog", Group: sessions.Background, BackgroundJobs: 1, Detail: "building", LastActivity: now.Add(-6 * time.Minute)},
	{ID: "3", Title: "Flaky test", Folder: "web", Group: sessions.NeedsYou, Detail: "Remove the retry?", BackgroundJobs: 1},
	{ID: "4", Title: "Report", Folder: "rep", Group: sessions.NeedsYou, Detail: "Send it?"},
	{ID: "5", Title: "Deps", Folder: "api", Group: sessions.Idle},
}

func TestTitle(t *testing.T) {
	if got := Title(rows, state(63.6, 0)); got != "64% ▶3 ?2" {
		t.Errorf("got %q", got)
	}
	if got := Title(nil, usage.State{}); got != "–" {
		t.Errorf("got %q", got)
	}
}

func TestClasses(t *testing.T) {
	cases := []struct {
		st   usage.State
		rows []sessions.Row
		want []string
	}{
		{state(50, 0), nil, []string{"normal"}},
		{state(80, 0), nil, []string{"warn"}},
		{state(95, 0), rows, []string{"critical", "needs-you"}},
		{state(10, 16 * time.Minute), nil, []string{"normal", "stale"}},
		{usage.State{}, nil, []string{"error"}},
	}
	for _, c := range cases {
		if got := Classes(c.rows, c.st, now); !reflect.DeepEqual(got, c.want) {
			t.Errorf("got %v want %v", got, c.want)
		}
	}
}

func TestWaybar(t *testing.T) {
	var out map[string]any
	if err := json.Unmarshal(Waybar(rows, state(64, 0), nil, now), &out); err != nil {
		t.Fatal(err)
	}
	if out["text"] != "64% ▶3 <span color='#D97757'>?2</span>" || out["percentage"] != 64.0 || !strings.Contains(out["tooltip"].(string), "Remove the retry?") {
		t.Errorf("got %v", out)
	}
	var none map[string]any
	_ = json.Unmarshal(Waybar(nil, usage.State{Problem: "No Claude Code login found."}, nil, now), &none)
	if none["text"] != "–" || !strings.Contains(none["tooltip"].(string), "No Claude Code login") {
		t.Errorf("got %v", none)
	}
}

func TestTextListsGroupsInOrder(t *testing.T) {
	got := Text(rows, state(64, 0), nil, now)
	order := []string{"5-hour", "resets in 1h 41m", "WORKING NOW (1)", "RUNNING IN BACKGROUND (1)", "NEEDS YOU (2)", "IDLE (1)"}
	pos := -1
	for _, want := range order {
		i := strings.Index(got, want)
		if i <= pos {
			t.Fatalf("%q missing or out of order in:\n%s", want, got)
		}
		pos = i
	}
	if !strings.Contains(got, "↻ 1 command running") || !strings.Contains(got, "6m ago") {
		t.Errorf("details missing:\n%s", got)
	}
}

func TestTextEmptyAndErrors(t *testing.T) {
	got := Text(nil, usage.State{Problem: "Offline. Will try again.", SaveWarning: true}, nil, now)
	for _, want := range []string{"! Offline", "! A renewed login", "No open Claude Code sessions."} {
		if !strings.Contains(got, want) {
			t.Errorf("missing %q in %s", want, got)
		}
	}
}

func TestTruncate(t *testing.T) {
	if Truncate("héllo wörld", 6) != "héllo…" || Truncate("short", 10) != "short" {
		t.Error(Truncate("héllo wörld", 6))
	}
}

func TestTextShowsSnoozedWithWakeTimeAndCountExcludesIt(t *testing.T) {
	until := now.Add(3 * time.Hour)
	rs := append(append([]sessions.Row{}, rows...),
		sessions.Row{ID: "6", SessionID: "abcdef123456", Title: "Pricing", Folder: "mk", Group: sessions.Snoozed, SnoozedUntil: until, Detail: "Shorter headline?"})
	if got := Title(rs, state(64, 0)); got != "64% ▶3 ?2" {
		t.Errorf("title %q", got)
	}
	text := Text(rs, state(64, 0), nil, now)
	if !strings.Contains(text, "SNOOZED (1)") || !strings.Contains(text, "[abcdef12]  until "+until.Local().Format("15:04")) {
		t.Errorf("text:\n%s", text)
	}
	if strings.Index(text, "SNOOZED") < strings.Index(text, "IDLE") {
		t.Error("snoozed should be last")
	}
}
