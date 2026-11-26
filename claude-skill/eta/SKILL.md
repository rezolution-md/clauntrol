---
name: eta
description: Estimate when background work will finish and publish it to Clauntrol. Use when the user asks for an ETA, "how long", "when will it be done", "status" or types /eta; and when you start background work likely to take more than ~2 minutes (a run_in_background shell command, a long build, import, render, crawl, subagent or workflow), so Clauntrol can show a live countdown for this session.
---

# ETA for background work

Give honest finish estimates for work running in the background, and record them so the
Clauntrol menu bar app shows a live countdown on this session's row.

The helper is `~/.claude/skills/eta/eta.py`. Run it with `python3 -I` (on Windows, `py -3 -I`
or `python -I`). It writes
`~/.claude/eta/$CLAUDE_CODE_SESSION_ID.json`. Clauntrol reads that file every 5 seconds and
works out the estimate again from the output file you point it at, so a countdown stays
current without you doing anything.

## When you start long background work

1. **Make it measurable.** Prefer commands that print progress as `done/total`
   (`--progress` flags, `pv`, a counter in your own script such as `print(f"{i}/{n}", flush=True)`).
   Send output to a file you know the path of. With `run_in_background`, that is the output
   file the tool result names.
2. **Register it** right after starting:

   ```bash
   python3 -I ~/.claude/skills/eta/eta.py add "Import 12k rows" --total 12000 \
     --watch /path/to/output.log --pid <pid>
   ```

   - `--watch` + `--total` (or a `N/M` line in the output) gives a measured rate. This is the best option.
   - `--pattern 'imported (\d+)'` when the output's counter isn't `N/M`. Group 1 is done and the optional group 2 is total.
   - `--pid` marks it done when the process exits. Get it with `$!` or `pgrep -f`.
   - With nothing to measure, give `--eta-in <seconds>` from a real basis: a previous run's
     duration, the size of the input against a measured rate, or the tool's own estimate. Say it's rough.
3. Background work that isn't a shell command (a subagent, workflow, side session or MCP job)
   has no output file. Use `--eta-in` from the planned steps against the steps done so far,
   and `update` it when you learn more.

## When the user asks for an ETA

1. List what's running: background shell tasks (and their output files), subagents,
   workflows, side sessions (`mcp__ccd_session_mgmt__list_sessions` `{"linked": true}`) and MCP jobs.
2. For each one, read the latest progress: tail the output file and look for counters,
   percentages, finished steps against planned steps, or elapsed time against similar past runs.
3. Run `python3 -I ~/.claude/skills/eta/eta.py show` for the recorded estimates, and `update` any that are out of date:

   ```bash
   python3 -I ~/.claude/skills/eta/eta.py update "Import 12k rows" --done 4100
   ```

4. Answer in one line per task: **what**, **ETA**, **basis**. For example:
   - `Import 12k rows: ~6 min (4,100/12,000 at ~22/s, measured)`
   - `Docs build: ~3 min (rough: last build took 4 min, 1 min in)`
   - `Research subagent: no reliable ETA. Running 7 min, 3 of ~5 sources read.`

## Rules

- **Never invent precision.** Say where each number comes from: measured, rough or unknown.
  "Unknown, running for 7 min" is a valid answer.
- When a task finishes or is cancelled, `remove` it (`clear` once all background work is done),
  so Clauntrol doesn't keep showing it.
- Don't poll to keep an estimate fresh. `--watch` keeps it fresh. Only `update` when you
  check in anyway or the plan changes.
