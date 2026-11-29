using GameLaunchers.Abstractions;

namespace GameLaunchers.Steam;

/// <summary>A user-facing Steam error (message shown without a stack trace). Derives from
/// <see cref="LauncherException"/> so hosts can catch launcher errors uniformly.</summary>
public sealed class SteamCtlException(string message) : LauncherException(message);

/// <summary>Formatting + JSON-literal helpers shared by the Steam library and steam-cli.</summary>
public static class SteamUtil
{
    public static string Human(double n)
    {
        foreach (var u in new[] { "B", "KB", "MB", "GB", "TB" })
        {
            if (n < 1024) return $"{n:0.0}{u}";
            n /= 1024;
        }
        return $"{n:0.0}PB";
    }

    public static string Human(string? s) =>
        double.TryParse(s, out var n) ? Human(n) : (s ?? "?");

    /// <summary>Encode a string as a JSON string literal (incl. surrounding quotes) without
    /// reflection — safe under NativeAOT/full-trim.</summary>
    public static string JsonLit(string s)
    {
        var buf = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buf))
            w.WriteStringValue(s);
        return System.Text.Encoding.UTF8.GetString(buf.WrittenSpan);
    }
}
