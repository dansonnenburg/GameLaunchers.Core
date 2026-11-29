using GameLaunchers.Abstractions;

namespace GameLaunchers.BattleNet;

/// <summary>
/// Enumerates installed Blizzard/Battle.net games from the client's offline
/// <c>product.db</c> (protobuf) — no login. The file payload is left to GameKeep's ZIP
/// engine; this contributes richer ids (<c>uid</c>/<c>productCode</c>), friendly names, and
/// a <c>battlenet://</c> deep link for reinstall. Platform label matches GameKeep's "Blizzard".
/// </summary>
public sealed class BattleNetDetector : ILauncherDetector
{
    public const string PlatformName = "Blizzard";

    public string Platform => PlatformName;

    public bool IsInstalled => File.Exists(ProductDb.DefaultPath);

    /// <summary>The Battle.net client/agent rows, which are not games.</summary>
    private static bool IsClient(string uid) =>
        uid is "agent" or "bna" or "battle.net" or "battle_net";

    public IEnumerable<LauncherGame> DetectInstalled()
    {
        if (!IsInstalled) yield break;

        List<InstalledProduct> products;
        try { products = ProductDb.Read(ProductDb.DefaultPath); }
        catch { yield break; }

        foreach (var p in products)
        {
            if (IsClient(p.Uid)) continue;
            string path = p.InstallPath.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;

            string name = ProductCatalog.FriendlyName(
                !string.IsNullOrEmpty(p.ProductCode) ? p.ProductCode : p.Uid);

            yield return new LauncherGame(
                Platform: PlatformName,
                Name: string.IsNullOrWhiteSpace(name) ? p.Uid : name,
                InstallPath: path,
                ExtraPaths: LauncherGame.NoExtraPaths,
                Ids: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["uid"] = p.Uid,
                    ["productCode"] = p.ProductCode,
                });
        }
    }

    /// <summary>Open the Battle.net client to the product's page for a one-click reinstall.</summary>
    public static string ReinstallUri(string uid) => $"battlenet://{uid}";
}
