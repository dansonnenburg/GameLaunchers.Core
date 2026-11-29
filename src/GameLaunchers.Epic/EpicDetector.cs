using System.Text.Json;
using GameLaunchers.Abstractions;

namespace GameLaunchers.Epic;

/// <summary>
/// Enumerates installed Epic Games from the launcher's own first-party manifests
/// (<c>%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item</c>, JSON). This is the
/// reliable, dependency-free source GameKeep already uses; the <c>legendary</c> CLI that
/// epic-cli wraps is an optional enrichment, not required here. File payload stays with
/// GameKeep's ZIP; this contributes the <c>appName</c>/<c>catalogItemId</c> ids. Platform
/// label matches GameKeep's "Epic Games".
/// </summary>
public sealed class EpicDetector : ILauncherDetector
{
    public const string PlatformName = "Epic Games";

    public string Platform => PlatformName;

    private static string ManifestsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Epic", "EpicGamesLauncher", "Data", "Manifests");

    public bool IsInstalled => Directory.Exists(ManifestsDir);

    public IEnumerable<LauncherGame> DetectInstalled()
    {
        if (!IsInstalled) yield break;

        string[] items;
        try { items = Directory.GetFiles(ManifestsDir, "*.item"); }
        catch { yield break; }

        foreach (var file in items)
        {
            LauncherGame? game = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                string? name = Str(root, "DisplayName");
                string? location = Str(root, "InstallLocation");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(location) || !Directory.Exists(location))
                    continue;

                game = new LauncherGame(
                    Platform: PlatformName,
                    Name: name,
                    InstallPath: location,
                    ExtraPaths: LauncherGame.NoExtraPaths,
                    Ids: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["appName"] = Str(root, "AppName") ?? "",
                        ["catalogItemId"] = Str(root, "CatalogItemId") ?? "",
                    });
            }
            catch { /* skip an unreadable manifest */ }

            if (game is not null) yield return game;
        }
    }

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Open the Epic launcher to a title (for reinstall) by its catalog namespace:id.</summary>
    public static string ReinstallUri(string namespaceId, string catalogItemId, string appName) =>
        $"com.epicgames.launcher://apps/{namespaceId}%3A{catalogItemId}%3A{appName}?action=install";
}
