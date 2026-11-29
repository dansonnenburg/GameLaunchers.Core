using System.Runtime.Versioning;
using System.Xml.Linq;
using Microsoft.Win32;

namespace GameLaunchers.Ea;

/// <summary>A detected EA/Origin game, merged across every offline source we can read.</summary>
public sealed class GameInfo
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string SoftwareId { get; set; } = "";   // EA offerId / content id (used by origin2:// deep links)
    public string Version { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public string Status { get; set; } = "";        // installed | registered | known
    public string Source { get; set; } = "";        // which detector(s) contributed
    public long SizeBytes { get; set; }
}

/// <summary>
/// Finds installed EA games from the launcher's on-disk state — no login required. Layered,
/// like battle-np-cli's GatherGames: each source enriches the last, and the whole thing
/// degrades gracefully if any one source is absent. Everything here is read-only.
/// </summary>
[SupportedOSPlatform("windows")]
public static class GameDetection
{
    private static readonly string[] DefaultInstallRoots =
    {
        @"C:\Program Files\EA Games",
        @"C:\Program Files (x86)\EA Games",
    };

    private const string OriginLocalContent = @"C:\ProgramData\Origin\LocalContent";
    private const string MachineIni = @"C:\ProgramData\EA Desktop\machine.ini";

    public static List<GameInfo> Gather(Action<string>? log = null)
    {
        // Keyed by a normalized identity (slug, else install folder, else name) so the same
        // game seen by two detectors merges instead of duplicating.
        var byKey = new Dictionary<string, GameInfo>(StringComparer.OrdinalIgnoreCase);

        GameInfo Upsert(string key, string source)
        {
            if (!byKey.TryGetValue(key, out var g))
            {
                g = new GameInfo { Source = source };
                byKey[key] = g;
            }
            else if (!g.Source.Contains(source))
            {
                g.Source += "+" + source;
            }
            return g;
        }

        // 1) Encrypted IS database (richest when it decrypts: slug + softwareId + exact path).
        foreach (var r in InstallState.TryRead(log))
        {
            var key = !string.IsNullOrEmpty(r.Slug) ? "slug:" + r.Slug
                    : !string.IsNullOrEmpty(r.InstallPath) ? "path:" + r.InstallPath.TrimEnd('\\').ToLowerInvariant()
                    : "sid:" + r.SoftwareId;
            var g = Upsert(key, "is");
            if (string.IsNullOrEmpty(g.Slug)) g.Slug = r.Slug;
            if (string.IsNullOrEmpty(g.SoftwareId)) g.SoftwareId = r.SoftwareId;
            if (string.IsNullOrEmpty(g.InstallPath)) g.InstallPath = r.InstallPath;
            if (string.IsNullOrEmpty(g.Name)) g.Name = EaCatalog.FriendlyName(r.Slug, r.SoftwareId);
        }

        // 2) Folder scan of every configured/ default install root -> per-game installerdata.xml.
        foreach (var root in InstallRoots())
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in SafeDirs(root))
            {
                var manifest = Path.Combine(dir, "__Installer", "installerdata.xml");
                var (title, contentId) = ReadInstallerData(manifest);
                var key = "path:" + dir.TrimEnd('\\').ToLowerInvariant();
                // Also try to merge into an existing slug/path entry from the IS pass.
                var existing = byKey.Values.FirstOrDefault(v =>
                    !string.IsNullOrEmpty(v.InstallPath) &&
                    string.Equals(v.InstallPath.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                var g = existing ?? Upsert(key, "folder");
                if (existing != null && !g.Source.Contains("folder")) g.Source += "+folder";
                g.InstallPath = dir;
                if (!string.IsNullOrEmpty(contentId) && string.IsNullOrEmpty(g.SoftwareId)) g.SoftwareId = contentId;
                if (string.IsNullOrEmpty(g.Name))
                    g.Name = !string.IsNullOrEmpty(title) ? title : Path.GetFileName(dir);
            }
        }

        // 3) Legacy Origin manifests (.mfst) — content ids for games installed via old Origin.
        foreach (var (contentId, name) in ReadOriginManifests())
        {
            var g = Upsert("sid:" + contentId, "mfst");
            if (string.IsNullOrEmpty(g.SoftwareId)) g.SoftwareId = contentId;
            if (string.IsNullOrEmpty(g.Name)) g.Name = name;
        }

        // 4) Registry uninstall entries published by EA (catches installs the above missed).
        foreach (var r in ReadRegistryGames())
        {
            var key = !string.IsNullOrEmpty(r.InstallPath)
                ? "path:" + r.InstallPath.TrimEnd('\\').ToLowerInvariant()
                : "name:" + r.Name;
            var existing = byKey.Values.FirstOrDefault(v =>
                (!string.IsNullOrEmpty(v.InstallPath) && !string.IsNullOrEmpty(r.InstallPath) &&
                 string.Equals(v.InstallPath.TrimEnd('\\'), r.InstallPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(v.Name) && string.Equals(v.Name, r.Name, StringComparison.OrdinalIgnoreCase)));
            var g = existing ?? Upsert(key, "registry");
            if (existing != null && !g.Source.Contains("registry")) g.Source += "+registry";
            if (string.IsNullOrEmpty(g.Name)) g.Name = r.Name;
            if (string.IsNullOrEmpty(g.InstallPath)) g.InstallPath = r.InstallPath;
            if (string.IsNullOrEmpty(g.Version)) g.Version = r.Version;
        }

        // Finalize: status + friendly-name fallback.
        foreach (var g in byKey.Values)
        {
            if (string.IsNullOrEmpty(g.Name)) g.Name = !string.IsNullOrEmpty(g.Slug) ? g.Slug : "(unknown)";
            bool present = !string.IsNullOrEmpty(g.InstallPath) && Directory.Exists(g.InstallPath);
            g.Status = present ? "installed"
                     : !string.IsNullOrEmpty(g.InstallPath) ? "registered"
                     : "known";
        }

        return byKey.Values
            .OrderByDescending(g => g.Status == "installed")
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ----- sources ----------------------------------------------------------

    /// <summary>Install roots to scan: whatever EA Desktop's machine.ini configures, plus defaults.</summary>
    internal static IEnumerable<string> InstallRoots()
    {
        var roots = new List<string>();
        var configured = ReadMachineIniValue("machine.downloadinplacedir");
        if (!string.IsNullOrWhiteSpace(configured)) roots.Add(configured.Trim());
        roots.AddRange(DefaultInstallRoots);
        return roots.Select(r => r.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string? ReadMachineIniValue(string key)
    {
        try
        {
            if (!File.Exists(MachineIni)) return null;
            foreach (var line in File.ReadLines(MachineIni))
            {
                var i = line.IndexOf('=');
                if (i > 0 && line[..i].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    return line[(i + 1)..];
            }
        }
        catch { /* best effort */ }
        return null;
    }

    private static (string title, string contentId) ReadInstallerData(string path)
    {
        try
        {
            if (!File.Exists(path)) return ("", "");
            var doc = XDocument.Load(path);
            // Namespace-agnostic element lookup (installerdata.xml schema varies by title).
            string First(string local) => doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals(local, StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim() ?? "";
            var title = First("gameTitle");
            var contentId = First("contentID");
            return (title, contentId);
        }
        catch { return ("", ""); }
    }

    private static IEnumerable<(string contentId, string name)> ReadOriginManifests()
    {
        if (!Directory.Exists(OriginLocalContent)) yield break;
        foreach (var dir in SafeDirs(OriginLocalContent))
        {
            string? mfst = null;
            try { mfst = Directory.EnumerateFiles(dir, "*.mfst").FirstOrDefault(); } catch { }
            if (mfst is null) continue;
            string contentId = "";
            try
            {
                var query = File.ReadAllText(mfst);
                // .mfst holds a URL-encoded query string; contentids are in the "id" parameter.
                var idToken = query.Split('&').FirstOrDefault(p => p.StartsWith("id=", StringComparison.OrdinalIgnoreCase));
                if (idToken != null) contentId = Uri.UnescapeDataString(idToken[3..]).Split('@')[0];
            }
            catch { }
            if (string.IsNullOrEmpty(contentId)) contentId = Path.GetFileName(dir);
            yield return (contentId, Path.GetFileName(dir));
        }
    }

    private static IEnumerable<GameInfo> ReadRegistryGames()
    {
        var hives = new (RegistryKey root, string sub)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        };

        foreach (var (root, sub) in hives)
        {
            using var key = root.OpenSubKey(sub);
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(name);
                if (app is null) continue;
                var publisher = app.GetValue("Publisher") as string ?? "";
                var display = app.GetValue("DisplayName") as string ?? "";
                if (string.IsNullOrEmpty(display)) continue;
                bool eaish = publisher.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase)
                             || publisher.Equals("EA", StringComparison.OrdinalIgnoreCase);
                if (!eaish) continue;
                // Exclude the launcher itself — we list games, not the client.
                if (display.Equals("EA app", StringComparison.OrdinalIgnoreCase)
                    || display.Contains("EA Desktop", StringComparison.OrdinalIgnoreCase)
                    || display.Contains("Origin", StringComparison.OrdinalIgnoreCase)) continue;

                yield return new GameInfo
                {
                    Name = display,
                    Version = app.GetValue("DisplayVersion") as string ?? "",
                    InstallPath = (app.GetValue("InstallLocation") as string ?? "").Trim('"'),
                };
            }
        }
    }

    /// <summary>Find the registry UninstallString for an EA game by display name (for `uninstall`).</summary>
    internal static string? FindUninstallString(string displayName)
    {
        var hives = new (RegistryKey root, string sub)[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (root, sub) in hives)
        {
            using var key = root.OpenSubKey(sub);
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(name);
                var display = app?.GetValue("DisplayName") as string ?? "";
                if (display.Equals(displayName, StringComparison.OrdinalIgnoreCase))
                {
                    var s = app!.GetValue("UninstallString") as string;
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            }
        }
        return null;
    }

    // ----- helpers ----------------------------------------------------------

    internal static long DirectorySize(string path)
    {
        try
        {
            return new DirectoryInfo(path)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(f => { try { return f.Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }

    private static IEnumerable<string> SafeDirs(string root)
    {
        try { return Directory.EnumerateDirectories(root); }
        catch { return Array.Empty<string>(); }
    }
}
