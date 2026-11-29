using System.Runtime.InteropServices;
using System.Text.Json;
using GameLaunchers.Abstractions;

namespace GameLaunchers.Steam;

/// <summary>
/// Native Steam backup/restore driven through the running client's own API over CDP — the
/// same path steam-cli's <c>backup</c>/<c>restore</c> commands use, but Console-free and
/// reporting via <see cref="IProgress{T}"/> so GameKeep can host it.
///
/// Backup: <c>SteamClient.Apps.BackupFilesForApp(appid, folder)</c> → Steam's own compressed
/// <c>sku.sis</c> backup (restorable by Steam itself). Restore: drive the install-manager
/// wizard to completion (accept EULAs, step once per poll, stop at CreateApps).
/// </summary>
public sealed partial class SteamNativeBackupEngine : INativeBackupEngine
{
    private readonly double _pollSeconds;

    public SteamNativeBackupEngine(double pollSeconds = 5.0) => _pollSeconds = pollSeconds;

    public string Platform => SteamDetector.PlatformName;

    public BackupCapability Capability =>
        BackupCapability.NativeCompressed | BackupCapability.DeepLinkReinstall;

    public bool CanHandle(LauncherGame game) =>
        string.Equals(game.Platform, Platform, StringComparison.OrdinalIgnoreCase)
        && long.TryParse(game.Id("appid"), out _);

    /// <summary>The native engine can run only when the Steam client is reachable over CDP.
    /// Probed off the calling thread to avoid a UI-thread deadlock on the HTTP continuation.</summary>
    public bool IsAvailable(out string reason)
    {
        if (!SteamPaths.IsInstalled) { reason = "Steam is not installed."; return false; }
        bool up;
        try { up = Task.Run(Cdp.IsUpAsync).GetAwaiter().GetResult(); }
        catch { up = false; }
        if (!up)
        {
            reason = SteamPaths.IsRunning()
                ? "Steam is running but its debug endpoint (CDP :8080) isn't enabled."
                : "Steam client isn't running.";
            return false;
        }
        reason = "";
        return true;
    }

    // ── Backup ────────────────────────────────────────────────────────────────

    public async Task<BackupResult> BackupAsync(
        LauncherGame game, string destinationFolder,
        IProgress<BackupProgressReport>? progress, CancellationToken ct)
    {
        if (!long.TryParse(game.Id("appid"), out var appid))
            return BackupResult.Failure($"No Steam appid for '{game.Name}'.");

        Directory.CreateDirectory(destinationFolder);
        progress?.Report(new($"Starting native Steam backup of {game.Name}…", 0));

        await using var c = await Cdp.ConnectAsync();

        // Status collector fed by RegisterForAppBackupStatus (eError: 20=in-progress, 0=done).
        await c.EvalAsync(
            "void(window.__bk={last:null,done:{},err:{}})," +
            "window.__bkunreg&&window.__bkunreg.unregister&&window.__bkunreg.unregister()," +
            "window.__bkunreg=SteamClient.Apps.RegisterForAppBackupStatus(function(s){" +
            "window.__bk.last=s;if(s.eError===0)window.__bk.done[s.appid]=1;" +
            "else if(s.eError!==20)window.__bk.err[s.appid]=s.eError;})");

        await c.EvalAsync($"void(window.__bk.done[{appid}]=0,delete window.__bk.err[{appid}])");

        var rc = await c.EvalAsync(
            $"SteamClient.Apps.BackupFilesForApp({appid},{SteamUtil.JsonLit(destinationFolder)})", awaitPromise: true);
        if (rc.ValueKind != JsonValueKind.Number || rc.GetInt32() != 0)
            return BackupResult.Failure($"Steam did not start the backup (rc={rc}). Is the app installed?");

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(_pollSeconds), ct);

            var st = await c.EvalStringAsync(
                $"JSON.stringify({{last:window.__bk.last,done:!!window.__bk.done[{appid}]," +
                $"err:window.__bk.err[{appid}]||0}})");
            using var doc = JsonDocument.Parse(st ?? "{}");
            var o = doc.RootElement;
            var last = o.TryGetProperty("last", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;

            if (last.ValueKind == JsonValueKind.Object
                && last.TryGetProperty("appid", out var la) && la.GetInt32() == appid)
            {
                long doneB = ParseLong(Prop(last, "strBytesProcessed"));
                long totB = ParseLong(Prop(last, "strBytesToProcess"));
                int pct = totB > 0 ? (int)Math.Clamp(doneB * 100.0 / totB, 0, 100) : 0;
                progress?.Report(new(
                    $"Backing up {game.Name}… {SteamUtil.Human(doneB)}/{SteamUtil.Human(totB)}",
                    pct, doneB, totB));
            }

            if (o.TryGetProperty("err", out var err) && err.ValueKind == JsonValueKind.Number && err.GetInt32() != 0)
                return BackupResult.Failure($"Steam backup failed (eError={err.GetInt32()}).");

            if (o.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
            {
                string location = LocateProducedBackup(destinationFolder, appid) ?? destinationFolder;
                progress?.Report(new($"Native Steam backup of {game.Name} complete.", 100));
                return BackupResult.Success(location, "Native Steam compressed backup (sku.sis).");
            }
        }
    }

