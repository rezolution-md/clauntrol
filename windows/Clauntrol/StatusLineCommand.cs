using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Clauntrol;

/// <summary>
/// The status line command for Claude Code's settings.json. On Windows, Claude Code runs it in
/// Git Bash when that is installed and in PowerShell otherwise. A quoted path works in only one
/// of them, so the path is written with forward slashes and without quotes, using the
/// folder's short (8.3) form when it contains spaces.
/// </summary>
public static class StatusLineCommand
{
    /// <summary>
    /// Arguments after the path. "--clauntrol" is ignored by the app; it lets Clauntrol recognise
    /// its own entry in settings.json even when the path is in short form (CLAUNT~1.EXE).
    /// </summary>
    private const string Args = "--statusline --clauntrol";

    public static string For(string exePath)
    {
        var path = Path.GetFullPath(exePath);
        if (path.Contains(' '))
        {
            var buffer = new StringBuilder(1024);
            if (GetShortPathName(path, buffer, buffer.Capacity) > 0 && !buffer.ToString().Contains(' '))
                path = buffer.ToString();
        }
        path = path.Replace('\\', '/');
        if (!path.Contains(' ')) return path + " " + Args;
        // Short names are off on this drive: quote for whichever shell Claude Code will use.
        return GitBashPath() is not null ? $"\"{path}\" {Args}" : $"& '{path}' {Args}";
    }

    /// <summary>Git Bash, as Claude Code finds it: CLAUDE_CODE_GIT_BASH_PATH, or Git for Windows.</summary>
    public static string? GitBashPath()
    {
        var configured = Environment.GetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH");
        if (!string.IsNullOrEmpty(configured) && File.Exists(configured)) return configured;
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Programs" })
        {
            var bash = Path.Combine(root, "Git", "bin", "bash.exe");
            if (File.Exists(bash)) return bash;
        }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferSize);
}
