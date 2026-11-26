package tray

import (
	"net/url"
	"os"
	"os/exec"
	"strings"

	"github.com/rezolution-md/clauntrol/linux/internal/sessions"
)

// Runner runs a command, optionally feeding it standard input. Tests replace it.
type Runner interface {
	Run(name string, stdin string, args ...string) error
	Has(name string) bool
}

type execRunner struct{}

func (execRunner) Run(name, stdin string, args ...string) error {
	cmd := exec.Command(name, args...)
	if stdin != "" {
		cmd.Stdin = strings.NewReader(stdin)
	}
	return cmd.Run()
}

func (execRunner) Has(name string) bool { _, err := exec.LookPath(name); return err == nil }

// Result says what opening a session did, for a short notice.
type Result string

const (
	OpenedApp    Result = "opened"
	SwitchedTmux Result = "switched to its tmux pane"
	Copied       Result = "copied the resume command"
	OpenedFolder Result = "opened its folder"
	Nothing      Result = ""
)

// Open takes the user to a session, trying the most direct way first:
// the Claude desktop app, VS Code, its tmux pane, the clipboard, its folder.
func Open(r Runner, row sessions.Row, env func(string) string) Result {
	if env == nil {
		env = os.Getenv
	}
	if row.DesktopID != "" && r.Has("xdg-open") &&
		r.Run("xdg-open", "", "claude://claude.ai/epitaxy/"+row.DesktopID) == nil {
		return OpenedApp
	}
	if row.Entrypoint == "claude-vscode" && row.SessionID != "" && r.Has("xdg-open") &&
		r.Run("xdg-open", "", "vscode://anthropic.claude-code/open?session="+url.QueryEscape(row.SessionID)) == nil {
		return OpenedApp
	}
	if pane := tmuxPane(row.Tmux); pane != "" && r.Has("tmux") &&
		r.Run("tmux", "", "switch-client", "-t", pane) == nil {
		return SwitchedTmux
	}
	if row.SessionID != "" {
		command := "cd " + shellQuote(row.Cwd) + " && claude --resume " + row.SessionID
		for _, c := range clipboards(env) {
			if r.Has(c[0]) && r.Run(c[0], command, c[1:]...) == nil {
				return Copied
			}
		}
	}
	if row.Cwd != "" && r.Has("xdg-open") && r.Run("xdg-open", "", row.Cwd) == nil {
		return OpenedFolder
	}
	return Nothing
}

// tmuxPane turns "session:@window.%pane" into the pane id tmux accepts ("%pane").
func tmuxPane(v string) string {
	if i := strings.LastIndex(v, "%"); i >= 0 && i < len(v)-1 {
		return v[i:]
	}
	return ""
}

func clipboards(env func(string) string) [][]string {
	x11 := [][]string{{"xclip", "-selection", "clipboard"}, {"xsel", "--clipboard", "--input"}}
	if env("WAYLAND_DISPLAY") != "" {
		return append([][]string{{"wl-copy"}}, x11...)
	}
	return x11
}

func shellQuote(s string) string {
	if s != "" && strings.IndexFunc(s, func(r rune) bool {
		return !(r == '/' || r == '-' || r == '_' || r == '.' || r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z' || r >= '0' && r <= '9')
	}) < 0 {
		return s
	}
	return "'" + strings.ReplaceAll(s, "'", `'\''`) + "'"
}
