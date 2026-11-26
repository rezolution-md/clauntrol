package tray

import (
	"bytes"
	"image"
	"image/png"
	"reflect"
	"strings"
	"testing"

	"github.com/rezolution-md/clauntrol/linux/internal/sessions"
)

type call struct {
	name, stdin string
	args        []string
}

type fakeRunner struct {
	have  map[string]bool
	fail  map[string]bool
	calls []call
}

func (f *fakeRunner) Has(n string) bool { return f.have[n] }
func (f *fakeRunner) Run(n, stdin string, args ...string) error {
	f.calls = append(f.calls, call{n, stdin, args})
	if f.fail[n] {
		return errFail
	}
	return nil
}

type failErr struct{}

func (failErr) Error() string { return "failed" }

var errFail = failErr{}

func runner(have ...string) *fakeRunner {
	f := &fakeRunner{have: map[string]bool{}, fail: map[string]bool{}}
	for _, h := range have {
		f.have[h] = true
	}
	return f
}

func noEnv(string) string { return "" }

func TestOpenDesktopSession(t *testing.T) {
	r := runner("xdg-open", "tmux")
	got := Open(r, sessions.Row{DesktopID: "local_a", SessionID: "s", Tmux: "x:@1.%2"}, noEnv)
	if got != OpenedApp || r.calls[0].args[0] != "claude://claude.ai/epitaxy/local_a" {
		t.Fatalf("%v %+v", got, r.calls)
	}
}

func TestOpenVSCodeSession(t *testing.T) {
	r := runner("xdg-open")
	got := Open(r, sessions.Row{Entrypoint: "claude-vscode", SessionID: "abc-123"}, noEnv)
	if got != OpenedApp || r.calls[0].args[0] != "vscode://anthropic.claude-code/open?session=abc-123" {
		t.Fatalf("%v %+v", got, r.calls)
	}
}

func TestOpenTmuxPane(t *testing.T) {
	r := runner("tmux", "xdg-open")
	got := Open(r, sessions.Row{Entrypoint: "cli", SessionID: "s", Tmux: "work:@0.%3"}, noEnv)
	if got != SwitchedTmux || !reflect.DeepEqual(r.calls[0].args, []string{"switch-client", "-t", "%3"}) {
		t.Fatalf("%v %+v", got, r.calls)
	}
}

func TestOpenFallsBackToClipboardWhenTmuxFails(t *testing.T) {
	r := runner("tmux", "wl-copy", "xclip")
	r.fail["tmux"] = true // no attached client
	env := func(k string) string {
		if k == "WAYLAND_DISPLAY" {
			return "wayland-0"
		}
		return ""
	}
	got := Open(r, sessions.Row{SessionID: "s-1", Cwd: "/home/x/my project", Tmux: "a:@0.%1"}, env)
	last := r.calls[len(r.calls)-1]
	if got != Copied || last.name != "wl-copy" || last.stdin != "cd '/home/x/my project' && claude --resume s-1" {
		t.Fatalf("%v %+v", got, r.calls)
	}
}

func TestOpenUsesX11ClipboardWithoutWayland(t *testing.T) {
	r := runner("xclip", "wl-copy")
	got := Open(r, sessions.Row{SessionID: "s", Cwd: "/srv/app"}, noEnv)
	if got != Copied || r.calls[0].name != "xclip" || r.calls[0].stdin != "cd /srv/app && claude --resume s" {
		t.Fatalf("%v %+v", got, r.calls)
	}
}

func TestOpenFolderLast(t *testing.T) {
	r := runner("xdg-open")
	if got := Open(r, sessions.Row{SessionID: "s", Cwd: "/srv/app"}, noEnv); got != OpenedFolder {
		t.Fatalf("%v %+v", got, r.calls)
	}
	if got := Open(runner(), sessions.Row{Cwd: "/srv/app"}, noEnv); got != Nothing {
		t.Fatal(got)
	}
}

func TestShellQuote(t *testing.T) {
	if shellQuote("/a/b-c_d.e") != "/a/b-c_d.e" || shellQuote("it's") != `'it'\''s'` {
		t.Error(shellQuote("it's"))
	}
}

func TestIconColoursAndDot(t *testing.T) {
	pct := func(v float64) *float64 { return &v }
	decode := func(b []byte) interface {
		At(x, y int) (r, g, b, a uint32)
	} {
		img, err := png.Decode(bytes.NewReader(b))
		if err != nil {
			t.Fatal(err)
		}
		return colorAt{img}
	}
	const size = 44
	// Just right of 12 o'clock on the ring: filled for any percentage above ~1 %.
	topX, topY := size/2+2, 5
	for _, c := range []struct {
		pct  float64
		want [3]uint32
	}{{50, [3]uint32{0xe8, 0xe8, 0xe8}}, {85, [3]uint32{0xff, 0x9f, 0x0a}}, {97, [3]uint32{0xff, 0x45, 0x3a}}} {
		r, g, b, a := decode(Icon(size, pct(c.pct), false)).At(topX, topY)
		if a>>8 < 200 || [3]uint32{r >> 8, g >> 8, b >> 8} != c.want {
			t.Errorf("%v%%: got %x %x %x a=%x", c.pct, r>>8, g>>8, b>>8, a>>8)
		}
	}
	// The dot sits in the top-right corner, outside the ring.
	_, _, _, plain := decode(Icon(size, pct(10), false)).At(size-5, 5)
	r, g, _, dot := decode(Icon(size, pct(10), true)).At(size-5, 5)
	if plain>>8 != 0 || dot>>8 < 200 || r>>8 != 0xff || g>>8 != 0x9f {
		t.Errorf("dot: plain a=%x, dot a=%x r=%x g=%x", plain>>8, dot>>8, r>>8, g>>8)
	}
	// No numbers yet: an empty ring.
	_, _, _, a := decode(Icon(size, nil, false)).At(topX, topY)
	if a>>8 > 0x90 {
		t.Errorf("empty ring is filled: a=%x", a>>8)
	}
}

type colorAt struct{ img image.Image }

func (c colorAt) At(x, y int) (uint32, uint32, uint32, uint32) {
	return c.img.At(x, y).RGBA()
}

func TestMenuLabel(t *testing.T) {
	got := sessionLabel(sessions.Row{Title: "Fix flaky login test", Folder: "web-app", BackgroundJobs: 2})
	if !strings.Contains(got, "Fix flaky login test") || !strings.Contains(got, "web-app") || !strings.Contains(got, "↻2") {
		t.Errorf("got %q", got)
	}
}
