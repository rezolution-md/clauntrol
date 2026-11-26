using System;
using System.Collections.Generic;
using System.Management;

namespace Clauntrol;

/// <summary>
/// Counts the shell commands Claude Code started, per parent process. Claude Code runs a
/// command through a shell that first loads a file from .claude\shell-snapshots, which is what
/// marks it. Reading command lines needs WMI, which is slow, so the answer is kept for 15 s.
/// </summary>
public sealed class WindowsJobs
{
    private Dictionary<int, int> cached = new();
    private DateTime cachedAt = DateTime.MinValue;

    public IReadOnlyDictionary<int, int> Counts()
    {
        if (DateTime.UtcNow - cachedAt < TimeSpan.FromSeconds(15)) return cached;
        var jobs = new Dictionary<int, int>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ParentProcessId, CommandLine FROM Win32_Process WHERE CommandLine LIKE '%shell-snapshots%'");
            foreach (ManagementObject p in searcher.Get())
            {
                using (p)
                {
                    var cmd = p["CommandLine"] as string ?? "";
                    if (!cmd.Contains(@".claude\shell-snapshots", StringComparison.OrdinalIgnoreCase) &&
                        !cmd.Contains(".claude/shell-snapshots", StringComparison.OrdinalIgnoreCase)) continue;
                    var parent = Convert.ToInt32(p["ParentProcessId"]);
                    jobs[parent] = jobs.GetValueOrDefault(parent) + 1;
                }
            }
        }
        catch { /* WMI unavailable: report none */ }
        cached = jobs;
        cachedAt = DateTime.UtcNow;
        return jobs;
    }
}
