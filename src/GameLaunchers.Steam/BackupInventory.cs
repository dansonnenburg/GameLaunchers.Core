namespace GameLaunchers.Steam;

public enum BackupLayout { None, Single, Multi }

public sealed class BackupInfo
{
    public required string Folder { get; init; }
    public required string FolderName { get; init; }
    public string? Name { get; set; }
    public string? AppId { get; set; }
    public BackupLayout Layout { get; set; }
    public int Disks { get; set; }
    public long TotalBytes { get; set; }
    public bool Ok { get; set; } = true;
    public List<string> Problems { get; } = new();

    public string Status => Layout == BackupLayout.None ? "NO sku.sis"
        : Ok ? "OK" : string.Join("; ", Problems);
}

/// <summary>
/// Reads native Steam backups off disk and integrity-checks them against sku.sis (compares
/// each &lt;depot&gt;_depotcache_&lt;N&gt;.csd to the chunkstores manifest). Handles the single
/// layout (sku.sis at the game-folder root) and the older multi(N) layout (Disk_1..Disk_N):
/// there EACH disk's sku.sis carries the full manifest while the .csd files are spread across
/// disks, so we verify the manifest against the UNION of all disk folders.
/// </summary>
public static class BackupInventory
{
    public static BackupInfo Inspect(string folder)
    {
        var info = new BackupInfo { Folder = folder, FolderName = Path.GetFileName(folder.TrimEnd('\\')) };

        var topSku = Path.Combine(folder, "sku.sis");
        if (File.Exists(topSku))
        {
            info.Layout = BackupLayout.Single;
            info.Disks = 1;
            Verify(info, new[] { folder }, new[] { topSku });
            return info;
        }

        var disks = Directory.Exists(folder)
            ? Directory.GetDirectories(folder, "Disk_*")
                .Where(d => File.Exists(Path.Combine(d, "sku.sis")))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();

        if (disks.Count == 0) { info.Layout = BackupLayout.None; info.Ok = false; return info; }

        info.Layout = BackupLayout.Multi;
        info.Disks = disks.Count;
        Verify(info, disks, disks.Select(d => Path.Combine(d, "sku.sis")));
        return info;
    }

    private static void Verify(BackupInfo info, IEnumerable<string> fileDirs, IEnumerable<string> skuPaths)
    {
        // Pool of every .csd across the given folders: filename -> actual size.
        var pool = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in fileDirs)
            foreach (var csd in Directory.EnumerateFiles(dir, "*.csd"))
            {
                var len = new FileInfo(csd).Length;
                pool[Path.GetFileName(csd)] = len;
                info.TotalBytes += len;
            }

        var seen = new HashSet<string>();
        foreach (var skuPath in skuPaths)
        {
            KeyValues sku;
            try { sku = KeyValues.Parse(File.ReadAllText(skuPath)); }
            catch (Exception e) { info.Problems.Add($"unreadable sku.sis ({e.Message})"); info.Ok = false; continue; }

            var root = sku["sku"] ?? sku;
            info.Name ??= root.Str("name");
            info.AppId ??= root["apps"]?["0"]?.Leaf;

            var chunkstores = root["chunkstores"];
            if (chunkstores is null) continue;

            foreach (var (depot, store) in chunkstores.Children)
                foreach (var (n, expected) in store.Children)
                {
                    if (!seen.Add($"{depot}_{n}")) continue; // dedup across disks' identical manifests
                    long want = long.TryParse(expected.Leaf, out var w) ? w : -1;
                    // Steam writes size -1 for depots with no backup payload (DLC/metadata
                    // depots that are "installed" but have nothing to archive) — no .csd is
                    // expected for these, so don't flag them as missing.
                    if (want < 0) continue;
                    var fname = $"{depot}_depotcache_{n}.csd";
                    if (!pool.TryGetValue(fname, out var have))
                    {
                        info.Problems.Add($"missing {fname}");
                        info.Ok = false;
                    }
                    else if (have != want)
                    {
                        info.Problems.Add($"SIZE MISMATCH {fname} ({SteamUtil.Human(have)}/{SteamUtil.Human(want)})");
                        info.Ok = false;
                    }
                }
        }
    }
}
