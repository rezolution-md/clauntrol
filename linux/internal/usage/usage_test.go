package usage

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"sync"
	"testing"
	"time"

	loginfile "github.com/rezolution-md/clauntrol/linux/internal/login"
)

var t0 = time.Unix(1_800_000_000, 0)

// ---- parsing

func labels(s Snapshot) []string {
	var out []string
	for _, w := range s.Windows {
		out = append(out, w.Label)
	}
	return out
}

func TestParseKnownWindowsInOrder(t *testing.T) {
	s, err := Parse([]byte(`{"seven_day_opus":{"utilization":20,"resets_at":"2027-01-15T10:00:00+00:00"},
	 "seven_day":{"utilization":52.5},"five_hour":{"utilization":70,"resets_at":"2027-01-15T09:27:00+00:00"}}`), t0)
	if err != nil {
		t.Fatal(err)
	}
	if got := labels(s); !reflect.DeepEqual(got, []string{"5-hour", "Weekly", "Weekly · Opus"}) {
		t.Errorf("labels %v", got)
	}
	if s.Headline().ID != "five_hour" || s.Windows[1].Percent != 52.5 || s.Extra != nil {
		t.Errorf("got %+v", s)
	}
}

func TestParseIgnoresNullsBooleansAndForeignValues(t *testing.T) {
	s, err := Parse([]byte(`{"five_hour":{"utilization":1,"resets_at":null},"seven_day_opus":null,"note":"hi",
	 "flag":true,"iguana":{"x":1},"odd":{"utilization":true}}`), t0)
	if err != nil || len(s.Windows) != 1 || s.Windows[0].ResetsAt != nil {
		t.Fatalf("got %+v %v", s, err)
	}
}

func TestParseUnknownWindowGetsReadableLabel(t *testing.T) {
	s, _ := Parse([]byte(`{"monthly_team_pool":{"utilization":5},"seven_day_oauth_apps":{"utilization":3}}`), t0)
	if got := labels(s); !reflect.DeepEqual(got, []string{"Weekly · Oauth Apps", "Monthly Team Pool"}) {
		t.Errorf("labels %v", got)
	}
}

func TestParseExtraUsageOnlyWhenEnabled(t *testing.T) {
	off, _ := Parse([]byte(`{"five_hour":{"utilization":1},"extra_usage":{"is_enabled":false,"utilization":40}}`), t0)
	on, _ := Parse([]byte(`{"five_hour":{"utilization":1},"extra_usage":{"is_enabled":true,"utilization":40}}`), t0)
	if off.Extra != nil || on.Extra == nil || on.Extra.Percent != 40 {
		t.Errorf("off %+v on %+v", off.Extra, on.Extra)
	}
}

func TestParseLimitsListWinsAndCarriesPerModelLimit(t *testing.T) {
	s, err := Parse([]byte(`{"five_hour":{"utilization":78.0},"seven_day":{"utilization":53.0},
	 "limits":[
	  {"kind":"session","percent":78,"resets_at":"2027-01-15T09:27:00.455739+00:00","scope":null},
	  {"kind":"weekly_all","percent":53,"resets_at":null,"scope":null},
	  {"kind":"weekly_scoped","percent":22,"scope":{"model":{"id":null,"display_name":"Fable"},"surface":null}},
	  {"kind":"monthly_pool","percent":4,"scope":null},
	  {"kind":"broken"}]}`), t0)
	if err != nil {
		t.Fatal(err)
	}
	if got := labels(s); !reflect.DeepEqual(got, []string{"5-hour", "Weekly", "Weekly · Fable", "Monthly Pool"}) {
		t.Errorf("labels %v", got)
	}
	if s.Windows[0].ResetsAt == nil || s.Windows[2].Percent != 22 {
		t.Errorf("got %+v", s.Windows)
	}
}

