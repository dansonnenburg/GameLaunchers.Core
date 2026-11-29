namespace GameLaunchers.Abstractions;

/// <summary>
/// What a launcher's native backup can actually do, so a host (GameKeep) can decide
/// whether a native backup is worth preferring over its own ZIP engine.
/// <list type="bullet">
/// <item><see cref="FolderCopy"/> — the "native" backup is just a verified copy of the
/// install folder (Battle.net / EA / Epic): the same bytes GameKeep's ZIP already
/// captures, so the value is richer detection + a launcher manifest, not a new format.</item>
/// <item><see cref="NativeCompressed"/> — a real, launcher-restorable compressed archive
/// produced by the launcher itself (Steam's <c>sku.sis</c> backup over CDP).</item>
/// <item><see cref="DeepLinkReinstall"/> — the launcher can re-acquire/reinstall the title
/// from a protocol link (<c>steam://</c>, <c>battlenet://</c>, <c>origin2://</c>).</item>
/// </list>
/// </summary>
[Flags]
public enum BackupCapability
{
    None = 0,
    FolderCopy = 1,
    NativeCompressed = 2,
    DeepLinkReinstall = 4,
}

/// <summary>
/// One installed game as a launcher reports it. <see cref="Ids"/> carries launcher-specific
/// identifiers (Steam <c>appid</c>, Battle.net <c>uid</c>/<c>productCode</c>, EA <c>offerId</c>,
/// Epic <c>appName</c>/<c>catalogItemId</c>) so a host can round-trip to the launcher for
/// native backup, restore, or deep-link reinstall.
/// </summary>
public sealed record LauncherGame(
    string Platform,
    string Name,
    string InstallPath,
    IReadOnlyList<string> ExtraPaths,
    IReadOnlyDictionary<string, string> Ids)
{
    public static readonly IReadOnlyList<string> NoExtraPaths = Array.Empty<string>();

    public string? Id(string key) => Ids.TryGetValue(key, out var v) ? v : null;
}

/// <summary>
/// Launcher-agnostic progress from a native backup/restore. A host maps this onto its own
/// progress type (GameKeep: <c>BackupProgress</c>). All numeric fields are optional so an
/// engine that only knows a status line still reports usefully.
/// </summary>
public sealed record BackupProgressReport(
    string Status,
    int? Percent = null,
    long? BytesDone = null,
    long? BytesTotal = null,
    double? BytesPerSec = null);

/// <summary>Outcome of a native backup/restore.</summary>
public sealed record BackupResult(bool Ok, string? Location, string? Message = null)
{
    public static BackupResult Success(string location, string? message = null) => new(true, location, message);
    public static BackupResult Failure(string message) => new(false, null, message);
}

/// <summary>A user-facing launcher error: the message is safe to show without a stack trace.</summary>
public class LauncherException(string message) : Exception(message);

/// <summary>Enumerates the games a launcher currently has installed on this machine.</summary>
public interface ILauncherDetector
{
    /// <summary>Stable platform label, matching GameKeep's <c>GameItem.Platform</c>
    /// (e.g. "Steam", "Blizzard", "EA Games", "Epic Games").</summary>
    string Platform { get; }

    /// <summary>True when this launcher is present on the machine at all (so a host can skip
    /// an absent launcher cheaply before enumerating).</summary>
    bool IsInstalled { get; }

    /// <summary>Installed games with install path and launcher ids. Never throws for a merely
    /// absent launcher — returns empty.</summary>
    IEnumerable<LauncherGame> DetectInstalled();
}

/// <summary>
/// A launcher's native backup/restore. GameKeep prefers this over its ZIP engine when
/// <see cref="CanHandle"/> and <see cref="IsAvailable"/> both hold, and falls back to ZIP
/// otherwise — the engine must never block or corrupt on an unavailable launcher.
/// </summary>
public interface INativeBackupEngine
{
    /// <summary>Platform this engine backs up, matching <see cref="ILauncherDetector.Platform"/>.</summary>
    string Platform { get; }

    BackupCapability Capability { get; }

    /// <summary>True when this engine owns backups for the given game (platform + any
    /// per-game requirement, e.g. a resolvable launcher id).</summary>
    bool CanHandle(LauncherGame game);

    /// <summary>Whether the engine can run right now (e.g. the Steam client is reachable over
    /// CDP). <paramref name="reason"/> explains a false so the host can log the ZIP fallback.</summary>
    bool IsAvailable(out string reason);

    /// <summary>Produce a native backup of <paramref name="game"/> under
    /// <paramref name="destinationFolder"/>. Returns the backup location on success.</summary>
    Task<BackupResult> BackupAsync(
        LauncherGame game, string destinationFolder,
        IProgress<BackupProgressReport>? progress, CancellationToken ct);

    /// <summary>Restore a native backup previously produced by this engine.
    /// <paramref name="backupLocation"/> is the folder/archive recorded at backup time.</summary>
    Task<BackupResult> RestoreAsync(
        LauncherGame game, string backupLocation,
        IProgress<BackupProgressReport>? progress, CancellationToken ct);
}
