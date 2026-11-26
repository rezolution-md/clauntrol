package sessions

import (
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
	"time"
)

func f(v float64) *float64 { return &v }

func TestETARateFromReportedProgress(t *testing.T) {
	// 250 of 1000 in 100 s → 300 s left.
	e := Estimate(ETATask{Label: "Import", StartedAt: t0, Done: f(250), Total: f(1000)}, t0.Add(100*time.Second), nil, nil)
	if e.State != "at" || !e.FinishesAt.Equal(t0.Add(400*time.Second)) || e.Fraction != 0.25 {
		t.Fatalf("%+v", e)
	}
}

func TestETAWatchedOutputWins(t *testing.T) {
	tail := func(string) (string, bool) { return "row 10/200\nrow 50/200\nrow 100/200", true }
	e := Estimate(ETATask{StartedAt: t0, Done: f(10), Total: f(200), WatchFile: "/x"}, t0.Add(60*time.Second), nil, tail)
	if !e.FinishesAt.Equal(t0.Add(120*time.Second)) || e.Fraction != 0.5 {
		t.Fatalf("%+v", e)
	}
}

func TestETACustomPatternKeepsTotal(t *testing.T) {
	tail := func(string) (string, bool) { return "imported 1,000\nimported 500", true }
	e := Estimate(ETATask{StartedAt: t0, Total: f(1000), WatchFile: "/x", WatchPattern: `imported (\d+)`}, t0.Add(10*time.Second), nil, tail)
	if !e.FinishesAt.Equal(t0.Add(20 * time.Second)) {
		t.Fatalf("%+v", e)
	}
}

func TestETAFallbacks(t *testing.T) {
	if e := Estimate(ETATask{ETAAt: t0.Add(90 * time.Second)}, t0, nil, nil); !e.FinishesAt.Equal(t0.Add(90*time.Second)) || e.Fraction != -1 {
		t.Errorf("reported finish: %+v", e)
	}
	if e := Estimate(ETATask{ETAAt: t0, PID: 42}, t0, func(int) bool { return false }, nil); e.State != "finished" {
		t.Errorf("exited: %+v", e)
	}
	if e := Estimate(ETATask{}, t0, nil, nil); e.State != "unknown" {
		t.Errorf("nothing: %+v", e)
	}
}

func TestETADescribe(t *testing.T) {
	at := func(d time.Duration) ETA { return ETA{State: "at", FinishesAt: t0.Add(d)} }
	cases := map[string]ETA{"~4 min": at(240 * time.Second), "~1 h 20 min": at(80 * time.Minute), "~2 h": at(120 * time.Minute),
		"any moment": at(20 * time.Second), "overdue 3 min": at(-180 * time.Second), "done": {State: "finished"}, "no estimate": {State: "unknown"}}
	for want, e := range cases {
		if got := e.Describe(t0); got != want {
			t.Errorf("want %q got %q", want, got)
		}
	}
	if got := (ETA{Label: "Build", State: "at", FinishesAt: t0.Add(4 * time.Minute), Fraction: 0.42}).Line(t0); got != "⏱ ~4 min · Build (42%)" {
		t.Errorf("line %q", got)
	}
}

func TestETAFileAndStaleTasks(t *testing.T) {
	dir := t.TempDir()
	body := map[string]any{"version": 1, "updatedAt": t0.UnixMilli(), "tasks": []any{
		map[string]any{"label": "Build", "etaAt": t0.Add(time.Minute).UnixMilli()},
		map[string]any{"label": "Watched", "watch": map[string]any{"file": "/tmp/x.log"}},
		map[string]any{"label": ""},
	}}
	b, _ := json.Marshal(body)
	must(t, os.WriteFile(filepath.Join(dir, "s1.json"), b, 0o644))
	labels := func(ts []ETATask) []string {
		var out []string
		for _, x := range ts {
			out = append(out, x.Label)
		}
		return out
	}
	if got := labels(ETATasks(dir, "s1", t0)); !reflect.DeepEqual(got, []string{"Build", "Watched"}) {
		t.Errorf("fresh: %v", got)
	}
	if got := labels(ETATasks(dir, "s1", t0.Add(7*time.Hour))); !reflect.DeepEqual(got, []string{"Watched"}) {
		t.Errorf("stale: %v", got)
	}
	if ETATasks(dir, "missing", t0) != nil {
		t.Error("missing file")
	}
}

func TestSessionRowsCarryETAs(t *testing.T) {
	s := newSandbox(t)
	s.live(1, map[string]any{"status": "busy"})
	etaDir := filepath.Join(s.config, "eta")
	must(t, os.MkdirAll(etaDir, 0o755))
	b, _ := json.Marshal(map[string]any{"updatedAt": time.Now().UnixMilli(),
		"tasks": []any{map[string]any{"label": "Tests", "etaAt": time.Now().Add(5 * time.Minute).UnixMilli()}}})
	must(t, os.WriteFile(filepath.Join(etaDir, "sess-1.json"), b, 0o644))
	r := &Reader{ConfigDir: s.config, ETADir: etaDir, Alive: func(int) bool { return true }, Jobs: func() map[int]int { return nil }}
	rows, _ := r.Load()
	if len(rows) != 1 || len(rows[0].ETAs) != 1 || rows[0].ETAs[0].Label != "Tests" {
		t.Fatalf("%+v", rows)
	}
	// Snoozing keeps them.
	rows[0].Group = NeedsYou
	out, _ := ApplySnoozes(rows, map[string]Snooze{rows[0].ID: {Until: time.Now().Add(time.Hour), Question: rows[0].Detail}}, time.Now())
	if out[0].Group != Snoozed || len(out[0].ETAs) != 1 {
		t.Fatalf("%+v", out[0])
	}
}
