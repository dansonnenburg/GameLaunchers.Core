using System.Text;

namespace GameLaunchers.Steam;

/// <summary>
/// Minimal Valve KeyValues (text VDF) node: a value is either a string (Leaf) or an ordered
/// child map. Enough to read sku.sis / appmanifest.
/// </summary>
public sealed class KeyValues
{
    public string? Leaf { get; }
    public Dictionary<string, KeyValues> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsLeaf => Leaf is not null;

    private KeyValues() { }
    private KeyValues(string leaf) => Leaf = leaf;

    public KeyValues? this[string key] => Children.TryGetValue(key, out var v) ? v : null;
    public string? Str(string key) => this[key]?.Leaf;

    public static KeyValues Parse(string text)
    {
        int i = 0;
        var root = new KeyValues();
        ParseInto(text, ref i, root);
        return root;
    }

    private static void ParseInto(string s, ref int i, KeyValues node)
    {
        while (true)
        {
            SkipWs(s, ref i);
            if (i >= s.Length || s[i] == '}') { if (i < s.Length) i++; return; }
            var key = ReadToken(s, ref i);
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '{')
            {
                i++; // consume {
                var child = new KeyValues();
                ParseInto(s, ref i, child);
                node.Children[key] = child;
            }
            else
            {
                var val = ReadToken(s, ref i);
                node.Children[key] = new KeyValues(val);
            }
        }
    }

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            { while (i < s.Length && s[i] != '\n') i++; }
            else if (char.IsWhiteSpace(c)) i++;
            else break;
        }
    }

    private static string ReadToken(string s, ref int i)
    {
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == '"')
        {
            i++;
            var sb = new StringBuilder();
            while (i < s.Length && s[i] != '"')
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    i++;
                    sb.Append(s[i] switch { 'n' => '\n', 't' => '\t', '\\' => '\\', '"' => '"', var o => o });
                }
                else sb.Append(s[i]);
                i++;
            }
            i++; // closing quote
            return sb.ToString();
        }
        // bare token
        int start = i;
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{' && s[i] != '}') i++;
        return s[start..i];
    }
}
