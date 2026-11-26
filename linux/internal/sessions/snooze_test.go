package sessions

import (
	"path/filepath"
	"strings"
	"testing"
	"time"
)

var t0 = time.Unix(1_800_000_000, 0)

func waiting(id, q string) Row { return Row{ID: id, SessionID: id + "-sess", Title: "T " + id, Group: NeedsYou, Detail: q} }

func groups(rows []Row) string {
	var b []string
	for _, r := range rows {
		b = append(b, r.ID+":"+r.Group.String())
	}
	return strings.Join(b, ",")
}

func TestSnoozedLeavesNeedsYouAndGoesLast(t *testing.T) {
	rows := []Row{waiting("a", "Ship?"), waiting("b", "Push?"), {ID: "c", Group: Idle}}
	s := map[string]Snooze{"a": {Until: t0.Add(2 * time.Hour), Question: "Ship?"}}
	out, kept := ApplySnoozes(rows, s, t0)
	if got := groups(out); got != "b:needsYou,c:idle,a:snoozed" {
		t.Fatal(got)
	}
	if !out[2].SnoozedUntil.Equal(t0.Add(2*time.Hour)) || len(kept) != 1 {
		t.Fatalf("%+v %v", out[2], kept)
	}
}

func TestSnoozeEnds(t *testing.T) {
	s := map[string]Snooze{"a": {Until: t0.Add(time.Hour), Question: "Ship?"}}
	cases := map[string][]Row{
		"time up":      {waiting("a", "Ship?")},
		"new question": {waiting("a", "Also tag it?")},
		"not waiting":  {{ID: "a", Group: Working}},
	}
	for name, rows := range cases {
		now := t0
		if name == "time up" {
			now = t0.Add(time.Hour)
		}
		out, kept := ApplySnoozes(rows, s, now)
		if out[0].Group == Snoozed || len(kept) != 0 {
			t.Errorf("%s: %s %v", name, groups(out), kept)
		}
	}
}

func TestSnoozeOfClosedSessionKeptUntilExpiry(t *testing.T) {
	s := map[string]Snooze{"gone": {Until: t0.Add(time.Hour)}, "old": {Until: t0.Add(-time.Second)}}
	_, kept := ApplySnoozes(nil, s, t0)
	if _, ok := kept["gone"]; !ok || len(kept) != 1 {
		t.Fatal(kept)
	}
}

func TestSnoozeStoreRoundTrip(t *testing.T) {
	store := SnoozeStore{Path: filepath.Join(t.TempDir(), "state", "snoozes.json")}
	a := waiting("a", "Ship?")
	if err := store.SnoozeRow(a, 6, t0); err != nil {
		t.Fatal(err)
	}
	out := store.Apply([]Row{a}, t0.Add(time.Hour))
	if out[0].Group != Snoozed || !out[0].SnoozedUntil.Equal(t0.Add(6*time.Hour)) {
		t.Fatalf("%+v", out[0])
	}
	if err := store.Wake("a"); err != nil || store.Apply([]Row{a}, t0)[0].Group != NeedsYou {
		t.Fatal("wake")
	}
	// An ended snooze is removed from the file.
	_ = store.SnoozeRow(a, 2, t0)
	store.Apply([]Row{waiting("a", "Different?")}, t0)
	if len(store.Load()) != 0 {
		t.Fatal(store.Load())
	}
}

func TestFind(t *testing.T) {
	rows := []Row{
		{ID: "local_1234abcd-x", SessionID: "9f8e7d6c-1111", Title: "Fix flaky login test"},
		{ID: "s2", SessionID: "5a5a5a5a-2222", Title: "Weekly report"},
		{ID: "s3", SessionID: "77777777-3333", Title: "Weekly analytics"},
	}
	for q, want := range map[string]string{"9f8e": "Fix flaky login test", "5A5A5A5A": "Weekly report", "flaky": "Fix flaky login test", "1234ab": "Fix flaky login test"} {
		r, err := Find(rows, q)
		if err != nil || r.Title != want {
			t.Errorf("%q: %v %v", q, r.Title, err)
		}
	}
	if _, err := Find(rows, "weekly"); err == nil || !strings.Contains(err.Error(), "matches 2") {
		t.Errorf("ambiguous: %v", err)
	}
	if _, err := Find(rows, "nope"); err == nil {
		t.Error("no match")
	}
	if ShortID(rows[0]) != "9f8e7d6c" {
		t.Error(ShortID(rows[0]))
	}
}
