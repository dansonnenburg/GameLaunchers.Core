using System.Globalization;

namespace GameLaunchers.Ea;

/// <summary>
/// Friendly-name helpers and EA App (<c>origin2://</c>) deep-link builders. EA keys its games
/// by <c>offerId</c> (a content id like <c>Origin.OFR.50.0001234</c>) and a URL slug. We can't
/// enumerate EA's whole catalog offline, so resolution prefers the offerId/slug discovered by
/// the local detectors and otherwise accepts a raw offerId. Unknown games fall back to opening
/// the EA App library.
/// </summary>
public static class EaCatalog
{
    // Pretty names for common slugs the detectors surface. Extend freely; it is cosmetic only.
    private static readonly Dictionary<string, string> SlugNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["apex"] = "Apex Legends",
        ["apex-legends"] = "Apex Legends",
        ["battlefield-2042"] = "Battlefield 2042",
        ["battlefield-v"] = "Battlefield V",
        ["battlefield-1"] = "Battlefield 1",
        ["the-sims-4"] = "The Sims 4",
        ["sims4"] = "The Sims 4",
        ["dragon-age-the-veilguard"] = "Dragon Age: The Veilguard",
        ["dragon-age-inquisition"] = "Dragon Age: Inquisition",
        ["mass-effect-legendary-edition"] = "Mass Effect Legendary Edition",
        ["need-for-speed-heat"] = "Need for Speed Heat",
        ["need-for-speed-unbound"] = "Need for Speed Unbound",
        ["star-wars-jedi-fallen-order"] = "STAR WARS Jedi: Fallen Order",
        ["star-wars-jedi-survivor"] = "STAR WARS Jedi: Survivor",
        ["ea-sports-fc-25"] = "EA SPORTS FC 25",
        ["madden-nfl-25"] = "Madden NFL 25",
        ["titanfall2"] = "Titanfall 2",
        ["it-takes-two"] = "It Takes Two",
    };

    /// <summary>Best human-readable name from a slug (preferred) or an offerId.</summary>
    public static string FriendlyName(string? slug, string? softwareId)
    {
        if (!string.IsNullOrEmpty(slug))
        {
            if (SlugNames.TryGetValue(slug, out var pretty)) return pretty;
            return TitleCaseSlug(slug);
        }
        return string.IsNullOrEmpty(softwareId) ? "" : softwareId;
    }

    private static string TitleCaseSlug(string slug)
    {
        var words = slug.Replace('_', '-').Split('-', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select(w =>
            w.Length <= 3 ? w.ToUpperInvariant()
                          : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w)));
    }

    /// <summary>
    /// Resolve a user query (game name, slug, or raw offerId) to a detected game. Returns the
    /// matched <see cref="GameInfo"/>, or null when the query looks like a raw offerId we should
    /// pass straight through to EA.
    /// </summary>
    public static GameInfo? Resolve(string query, IReadOnlyList<GameInfo> games)
    {
        var q = query.Trim();

        // Exact offerId / slug match first.
        var hit = games.FirstOrDefault(g =>
            g.SoftwareId.Equals(q, StringComparison.OrdinalIgnoreCase) ||
            g.Slug.Equals(q, StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit;

        // Name match: exact, then contains.
        hit = games.FirstOrDefault(g => g.Name.Equals(q, StringComparison.OrdinalIgnoreCase))
           ?? games.FirstOrDefault(g => g.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        return hit;
    }

    /// <summary>True if the string looks like an EA content/offer id we can hand to origin2://.</summary>
    public static bool LooksLikeOfferId(string s) =>
        s.StartsWith("Origin.OFR", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("OFB-EAST", StringComparison.OrdinalIgnoreCase) ||
        (s.Length >= 6 && s.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'));

    // ----- origin2:// deep links (handled by the EA App) --------------------

    public static string LaunchUri(string offerId) => $"origin2://game/launch?offerIds={Uri.EscapeDataString(offerId)}";
    public static string DownloadUri(string offerId) => $"origin2://game/download?offerIds={Uri.EscapeDataString(offerId)}";
    public const string LibraryUri = "origin2://library/open";
}
