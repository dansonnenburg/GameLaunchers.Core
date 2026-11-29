using System.Text.Json;

namespace GameLaunchers.Steam;

/// <summary>Accept any pending EULAs for an app — downloads (and a restore's unpack) stay
/// blocked until every EULA is accepted (this is what clicking "I Agree" in the client does).
/// Console-free; shared by install and restore.</summary>
public static class EulaHelper
{
    public static async Task AcceptAsync(Cdp c, long appid)
    {
        string? json;
        try { json = await c.EvalStringAsync($"JSON.stringify(await SteamClient.Apps.LoadEula({appid}))", awaitPromise: true); }
        catch { return; }
        if (string.IsNullOrEmpty(json)) return;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var id = e.TryGetProperty("id", out var idv) ? idv.GetString() : null;
            if (id is null) continue;
            int ver = e.TryGetProperty("version", out var vv) && vv.TryGetInt32(out var v) ? v : 1;
            await c.EvalAsync($"SteamClient.Apps.MarkEulaAccepted({appid},{SteamUtil.JsonLit(id)},{ver})");
        }
    }
}
