#!/usr/bin/env python3
"""Record finish estimates for this session's background work in ~/.claude/eta/<session>.json,
where Clauntrol shows them as a live countdown on the session's row.

  eta.py add "Import rows" [--total 1000] [--done 0] [--eta-in 300] [--pid 123]
             [--watch /path/out.log] [--pattern '(\\d+)/(\\d+)']
  eta.py update "Import rows" [--done 412] [--total ...] [--eta-in ...]
  eta.py remove "Import rows"      eta.py clear      eta.py show

The session is found from $CLAUDE_CODE_SESSION_ID (set inside every Claude Code shell).
"""
import argparse, json, os, re, sys, time

DIR = os.path.expanduser("~/.claude/eta")


def now_ms():
    return int(time.time() * 1000)


def path():
    sid = os.environ.get("CLAUDE_CODE_SESSION_ID")
    if not sid:
        sys.exit("CLAUDE_CODE_SESSION_ID is not set; run this from a Claude Code shell.")
    return os.path.join(DIR, f"{sid}.json"), sid


def load():
    p, sid = path()
    try:
        with open(p) as f:
            data = json.load(f)
    except (OSError, ValueError):
        data = {}
    data.setdefault("tasks", [])
    data.update(version=1, sessionId=sid)
    return p, data


def save(p, data):
    os.makedirs(DIR, exist_ok=True)
    if not data["tasks"]:
        if os.path.exists(p):
            os.remove(p)
        return
    data["updatedAt"] = now_ms()
    tmp = p + ".tmp"
    with open(tmp, "w") as f:
        json.dump(data, f, indent=1)
    os.replace(tmp, p)  # atomic, so Clauntrol never reads half a file


def apply(task, a):
    for key in ("done", "total", "pid"):
        if getattr(a, key, None) is not None:
            task[key] = getattr(a, key)
    if getattr(a, "eta_in", None) is not None:
        task["etaAt"] = now_ms() + int(a.eta_in * 1000)
    if getattr(a, "watch", None):
        task["watch"] = {"file": os.path.abspath(a.watch)}
        if a.pattern:
            re.compile(a.pattern)
            task["watch"]["pattern"] = a.pattern


def alive(pid):
    if os.name == "nt":
        # os.kill(pid, 0) would terminate the process on Windows; ask without touching it.
        import ctypes
        k = ctypes.windll.kernel32
        handle = k.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not handle:
            return ctypes.GetLastError() == 5  # access denied: it exists
        code = ctypes.c_ulong()
        ok = k.GetExitCodeProcess(handle, ctypes.byref(code))
        k.CloseHandle(handle)
        return bool(ok) and code.value == 259  # STILL_ACTIVE
    try:
        os.kill(pid, 0)
        return True
    except PermissionError:
        return True
    except OSError:
        return False


def estimate(t):
    """Same arithmetic as Clauntrol: average rate since start, else the reported finish time."""
    done, total = t.get("done"), t.get("total")
    w = t.get("watch")
    if w and os.path.exists(w["file"]):
        with open(w["file"], "rb") as f:
            f.seek(0, 2)
            f.seek(max(0, f.tell() - 65536))
            text = f.read().decode("utf-8", "replace").replace("\r", "\n")
        hits = list(re.finditer(w.get("pattern") or r"(\d[\d,]*)\s*/\s*(\d[\d,]*)", text))
        if hits:
            g = hits[-1].groups()
            done = float(g[0].replace(",", ""))
            if len(g) > 1 and g[1]:
                total = float(g[1].replace(",", ""))
    if t.get("pid") and not alive(t["pid"]):
        return "done (process exited)"
    frac = f" ({done:g}/{total:g}, {100 * done / total:.0f}%)" if done is not None and total else ""
    start = t.get("startedAt")
    if done and total and start and total > done:
        elapsed = (now_ms() - start) / 1000
        if elapsed > 0:
            return f"~{fmt((total - done) / (done / elapsed))} left{frac}"
    if t.get("etaAt"):
        left = (t["etaAt"] - now_ms()) / 1000
        return (f"overdue by {fmt(-left)}" if left < -60 else f"~{fmt(max(left, 0))} left") + frac
    return "no estimate" + frac


def fmt(s):
    m = max(1, round(s / 60))
    return f"{m} min" if m < 60 else f"{m // 60} h {m % 60} min" if m % 60 else f"{m // 60} h"


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    for name in ("add", "update"):
        s = sub.add_parser(name)
        s.add_argument("label")
        s.add_argument("--done", type=float)
        s.add_argument("--total", type=float)
        s.add_argument("--eta-in", type=float, help="seconds from now")
        s.add_argument("--pid", type=int, help="process to watch; exit means done")
        s.add_argument("--watch", help="output file to re-read for progress")
        s.add_argument("--pattern", help="regex; group 1 = done, optional group 2 = total")
    sub.add_parser("remove").add_argument("label")
    sub.add_parser("clear")
    sub.add_parser("show")
    a = ap.parse_args()

    p, data = load()
    tasks = data["tasks"]
    found = next((t for t in tasks if t["label"] == getattr(a, "label", None)), None)
    if a.cmd == "add":
        if found:
            tasks.remove(found)
        t = {"label": a.label, "startedAt": now_ms()}
        apply(t, a)
        tasks.append(t)
    elif a.cmd == "update":
        if not found:
            sys.exit(f"No task named {a.label!r}; use add.")
        apply(found, a)
    elif a.cmd == "remove":
        data["tasks"] = [t for t in tasks if t["label"] != a.label]
    elif a.cmd == "clear":
        data["tasks"] = []
    if a.cmd != "show":
        save(p, data)
    for t in data["tasks"]:
        print(f"{t['label']}: {estimate(t)}")
    if not data["tasks"] and a.cmd == "show":
        print("No estimates recorded for this session.")


if __name__ == "__main__":
    main()
