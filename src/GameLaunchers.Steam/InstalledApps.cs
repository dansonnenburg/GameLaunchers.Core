using System.Text.RegularExpressions;

namespace GameLaunchers.Steam;

/// <summary>An installed Steam app. <see cref="InstallPath"/> is the resolved
/// <c>steamapps\common\&lt;installdir&gt;</c> folder (empty if it couldn't be resolved).</summary>
public readonly record struct InstalledApp(int AppId, string Name, long SizeOnDisk)
{
    public string InstallPath { get; init; } = "";
}

public static partial class InstalledApps
{
    // 228980 = Steamworks Common Redistributables (not a game).
    private static readonly HashSet<string> Skip = new() { "228980" };

    [GeneratedRegex(@"appmanifest_(\d+)\.acf$")] private static partial Regex AcfId();
    [GeneratedRegex("\"SizeOnDisk\"\\s+\"(\\d+)\"")] private static partial Regex SizeRe();
    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"")] private static partial Regex NameRe();
    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"")] private static partial Regex InstallDirRe();

    /// <summary>All installed apps across every library folder, skipping the redistributable
    /// and zero-size (not-really-installed) entries.</summary>
    public static List<InstalledApp> All()
    {
        var result = new List<InstalledApp>();
        foreach (var dir in LibraryAppDirs())
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var acf in Directory.GetFiles(dir, "appmanifest_*.acf"))
            {
                var m = AcfId().Match(acf);
                if (!m.Success || Skip.Contains(m.Groups[1].Value)) continue;
                string text;
                try { text = File.ReadAllText(acf); } catch { continue; }
                long size = long.TryParse(SizeRe().Match(text).Groups[1].Value, out var s) ? s : 0;
                if (size == 0) continue;
                int appid = int.Parse(m.Groups[1].Value);
                var name = NameRe().Match(text) is { Success: true } nm ? nm.Groups[1].Value : m.Groups[1].Value;

                string installPath = "";
                if (InstallDirRe().Match(text) is { Success: true } idm)
                {
                    string candidate = Path.Combine(dir, "common", idm.Groups[1].Value);
                    if (Directory.Exists(candidate)) installPath = candidate;
                }

                result.Add(new InstalledApp(appid, name, size) { InstallPath = installPath });
            }
        }
        return result.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>steamapps\ folders of every library (main install + extra library folders
    /// listed in libraryfolders.vdf).</summary>
    private static IEnumerable<string> LibraryAppDirs()
    {
        yield return SteamPaths.SteamApps;
        var lf = Path.Combine(SteamPaths.SteamApps, "libraryfolders.vdf");
        if (!File.Exists(lf)) yield break;
        string text;
        try { text = File.ReadAllText(lf); } catch { yield break; }
        foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
        {
            var p = m.Groups[1].Value.Replace("\\\\", "\\");
            var sa = Path.Combine(p, "steamapps");
            if (!string.Equals(sa, SteamPaths.SteamApps, StringComparison.OrdinalIgnoreCase))
                yield return sa;
        }
    }
}
