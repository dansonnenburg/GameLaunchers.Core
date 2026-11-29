using System.Text.RegularExpressions;

namespace GameLaunchers.Steam;

/// <summary>Reads steamapps\appmanifest_&lt;appid&gt;.acf and monitors install / update /
/// verify progress from it (no CDP needed once an action is running).</summary>
public static partial class AppManifest
{
    [GeneratedRegex("\"StateFlags\"\\s+\"(\\d+)\"")] private static partial Regex StateRe();
    [GeneratedRegex("\"BytesToDownload\"\\s+\"(\\d+)\"")] private static partial Regex ToDlRe();
    [GeneratedRegex("\"BytesDownloaded\"\\s+\"(\\d+)\"")] private static partial Regex DlRe();
    [GeneratedRegex("\"SizeOnDisk\"\\s+\"(\\d+)\"")] private static partial Regex SizeRe();
    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"")] private static partial Regex NameRe();

    public const int StateFullyInstalled = 4;

    public readonly record struct Info(bool Exists, int State, long ToDownload, long Downloaded, long SizeOnDisk, string? Name)
    {
        /// <summary>Fully installed and current. Steam leaves BytesToDownload at the update
        /// total after completion (it does NOT reset to 0), so "done" is the installed bit set
        /// with Downloaded caught up — not ToDownload==0.</summary>
        public bool Settled => State == StateFullyInstalled && Downloaded >= ToDownload;
    }

    public static string Path(long appid) =>
        System.IO.Path.Combine(SteamPaths.SteamApps, $"appmanifest_{appid}.acf");

    public static Info Read(long appid)
    {
        var p = Path(appid);
        if (!File.Exists(p)) return new(false, 0, 0, 0, 0, null);
        string t;
        try { t = File.ReadAllText(p); } catch { return new(false, 0, 0, 0, 0, null); }
        int st = int.TryParse(StateRe().Match(t).Groups[1].Value, out var v) ? v : 0;
        long toDl = long.TryParse(ToDlRe().Match(t).Groups[1].Value, out var td) ? td : 0;
        long dl = long.TryParse(DlRe().Match(t).Groups[1].Value, out var d) ? d : 0;
        long size = long.TryParse(SizeRe().Match(t).Groups[1].Value, out var sz) ? sz : 0;
        var name = NameRe().Match(t) is { Success: true } nm ? nm.Groups[1].Value : null;
        return new(true, st, toDl, dl, size, name);
    }

    /// <summary>Human-readable StateFlags (bitwise).</summary>
    public static string DecodeState(int f)
    {
        if (f == 0) return "invalid";
        if (f == 4) return "installed";
        var parts = new List<string>();
        if ((f & 1) != 0) parts.Add("uninstalled");
        if ((f & 2) != 0) parts.Add("update-required");
        if ((f & 4) != 0) parts.Add("installed");
        if ((f & 16) != 0) parts.Add("reconfiguring");
        if ((f & 32) != 0) parts.Add("validating");
        if ((f & (64 | 128 | 256)) != 0) parts.Add("downloading");
        if ((f & 512) != 0) parts.Add("staging");
        if ((f & 1024) != 0) parts.Add("committing");
        if ((f & 2048) != 0) parts.Add("update-paused");
        return parts.Count > 0 ? string.Join("+", parts) : $"flags={f}";
    }

    /// <summary>Poll the manifest until the app settles to fully-installed/idle, reporting
    /// progress via <paramref name="progress"/>. Console-free (library form of steam-cli's
    /// WatchAsync) so a host like GameKeep can watch a restore without console output.</summary>
    public static async Task<bool> WatchUntilSettledAsync(
        long appid, double pollSec, string label,
        IProgress<Abstractions.BackupProgressReport>? progress, CancellationToken ct, int graceSec = 20)
    {
        var start = DateTime.UtcNow;
        bool sawActivity = false;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(pollSec), ct);
            int secs = (int)(DateTime.UtcNow - start).TotalSeconds;
            var i = Read(appid);
            if (!i.Exists)
            {
                progress?.Report(new($"Waiting for Steam to create the manifest… [{secs}s]"));
                continue;
            }
            if (i.State != 4 || i.Downloaded < i.ToDownload) sawActivity = true;

            if (i.Settled && (sawActivity || secs >= graceSec))
            {
                progress?.Report(new($"{label} ({secs}s)", 100, i.Downloaded, i.ToDownload));
                return true;
            }
            int pct = i.ToDownload > 0 ? (int)Math.Clamp(100.0 * i.Downloaded / i.ToDownload, 0, 100) : 0;
            progress?.Report(new($"{label}… {DecodeState(i.State)}", pct, i.Downloaded, i.ToDownload));
        }
        return false;
    }
}
