using GameLaunchers.Abstractions;

namespace GameLaunchers.Ea;

/// <summary>
/// Enumerates installed EA app / Origin games using the four-source layered detector
/// (<see cref="GameDetection.Gather"/>): the encrypted <c>IS</c> database (self-verifying,
/// hardware-keyed), folder/<c>installerdata.xml</c>, legacy Origin <c>.mfst</c>, and the
/// registry. File payload stays with GameKeep's ZIP; this contributes names, the
/// <c>offerId</c>, and an <c>origin2://</c> deep link. Platform label matches GameKeep's
/// "EA Games".
/// </summary>
public sealed class EaDetector : ILauncherDetector
{
    public const string PlatformName = "EA Games";

    public string Platform => PlatformName;

    /// <summary>EA Desktop or legacy Origin program data present.</summary>
    public bool IsInstalled =>
        Directory.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EA Desktop"))
        || Directory.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Origin"));

    public IEnumerable<LauncherGame> DetectInstalled()
    {
        List<GameInfo> games;
        try { games = GameDetection.Gather(); }
        catch { yield break; }

        foreach (var g in games)
        {
            // Only games with a real install folder are backup candidates.
            if (string.IsNullOrWhiteSpace(g.InstallPath) || !Directory.Exists(g.InstallPath)) continue;

            yield return new LauncherGame(
                Platform: PlatformName,
                Name: string.IsNullOrWhiteSpace(g.Name) ? g.Slug : g.Name,
                InstallPath: g.InstallPath,
                ExtraPaths: LauncherGame.NoExtraPaths,
                Ids: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["offerId"] = g.SoftwareId,
                    ["slug"] = g.Slug,
                });
        }
    }

    /// <summary>origin2:// deep links handled by the EA app.</summary>
    public static string DownloadUri(string offerId) => EaCatalog.DownloadUri(offerId);
    public static string LaunchUri(string offerId) => EaCatalog.LaunchUri(offerId);
}