func TestParseFractionalSeconds(t *testing.T) {
	for _, stamp := range []string{"2027-01-15T09:27:00.285Z", "2027-01-15T09:27:00.285123+00:00", "2027-01-15T09:27:00Z"} {
		s, err := Parse([]byte(`{"five_hour":{"utilization":1,"resets_at":"`+stamp+`"}}`), t0)
		if err != nil || s.Windows[0].ResetsAt == nil || s.Windows[0].ResetsAt.Unix() != 1_800_005_220 {
			t.Errorf("%s: %+v %v", stamp, s.Windows, err)
		}
	}
}

func TestParseGarbage(t *testing.T) {
	for _, in := range []string{"<html>", `{"error":"nope"}`} {
		if _, err := Parse([]byte(in), t0); !errors.Is(err, ErrNotUsage) {
			t.Errorf("%s: %v", in, err)
		}
	}
}

func TestResetText(t *testing.T) {
	at := func(d time.Duration) *time.Time { x := t0.Add(d); return &x }
	cases := map[string]*time.Time{"": nil, "now": at(-5 * time.Second), "1m": at(59 * time.Second),
		"27m": at(27 * time.Minute), "1h 27m": at(87 * time.Minute), "2d 14h": at(62 * time.Hour)}
	for want, in := range cases {
		if got := ResetText(in, t0); got != want {
			t.Errorf("want %q got %q", want, got)
		}
	}
}

func TestLevels(t *testing.T) {
	if LevelFor(79.9) != Normal || LevelFor(80) != Warn || LevelFor(94.9) != Warn || LevelFor(95) != Critical {
		t.Error("thresholds")
	}
}

// ---- pacing

func TestPacer(t *testing.T) {
	var p Pacer
	if !p.Begin(t0, false) || p.Begin(t0.Add(59*time.Second), false) || !p.Begin(t0.Add(60*time.Second), false) {
		t.Fatal("min gap")
	}
	p = Pacer{}
	p.Begin(t0, false)
	p.Finish(RateLimited, t0)
	if !p.HeldUntil.Equal(t0.Add(300*time.Second)) || p.Begin(t0.Add(299*time.Second), false) {
		t.Fatal("back-off")
	}
	if p.Begin(t0.Add(5*time.Second), true) || !p.Begin(t0.Add(10*time.Second), true) {
		t.Fatal("manual skips back-off but keeps the short gap")
	}
	p.Finish(RateLimited, t0)
	if !p.HeldUntil.Equal(t0.Add(600 * time.Second)) {
		t.Fatal("doubling")
	}
	for i := 0; i < 5; i++ {
		p.Finish(RateLimited, t0)
	}
	if !p.HeldUntil.Equal(t0.Add(1800 * time.Second)) {
		t.Fatal("cap")
	}
	p.Finish(Success, t0)
	if !p.HeldUntil.IsZero() || p.Backoff != 0 {
		t.Fatal("success clears")
	}
	p.Finish(Failed, t0)
	if !p.HeldUntil.IsZero() {
		t.Fatal("other failures don't hold")
	}
}

// ---- client

type fakeStore struct {
	mu         sync.Mutex
	item       []byte
	queued     [][]byte
	failWrites bool
	writes     int
}

func (f *fakeStore) Read() ([]byte, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if len(f.queued) > 0 {
		b := f.queued[0]
		f.queued = f.queued[1:]
		return b, nil
	}
	if f.item == nil {
		return nil, os.ErrNotExist
	}
	return f.item, nil
}

func (f *fakeStore) Write(b []byte) error {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.writes++
	if f.failWrites {
		return errors.New("disk full")
	}
	f.item = b
	return nil
}

type fakeHTTP struct {
	mu          sync.Mutex
	usageStatus map[string]int
	tokenStatus int
	offline     bool
	tokenCalls  int
	usageCalls  int
	lastToken   map[string]any
	counter     int
}

