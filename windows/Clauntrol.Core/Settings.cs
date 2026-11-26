using System.Text.Json;

namespace Clauntrol.Core;

/// <summary>Where Clauntrol and Claude keep things on Windows.</summary>
public static class Paths
{
    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    /// <summary>Claude Code's folder: %CLAUDE_CONFIG_DIR%, else %USERPROFILE%\.claude.</summary>
    public static string ClaudeConfig =>
        Env("CLAUDE_CONFIG_DIR") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    /// <summary>
    /// Where the Claude desktop app may keep its per-session files: Electron's userData for
    /// "Claude" (%APPDATA%\Claude), plus the redirected AppData of a Store (MSIX) install.
    /// </summary>
    public static IReadOnlyList<string> DesktopSessionDirs(string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir)) return [overrideDir];
        var dirs = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code-sessions"),
        };
        var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        try
        {
            if (Directory.Exists(packages))
                foreach (var p in Directory.EnumerateDirectories(packages))
                {
                    var d = Path.Combine(p, "LocalCache", "Roaming", "Claude", "claude-code-sessions");
                    if (Directory.Exists(d)) dirs.Add(d);
                }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return dirs;
    }

    /// <summary>%LOCALAPPDATA%\Clauntrol: shared usage cache, pace, pending login, snoozes.</summary>
    public static string State =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clauntrol");

    /// <summary>%APPDATA%\Clauntrol\settings.json.</summary>
    public static string SettingsFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Clauntrol", "settings.json");
}

public sealed class Settings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Let Clauntrol renew an expired Claude Code login and save it back.</summary>
    public bool RenewLogin { get; set; }
    /// <summary>Where the desktop app keeps its session files, if not the usual place.</summary>
    public string? DesktopSessionsDir { get; set; }

    public static Settings Load(string path)
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new(); }
        catch { return new(); }
    }

    public void Save(string path) => AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(this, Json));
}
