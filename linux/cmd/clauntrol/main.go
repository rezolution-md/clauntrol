// Clauntrol shows Claude plan limits and which Claude Code sessions are working or
// waiting on you: as a tray icon, a bar module, or a summary in the terminal.
package main

import (
	"context"
	"fmt"
	"os"
	"time"

	"github.com/rezolution-md/clauntrol/linux/internal/config"
	"github.com/rezolution-md/clauntrol/linux/internal/login"
	"github.com/rezolution-md/clauntrol/linux/internal/output"
	"github.com/rezolution-md/clauntrol/linux/internal/sessions"
	"github.com/rezolution-md/clauntrol/linux/internal/tray"
	"github.com/rezolution-md/clauntrol/linux/internal/usage"
)

// version is set at build time with -ldflags "-X main.version=…".
var version = "dev"

const help = `Clauntrol: Claude plan limits and Claude Code sessions at a glance.

Usage:
  clauntrol                      run the tray icon
  clauntrol status               print limits and sessions
  clauntrol status --waybar      one JSON object for a Waybar custom module
  clauntrol status --line        one line for Polybar, i3blocks and similar
  clauntrol status --refresh     check the limits now instead of using recent numbers
  clauntrol config               show settings
  clauntrol config renew on|off  let Clauntrol renew an expired Claude Code login
  clauntrol version

Unofficial; not made or endorsed by Anthropic.
`

func main() {
	args := os.Args[1:]
	if len(args) == 0 {
		tray.Run(tray.Deps{Reader: reader(), CacheDir: usage.DefaultCacheDir(), Client: client})
		return
	}
	switch args[0] {
	case "status":
		os.Exit(status(args[1:]))
	case "config":
		os.Exit(configure(args[1:]))
	case "version", "--version", "-v":
		fmt.Println("clauntrol", version)
	case "help", "--help", "-h":
		fmt.Print(help)
	default:
		fmt.Fprintf(os.Stderr, "unknown command %q\n\n%s", args[0], help)
		os.Exit(2)
	}
}

func reader() *sessions.Reader {
	dir := config.Load().DesktopSessionsDir
	if dir == "" {
		dir = sessions.DefaultDesktopDir()
	}
	return &sessions.Reader{ConfigDir: sessions.DefaultConfigDir(), DesktopDir: dir}
}

func client() *usage.Client {
	return &usage.Client{
		Store:        login.Default(sessions.DefaultConfigDir()),
		HTTP:         usage.HTTPDoer{},
		AllowRenewal: config.Load().RenewLogin,
	}
}

func status(args []string) int {
	mode, manual := "text", false
	for _, a := range args {
		switch a {
		case "--waybar":
			mode = "waybar"
		case "--line":
			mode = "line"
		case "--refresh":
			manual = true
		default:
			fmt.Fprintf(os.Stderr, "unknown option %q\n", a)
			return 2
		}
	}
	rows, rowsErr := reader().Load()
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	// Refresh only fetches when the shared pace allows, so bars can call this every few
	// seconds; otherwise it returns the numbers another call already fetched.
	st, err := usage.Refresh(ctx, usage.DefaultCacheDir(), client(), manual)
	if err != nil {
		st = usage.Load(usage.DefaultCacheDir())
	}
	now := time.Now()
	switch mode {
	case "waybar":
		fmt.Println(string(output.Waybar(rows, st, rowsErr, now)))
	case "line":
		fmt.Println(output.Line(rows, st))
	default:
		fmt.Print(output.Text(rows, st, rowsErr, now))
	}
	return 0
}

func configure(args []string) int {
	c := config.Load()
	switch {
	case len(args) == 0:
		fmt.Printf("settings file:        %s\n", config.Path())
		fmt.Printf("renew login:          %v\n", onOff(c.RenewLogin))
		dir := c.DesktopSessionsDir
		if dir == "" {
			dir = sessions.DefaultDesktopDir() + " (default)"
		}
		fmt.Printf("desktop app sessions: %s\n", dir)
		return 0
	case len(args) == 2 && args[0] == "renew" && (args[1] == "on" || args[1] == "off"):
		c.RenewLogin = args[1] == "on"
		if err := c.Save(); err != nil {
			fmt.Fprintln(os.Stderr, "couldn't save settings:", err)
			return 1
		}
		fmt.Println("renew login:", args[1])
		if c.RenewLogin {
			fmt.Println("Clauntrol will now renew an expired Claude Code login and save it to " +
				login.Default(sessions.DefaultConfigDir()).Path + ". This replaces the login the claude command uses.")
		}
		return 0
	}
	fmt.Fprint(os.Stderr, "usage: clauntrol config [renew on|off]\n")
	return 2
}

func onOff(b bool) string {
	if b {
		return "on"
	}
	return "off"
}