func (f *fakeHTTP) Do(req *http.Request) ([]byte, int, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.offline {
		return nil, 0, errors.New("no network")
	}
	if req.URL.String() == TokenURL {
		f.tokenCalls++
		f.lastToken = map[string]any{}
		_ = json.NewDecoder(req.Body).Decode(&f.lastToken)
		if f.tokenStatus != 0 && f.tokenStatus != 200 {
			return []byte(`{"error":"invalid_grant"}`), f.tokenStatus, nil
		}
		f.counter++
		return []byte(fmt.Sprintf(`{"access_token":"new-access-%d","refresh_token":"new-refresh-%d","expires_in":28800}`, f.counter, f.counter)), 200, nil
	}
	f.usageCalls++
	token := strings.TrimPrefix(req.Header.Get("Authorization"), "Bearer ")
	if req.Header.Get("anthropic-beta") != "oauth-2025-04-20" {
		return nil, 400, nil
	}
	status := 200
	if s, ok := f.usageStatus[token]; ok {
		status = s
	}
	return []byte(`{"five_hour":{"utilization":70}}`), status, nil
}

func item(access, refresh string, expiresIn time.Duration) []byte {
	return []byte(fmt.Sprintf(`{"mcpOAuth":{"server|abc":{"accessToken":"mcp-secret","n":7}},
	 "claudeAiOauth":{"accessToken":%q,"refreshToken":%q,"expiresAt":%d,"scopes":["user:inference","user:profile"],
	 "subscriptionType":"max","rateLimitTier":"tier_x"}}`, access, refresh, t0.Add(expiresIn).UnixMilli()))
}

func newClient(s *fakeStore, h *fakeHTTP, renew bool) *Client {
	return &Client{Store: s, HTTP: h, AllowRenewal: renew, Now: func() time.Time { return t0 }}
}

func TestUsesStoredLoginWhenFresh(t *testing.T) {
	s, h := &fakeStore{item: item("good", "r", time.Hour)}, &fakeHTTP{}
	snap, err := newClient(s, h, true).Fetch(context.Background())
	if err != nil || snap.Headline().Percent != 70 || h.tokenCalls != 0 || s.writes != 0 {
		t.Fatalf("%+v %v calls %d writes %d", snap, err, h.tokenCalls, s.writes)
	}
}

func TestRenewalOffByDefault(t *testing.T) {
	s, h := &fakeStore{item: item("stale", "r", -time.Minute)}, &fakeHTTP{}
	c := &Client{Store: s, HTTP: h, Now: func() time.Time { return t0 }}
	if _, err := c.Fetch(context.Background()); !errors.Is(err, ErrLoginExpired) {
		t.Fatal(err)
	}
	if h.tokenCalls != 0 || h.usageCalls != 0 || s.writes != 0 {
		t.Fatal("touched something")
	}
}

func TestWithoutRenewalA401IsExpired(t *testing.T) {
	s, h := &fakeStore{item: item("revoked", "r", time.Hour)}, &fakeHTTP{usageStatus: map[string]int{"revoked": 401}}
	if _, err := newClient(s, h, false).Fetch(context.Background()); !errors.Is(err, ErrLoginExpired) {
		t.Fatal(err)
	}
	if h.tokenCalls != 0 || s.writes != 0 {
		t.Fatal("renewed")
	}
}

func TestRenewsAndKeepsOtherKeys(t *testing.T) {
	s, h := &fakeStore{item: item("stale", "old-refresh", -30*time.Minute)}, &fakeHTTP{}
	c := newClient(s, h, true)
	if _, err := c.Fetch(context.Background()); err != nil {
		t.Fatal(err)
	}
	if h.tokenCalls != 1 || h.lastToken["refresh_token"] != "old-refresh" || h.lastToken["client_id"] != ClientID ||
		h.lastToken["scope"] != "user:inference user:profile" || h.lastToken["grant_type"] != "refresh_token" {
		t.Fatalf("token request %v", h.lastToken)
	}
	var saved map[string]any
	_ = json.Unmarshal(s.item, &saved)
	o := saved["claudeAiOauth"].(map[string]any)
	if o["accessToken"] != "new-access-1" || o["refreshToken"] != "new-refresh-1" ||
		int64(o["expiresAt"].(float64)) != t0.Add(8*time.Hour).UnixMilli() ||
		o["subscriptionType"] != "max" || o["rateLimitTier"] != "tier_x" {
		t.Fatalf("saved %v", o)
	}
	var orig map[string]any
	_ = json.Unmarshal(item("x", "y", 0), &orig)
	if !reflect.DeepEqual(saved["mcpOAuth"], orig["mcpOAuth"]) {
		t.Fatal("mcpOAuth changed")
	}
	if c.SaveWarning() {
		t.Fatal("warning")
	}
}

