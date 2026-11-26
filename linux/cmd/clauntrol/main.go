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
  clauntrol snooze <session> 2h|6h|24h
                                 hide a waiting session from Needs you and the count
  clauntrol wake <session>       end a snooze now
                                 (<session> is the short id shown by status, or part of its title)
  clauntrol config               show settings
  clauntrol config renew on|off  let Clauntrol renew an expired Claude Code login
  clauntrol version

Unofficial; not made or endorsed by Anthropic.
`

func main() {
	args := os.Args[1:]
	if len(args) == 0 {
		tray.Run(tray.Deps{Reader: reader(), Snoozes: sessions.DefaultSnoozeStore(),
			CacheDir: usage.DefaultCacheDir(), Client: client})
		return
	}
	switch args[0] {
	case "status":
		os.Exit(status(args[1:]))
	case "config":
		os.Exit(configure(args[1:]))
	case "snooze":
		os.Exit(snooze(args[1:]))
	case "wake":
		os.Exit(wake(args[1:]))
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
	return &sessions.Reader{ConfigDir: sessions.DefaultConfigDir(), DesktopDir: dir, ETADir: sessions.DefaultETADir()}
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
	rows = sessions.DefaultSnoozeStore().Apply(rows, time.Now())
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

func snooze(args []string) int {
	if len(args) != 2 {
		fmt.Fprint(os.Stderr, "usage: clauntrol snooze <session> 2h|6h|24h\n")
		return 2
	}
	hours := 0
	for _, h := range sessions.SnoozeChoices {
		if args[1] == fmt.Sprintf("%dh", h) || args[1] == fmt.Sprint(h) {
			hours = h
		}
	}
	if hours == 0 {
		fmt.Fprintln(os.Stderr, "snooze for 2h, 6h or 24h")
		return 2
	}
	store := sessions.DefaultSnoozeStore()
	rows, _ := reader().Load()
	rows = store.Apply(rows, time.Now())
	var waiting []sessions.Row
	for _, r := range rows {
		if r.Group == sessions.NeedsYou {
			waiting = append(waiting, r)
		}
	}
	r, err := sessions.Find(waiting, args[0])
	if err != nil {
		fmt.Fprintln(os.Stderr, err, "(only sessions under Needs you can be snoozed)")
		return 1
	}
	if err := store.SnoozeRow(r, hours, time.Now()); err != nil {
		fmt.Fprintln(os.Stderr, "couldn't save the snooze:", err)
		return 1
	}
	fmt.Printf("Snoozed %q until %s. It comes back earlier if it asks something new.\n",
		r.Title, output.Until(time.Now().Add(time.Duration(hours)*time.Hour), time.Now()))
	return 0
}

func wake(args []string) int {
	if len(args) != 1 {
		fmt.Fprint(os.Stderr, "usage: clauntrol wake <session>\n")
		return 2
	}
	store := sessions.DefaultSnoozeStore()
	rows, _ := reader().Load()
	rows = store.Apply(rows, time.Now())
	var snoozed []sessions.Row
	for _, r := range rows {
		if r.Group == sessions.Snoozed {
			snoozed = append(snoozed, r)
		}
	}
	r, err := sessions.Find(snoozed, args[0])
	if err != nil {
		fmt.Fprintln(os.Stderr, err, "(only snoozed sessions can be woken)")
		return 1
	}
	if err := store.Wake(r.ID); err != nil {
		fmt.Fprintln(os.Stderr, "couldn't save:", err)
		return 1
	}
	fmt.Printf("%q is back under Needs you.\n", r.Title)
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