    /// <summary>Steam creates a per-game subfolder under the destination; find the one whose
    /// sku.sis names this appid (newest wins), so the host records the restorable game folder.</summary>
    private static string? LocateProducedBackup(string destinationFolder, long appid)
    {
        try
        {
            var candidates = new List<string> { destinationFolder };
            candidates.AddRange(Directory.GetDirectories(destinationFolder));
            return candidates
                .Where(d => long.TryParse(BackupInventory.Inspect(d).AppId, out var a) && a == appid)
                .OrderByDescending(d => new DirectoryInfo(d).LastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private static string? Prop(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;

    private static long ParseLong(string? s) => long.TryParse(s, out var v) ? v : 0;

    // ── Restore ───────────────────────────────────────────────────────────────

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveType(string rootPath);

    private const uint DRIVE_FIXED = 3;
    // SteamClient install-manager states (k_EInstallMgrState*, from steamui/sp.js).
    private const int StConfig = 7, StEulas = 8, StCreateApps = 9, StFailed = 15, StCanceled = 16;

    public async Task<BackupResult> RestoreAsync(
        LauncherGame game, string backupLocation,
        IProgress<BackupProgressReport>? progress, CancellationToken ct)
    {
        var folder = Path.GetFullPath(backupLocation);
        var root = Path.GetPathRoot(folder);
        if (string.IsNullOrEmpty(root) || GetDriveType(root) != DRIVE_FIXED)
            return BackupResult.Failure(
                $"{folder}: Steam restore needs a LOCAL FIXED drive (network paths → 'Invalid backup path'). Stage it locally first.");

        long.TryParse(BackupInventory.Inspect(folder).AppId, out var appid);
        if (appid <= 0 && long.TryParse(game.Id("appid"), out var gid)) appid = gid;

        progress?.Report(new($"Opening Steam restore for {game.Name}…", 0));
        await using var c = await Cdp.ConnectAsync();

        var found = await c.EvalAsync(
            $"SteamClient.Apps.GetBackupsInFolder({SteamUtil.JsonLit(folder)})", awaitPromise: true);
        bool hasBackup =
            (found.ValueKind == JsonValueKind.Array && found.GetArrayLength() > 0) ||
            (found.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(found.GetString()));
        if (!hasBackup)
            return BackupResult.Failure($"No Steam backup found in {folder} (point at the game folder containing sku.sis).");

        await c.EvalAsync($"SteamClient.Installs.OpenInstallBackup({SteamUtil.JsonLit(folder)})");

        if (!await DriveWizardAsync(c, appid, folderIndex: 0, ct))
            return BackupResult.Failure("Steam restore wizard did not commit (canceled/failed, or stuck awaiting input).");

        progress?.Report(new($"Restore committed — Steam is unpacking {game.Name}…", 50));

        // After the media unpack Steam often auto-pauses and DEQUEUES the app; re-queue +
        // resume with the local client id (or the calls no-op).
        await c.EvalAsync($"SteamClient.Downloads.EnableAllDownloads(true,{Cdp.LocalClient})");
        if (appid > 0)
        {
            await c.EvalAsync($"SteamClient.Downloads.QueueAppUpdate({appid},{Cdp.LocalClient})");
            await c.EvalAsync($"SteamClient.Downloads.ResumeAppUpdate({appid},{Cdp.LocalClient})");
            await AppManifest.WatchUntilSettledAsync(appid, _pollSeconds, $"Restored {game.Name}", progress, ct, graceSec: 30);
        }

        return BackupResult.Success(folder, "Restored via Steam's native backup.");
    }

    /// <summary>Walk Steam's install-manager state machine to commit the restore without UI
    /// clicks: accept EULAs at ShowEULAs(8), click-through ShowConfig(7), stop at CreateApps(9)+.
    /// One step per poll — calling ContinueInstall repeatedly in a tight loop cancels it.</summary>
    private static async Task<bool> DriveWizardAsync(Cdp c, long appid, int folderIndex, CancellationToken ct)
    {
        for (int i = 0; i < 20 && !ct.IsCancellationRequested; i++)
        {
            var mi = await c.EvalAsync("SteamClient.Installs.GetInstallManagerInfo()", awaitPromise: true);
            int state = mi.ValueKind == JsonValueKind.Object && mi.TryGetProperty("eInstallState", out var es)
                ? es.GetInt32() : -1;
            long cur = mi.ValueKind == JsonValueKind.Object && mi.TryGetProperty("currentAppID", out var ca)
                ? ca.GetInt64() : 0;

            if (state >= StCreateApps && state != StFailed && state != StCanceled) return true;
            if (state is StFailed or StCanceled) return false;

            if (state == StEulas)
                await EulaHelper.AcceptAsync(c, appid > 0 ? appid : cur);
            else if (state == StConfig)
                await c.EvalAsync($"SteamClient.Installs.SetInstallFolder({folderIndex})");

            await c.EvalAsync("SteamClient.Installs.ContinueInstall()");
            await Task.Delay(2500, ct);
        }
        return false;
    }
}