func TestRereadSkipsRenewalIfClaudeRenewed(t *testing.T) {
	s := &fakeStore{item: item("theirs", "r", time.Hour), queued: [][]byte{item("stale", "r", -time.Minute)}}
	h := &fakeHTTP{}
	if _, err := newClient(s, h, false).Fetch(context.Background()); err != nil {
		t.Fatal(err)
	}
	if h.tokenCalls != 0 || s.writes != 0 {
		t.Fatal("renewed")
	}
}

func TestSingle401RenewsOnceAndPersistent401DoesNotLoop(t *testing.T) {
	s, h := &fakeStore{item: item("revoked", "r", time.Hour)}, &fakeHTTP{usageStatus: map[string]int{"revoked": 401}}
	if _, err := newClient(s, h, true).Fetch(context.Background()); err != nil || h.tokenCalls != 1 || h.usageCalls != 2 {
		t.Fatalf("%v %d %d", err, h.tokenCalls, h.usageCalls)
	}
	s, h = &fakeStore{item: item("revoked", "r", time.Hour)}, &fakeHTTP{usageStatus: map[string]int{"revoked": 401, "new-access-1": 401}}
	_, err := newClient(s, h, true).Fetch(context.Background())
	var he HTTPError
	if !errors.As(err, &he) || he.Code != 401 || h.tokenCalls != 1 || h.usageCalls != 2 {
		t.Fatalf("%v %d %d", err, h.tokenCalls, h.usageCalls)
	}
}

func TestSaveFailureKeepsPendingAndRetriesSaveNotRenewal(t *testing.T) {
	s, h := &fakeStore{item: item("stale", "r", -time.Minute), failWrites: true}, &fakeHTTP{}
	c := newClient(s, h, true)
	if snap, err := c.Fetch(context.Background()); err != nil || snap.Headline().Percent != 70 || !c.SaveWarning() {
		t.Fatalf("%v %v", err, c.SaveWarning())
	}
	if _, err := c.Fetch(context.Background()); err != nil || h.tokenCalls != 1 || !c.SaveWarning() {
		t.Fatalf("second: %v calls %d", err, h.tokenCalls)
	}
	s.failWrites = false
	if _, err := c.Fetch(context.Background()); err != nil || h.tokenCalls != 1 || c.SaveWarning() {
		t.Fatalf("third: %v calls %d", err, h.tokenCalls)
	}
	if !strings.Contains(string(s.item), "new-refresh-1") {
		t.Fatal("not saved")
	}
}

func TestRenewalRejected(t *testing.T) {
	s, h := &fakeStore{item: item("stale", "r", -time.Minute)}, &fakeHTTP{tokenStatus: 400}
	_, err := newClient(s, h, true).Fetch(context.Background())
	var rf RenewalFailed
	if !errors.As(err, &rf) || rf.Code != 400 || s.writes != 0 {
		t.Fatalf("%v writes %d", err, s.writes)
	}
}

func TestMissingLogin(t *testing.T) {
	for _, s := range []*fakeStore{{}, {item: []byte(`{"mcpOAuth":{}}`)}} {
		if _, err := newClient(s, &fakeHTTP{}, true).Fetch(context.Background()); !errors.Is(err, ErrNoLogin) {
			t.Errorf("%v", err)
		}
	}
}

func TestOffline(t *testing.T) {
	_, err := newClient(&fakeStore{item: item("good", "r", time.Hour)}, &fakeHTTP{offline: true}, true).Fetch(context.Background())
	if !errors.Is(err, ErrOffline) {
		t.Fatal(err)
	}
}

