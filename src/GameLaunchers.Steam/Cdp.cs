using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace GameLaunchers.Steam;

/// <summary>
/// Minimal Chrome DevTools Protocol client for Steam's CEF endpoint. Steam exposes CDP on
/// 127.0.0.1:8080 when the ".cef-enable-remote-debugging" marker exists in the Steam root
/// (read only at startup). The "SharedJSContext" target holds the global SteamClient JS API;
/// Runtime.evaluate runs JS in the client.
/// </summary>
public sealed class Cdp : IAsyncDisposable
{
    public const int Port = 8080;

    /// <summary>
    /// The LOCAL machine's download client id. Every SteamClient.Downloads.* mutation takes
    /// the client id as its LAST argument — the Steam UI passes CurrentViewingRemoteClientID,
    /// which for the local client is "0". Omitting it makes the call a silent NO-OP.
    /// Verified live 2026-11-28.
    /// </summary>
    public const string LocalClient = "0";

    private readonly ClientWebSocket _ws;
    private int _id;

    private Cdp(ClientWebSocket ws) => _ws = ws;

    public static async Task<bool> IsUpAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            await http.GetStringAsync($"http://127.0.0.1:{Port}/json/version");
            return true;
        }
        catch { return false; }
    }

    private static async Task<string> SharedJsContextUrlAsync()
    {
        string json;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            json = await http.GetStringAsync($"http://127.0.0.1:{Port}/json");
        }
        catch (Exception e)
        {
            throw new SteamCtlException(
                $"CDP not reachable on :{Port} ({e.Message}). Enable Steam's debug endpoint first.");
        }

        using var doc = JsonDocument.Parse(json);
        foreach (var t in doc.RootElement.EnumerateArray())
        {
            if (t.TryGetProperty("title", out var title) && title.GetString() == "SharedJSContext"
                && t.TryGetProperty("webSocketDebuggerUrl", out var url))
                return url.GetString()!;
        }
        throw new SteamCtlException("SharedJSContext target not found (is Steam fully started?).");
    }

    public static async Task<Cdp> ConnectAsync()
    {
        var url = await SharedJsContextUrlAsync();
        var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(url), CancellationToken.None);
        return new Cdp(ws);
    }

    /// <summary>Connect, evaluate one expression, disconnect. For fire-and-forget
    /// SteamClient calls (uninstall, run, settings, …).</summary>
    public static async Task<JsonElement> OneAsync(string expression, bool awaitPromise = false)
    {
        await using var c = await ConnectAsync();
        return await c.EvalAsync(expression, awaitPromise);
    }

    /// <summary>Runtime.evaluate and return the JSON value element of the result
    /// (returnByValue). Throws on protocol errors or JS exceptions.</summary>
    public async Task<JsonElement> EvalAsync(string expression, bool awaitPromise = false)
    {
        int mid = ++_id;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("id", mid);
            w.WriteString("method", "Runtime.evaluate");
            w.WriteStartObject("params");
            w.WriteString("expression", expression);
            w.WriteBoolean("returnByValue", true);
            w.WriteBoolean("awaitPromise", awaitPromise);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        await SendRawAsync(ms.ToArray());

        while (true)
        {
            using var doc = JsonDocument.Parse(await ReceiveAsync());
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idEl) || idEl.GetInt32() != mid)
                continue; // event or another response

            if (root.TryGetProperty("error", out var err))
                throw new SteamCtlException("CDP error: " + err.GetRawText());

            var result = root.GetProperty("result");
            if (result.TryGetProperty("exceptionDetails", out var ex))
                throw new SteamCtlException("JS exception: " + ex.GetRawText());

            // result.result.value — clone so it survives the JsonDocument dispose.
            if (result.GetProperty("result").TryGetProperty("value", out var val))
                return val.Clone();
            return default; // undefined
        }
    }

    public async Task<string?> EvalStringAsync(string expression, bool awaitPromise = false)
    {
        var v = await EvalAsync(expression, awaitPromise);
        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Undefined ? null : v.GetRawText();
    }

    private async Task SendRawAsync(byte[] payload) =>
        await _ws.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None);

    private async Task<string> ReceiveAsync()
    {
        var buf = new byte[1 << 16];
        using var ms = new MemoryStream();
        WebSocketReceiveResult r;
        do
        {
            r = await _ws.ReceiveAsync(buf, CancellationToken.None);
            ms.Write(buf, 0, r.Count);
        } while (!r.EndOfMessage);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
        }
        catch { }
        _ws.Dispose();
    }
}
