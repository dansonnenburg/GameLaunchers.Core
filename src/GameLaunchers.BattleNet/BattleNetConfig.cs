using System.Text.Json;

namespace GameLaunchers.BattleNet;

/// <summary>
/// Reads the "Games" section of %APPDATA%\Battle.net\Battle.net.config, which
/// lists product UIDs the client knows about (including ones actioned in the
/// past but not currently present in product.db, e.g. "s2").
/// </summary>
public static class BattleNetConfig
{
    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Battle.net", "Battle.net.config");

    /// <summary>Returns the ServerUid of each entry under "Games", minus the client itself.</summary>
    public static List<string> ReadKnownGameUids(string path)
    {
        var uids = new List<string>();
        if (!File.Exists(path)) return uids;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("Games", out var games)) return uids;

        foreach (var game in games.EnumerateObject())
        {
            var uid = game.Name;
            if (game.Value.TryGetProperty("ServerUid", out var s) && s.ValueKind == JsonValueKind.String)
                uid = s.GetString() ?? uid;
            if (!string.IsNullOrWhiteSpace(uid) && uid != "battle_net" && uid != "battle.net")
                uids.Add(uid);
        }
        return uids;
    }
}

/// <summary>Maps Battle.net product codes/UIDs to human-readable game names.</summary>
public static class ProductCatalog
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["agent"] = "Battle.net Update Agent",
        ["bna"] = "Battle.net",
        ["battle.net"] = "Battle.net",
        ["battle_net"] = "Battle.net",
        ["s1"] = "StarCraft Remastered",
        ["s2"] = "StarCraft II",
        ["wow"] = "World of Warcraft",
        ["wow_classic"] = "World of Warcraft Classic",
        ["d3"] = "Diablo III",
        ["osi"] = "Diablo II: Resurrected",
        ["fen"] = "Diablo IV",
        ["anbs"] = "Diablo Immortal",
        ["d2"] = "Diablo II",
        ["pro"] = "Overwatch 2",
        ["zeus"] = "Overwatch",
        ["w3"] = "Warcraft III: Reforged",
        ["w3t"] = "Warcraft III",
        ["hero"] = "Heroes of the Storm",
        ["hsb"] = "Hearthstone",
        ["gryphon"] = "Hearthstone",
        ["wlby"] = "Warcraft Rumble",
        ["rtro"] = "Blizzard Arcade Collection",
        ["viper"] = "Call of Duty: Black Ops 4",
        ["odin"] = "Call of Duty: Modern Warfare",
        ["lazarus"] = "Call of Duty: MW2 Campaign Remastered",
        ["fore"] = "Call of Duty: Vanguard",
        ["auks"] = "Call of Duty: Black Ops Cold War",
        ["zeus_beta"] = "Overwatch (Beta)",
    };

    public static string FriendlyName(string codeOrUid)
    {
        if (Names.TryGetValue(codeOrUid, out var n)) return n;
        // UIDs are sometimes the code plus a region/suffix, e.g. "s2_enus".
        var baseKey = codeOrUid.Split('_')[0];
        if (Names.TryGetValue(baseKey, out var n2)) return n2;
        return codeOrUid; // honest fallback: show the raw code
    }

    // UI icon-path slugs (e.g. resources/<slug>/…) -> product.db product codes.
    // Slugs are locale-independent, so keying identity on them is more stable than
    // matching localized display names.
    private static readonly Dictionary<string, string> SlugToCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["overwatch"] = "pro",
        ["starcraft1"] = "s1",
        ["starcraft2"] = "s2",
        ["warcraft3"] = "w3",
        ["worldofwarcraft"] = "wow",
        ["diablo3"] = "d3",
        ["diablo2"] = "osi",
        ["diablo4"] = "fen",
        ["diabloimmortal"] = "anbs",
        ["hearthstone"] = "hsb",
        ["heroesofthestorm"] = "hero",
        ["warcraftrumble"] = "wlby",
    };

    /// <summary>Resolve a UI slug to a product.db product code, or return the slug unchanged.</summary>
    public static string CodeForSlug(string slug) =>
        string.IsNullOrEmpty(slug) ? ""
        : SlugToCode.TryGetValue(slug, out var c) ? c
        : slug;
}