func TestErrorsNeverContainTokens(t *testing.T) {
	s, h := &fakeStore{item: item("SECRET-ACCESS", "SECRET-REFRESH", -time.Minute)}, &fakeHTTP{tokenStatus: 401}
	_, err := newClient(s, h, true).Fetch(context.Background())
	if err == nil || strings.Contains(fmt.Sprintf("%v %#v", err, err), "SECRET") {
		t.Fatalf("%v", err)
	}
}

// ---- shared cache

func TestRefreshSharesOneFetchAcrossCallers(t *testing.T) {
	dir := t.TempDir()
	h := &fakeHTTP{}
	var wg sync.WaitGroup
	for i := 0; i < 8; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			c := newClient(&fakeStore{item: item("good", "r", time.Hour)}, h, false)
			if _, err := Refresh(context.Background(), dir, c, false); err != nil {
				t.Error(err)
			}
		}()
	}
	wg.Wait()
	if h.usageCalls != 1 {
		t.Fatalf("usage calls %d", h.usageCalls)
	}
	if st := Load(dir); st.Snapshot == nil || st.Snapshot.Headline().Percent != 70 {
		t.Fatalf("state %+v", st)
	}
}

func TestRefreshKeepsLastSnapshotOnErrorAndBacksOff(t *testing.T) {
	dir := t.TempDir()
	now := t0
	h := &fakeHTTP{}
	c := &Client{Store: &fakeStore{item: item("good", "r", 100 * time.Hour)}, HTTP: h, Now: func() time.Time { return now }}
	if _, err := Refresh(context.Background(), dir, c, false); err != nil {
		t.Fatal(err)
	}
	h.usageStatus = map[string]int{"good": 429}
	now = now.Add(2 * time.Minute)
	st, _ := Refresh(context.Background(), dir, c, false)
	if st.Snapshot == nil || st.ProblemKind != "rate-limited" || !strings.Contains(st.Problem, "Trying again in 5 min") {
		t.Fatalf("state %+v", st)
	}
	now = now.Add(2 * time.Minute)
	before := h.usageCalls
	if _, err := Refresh(context.Background(), dir, c, false); err != nil || h.usageCalls != before {
		t.Fatal("asked during back-off")
	}
}

func TestRefreshKeepsPendingLoginBetweenRuns(t *testing.T) {
	dir := t.TempDir()
	now := t0
	s := &fakeStore{item: item("stale", "r", -time.Minute), failWrites: true}
	h := &fakeHTTP{}
	run := func() State {
		c := &Client{Store: s, HTTP: h, AllowRenewal: true, Now: func() time.Time { return now }}
		st, err := Refresh(context.Background(), dir, c, false)
		if err != nil {
			t.Fatal(err)
		}
		return st
	}
	if st := run(); !st.SaveWarning || st.Snapshot == nil {
		t.Fatalf("%+v", st)
	}
	if info, err := os.Stat(filepath.Join(dir, "pending-login.json")); err != nil || info.Mode().Perm() != 0o600 {
		t.Fatalf("pending file %v %v", info, err)
	}
	s.failWrites = false
	now = now.Add(2 * time.Minute)
	if st := run(); st.SaveWarning || h.tokenCalls != 1 {
		t.Fatalf("%+v calls %d", st, h.tokenCalls)
	}
	if _, err := os.Stat(filepath.Join(dir, "pending-login.json")); !os.IsNotExist(err) {
		t.Fatal("pending file left behind")
	}
}

// ---- login file

func TestFileStoreAtomicWriteKeepsMode0600(t *testing.T) {
	dir := t.TempDir()
	f := loginfile.Default(dir)
	if err := os.WriteFile(f.Path, []byte("old"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := f.Write([]byte("new")); err != nil {
		t.Fatal(err)
	}
	b, _ := f.Read()
	info, _ := os.Stat(f.Path)
	if string(b) != "new" || info.Mode().Perm() != 0o600 {
		t.Fatalf("%q %v", b, info.Mode())
	}
	if left, _ := filepath.Glob(filepath.Join(dir, ".credentials-*")); len(left) != 0 {
		t.Fatalf("temp files left: %v", left)
	}
}
