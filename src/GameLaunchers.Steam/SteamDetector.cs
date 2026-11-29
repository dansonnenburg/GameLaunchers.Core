using GameLaunchers.Abstractions;

namespace GameLaunchers.Steam;

/// <summary>
/// Enumerates installed Steam games from the local appmanifest files (no client needed).
/// Emits <see cref="LauncherGame"/> with the Steam <c>appid</c> so the native engine can
/// back up/restore by id. Platform label matches GameKeep's "Steam".
/// </summary>
public sealed class SteamDetector : ILauncherDetector
{
    public const string PlatformName = "Steam";

    public string Platform => PlatformName;

    public bool IsInstalled => SteamPaths.IsInstalled;

    public IEnumerable<LauncherGame> DetectInstalled()
    {
        if (!IsInstalled) yield break;

        List<InstalledApp> apps;
        try { apps = InstalledApps.All(); }
        catch { yield break; }

        foreach (var app in apps)
        {
            yield return new LauncherGame(
                Platform: PlatformName,
                Name: app.Name,
                InstallPath: app.InstallPath,
                ExtraPaths: LauncherGame.NoExtraPaths,
                Ids: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["appid"] = app.AppId.ToString(),
                });
        }
    }
}
