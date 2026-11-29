using System.Diagnostics;
using Microsoft.Win32;

namespace GameLaunchers.Steam;

/// <summary>
/// Locates the Steam install and per-account config, and cycles the client safely around
/// file-level edits (Steam reads shortcuts.vdf/collections only at startup, rewrites on exit).
/// </summary>
public static class SteamPaths
{
    private static string? _cached;

    /// <summary>Steam root (e.g. C:\Program Files (x86)\Steam). Registry stores forward
    /// slashes; normalized to backslashes here.</summary>
    public static string SteamRoot
    {
        get
        {
            if (_cached != null) return _cached;
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Valve\Steam");
            var p = key?.GetValue("SteamPath") as string
                ?? throw new SteamCtlException("Steam install not found in registry (HKCU\\SOFTWARE\\Valve\\Steam).");
            return _cached = p.Replace('/', '\\');
        }
    }

    /// <summary>True when Steam is installed (registry present), without throwing.</summary>
    public static bool IsInstalled
    {
        get
        {
            try { _ = SteamRoot; return true; } catch { return false; }
        }
    }

    public static string SteamExe => Path.Combine(SteamRoot, "steam.exe");

    public static string CefFlag => Path.Combine(SteamRoot, ".cef-enable-remote-debugging");

    public static string SteamApps => Path.Combine(SteamRoot, "steamapps");

    /// <summary>Numeric account ids under userdata\ (skips "0" / "anonymous").</summary>
    public static IReadOnlyList<string> AccountIds()
    {
        var ud = Path.Combine(SteamRoot, "userdata");
        if (!Directory.Exists(ud)) return Array.Empty<string>();
        return Directory.GetDirectories(ud)
            .Select(Path.GetFileName)
            .Where(n => n is not null && n != "0" && n.All(char.IsDigit))
            .Select(n => n!)
            .ToList();
    }

    /// <summary>The single account id, or throws if none/ambiguous.</summary>
    public static string ResolveAccount(string? explicitId = null)
    {
        if (!string.IsNullOrEmpty(explicitId)) return explicitId!;
        var ids = AccountIds();
        return ids.Count switch
        {
            1 => ids[0],
            0 => throw new SteamCtlException($"No Steam accounts under {Path.Combine(SteamRoot, "userdata")}."),
            _ => throw new SteamCtlException($"Multiple Steam accounts: {string.Join(", ", ids)}. Pass an explicit account id."),
        };
    }

    public static string ConfigDir(string? account = null) =>
        Path.Combine(SteamRoot, "userdata", ResolveAccount(account), "config");

    public static string ShortcutsVdf(string? account = null) =>
        Path.Combine(ConfigDir(account), "shortcuts.vdf");

    public static string GridDir(string? account = null) =>
        Path.Combine(ConfigDir(account), "grid");

    public static string CloudStorageDir(string? account = null) =>
        Path.Combine(ConfigDir(account), "cloudstorage");

    public static bool IsRunning() => Process.GetProcessesByName("steam").Length > 0;

    /// <summary>Graceful `steam.exe -shutdown`, falling back to a hard kill.</summary>
    public static void Stop(int timeoutSec = 25)
    {
        if (!IsRunning()) return;
        try { Process.Start(new ProcessStartInfo(SteamExe, "-shutdown") { UseShellExecute = false }); }
        catch { /* fall through to wait/kill */ }

        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        while (IsRunning() && DateTime.UtcNow < deadline)
            Thread.Sleep(500);

        if (IsRunning())
        {
            foreach (var p in Process.GetProcessesByName("steam"))
                try { p.Kill(entireProcessTree: true); } catch { }
            Thread.Sleep(2000);
        }
    }

    public static void Start() =>
        Process.Start(new ProcessStartInfo(SteamExe) { UseShellExecute = true });
}
