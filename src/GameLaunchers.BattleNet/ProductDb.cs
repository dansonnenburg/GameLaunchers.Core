using System.Text;

namespace GameLaunchers.BattleNet;

/// <summary>
/// A single product recorded in Battle.net's Agent product.db (protobuf).
/// Only the fields useful for listing/backup are surfaced.
/// </summary>
public sealed record InstalledProduct
{
    public string Uid { get; init; } = "";          // ProductInstall.f1  e.g. "battle.net", "s2"
    public string ProductCode { get; init; } = "";  // ProductInstall.f2  e.g. "bna", "s2"
    public string InstallPath { get; init; } = "";  // settings.f1
    public string Region { get; init; } = "";       // settings.f2  e.g. "us"
    public string Languages { get; init; } = "";    // settings.f6  e.g. "enUS"
    public string Version { get; init; } = "";      // cached.f1.f7 e.g. "2.53.8.17986"
    public string BuildHash { get; init; } = "";    // cached.f1.f12
}

/// <summary>
/// Minimal protobuf wire-format reader plus a parser for the Battle.net
/// product.db layout reverse-engineered from the on-disk file:
///   Database        { repeated ProductInstall install = 1 }
///   ProductInstall  { uid=1, productCode=2, Settings settings=3, Cached cached=4 }
///   Settings        { installPath=1, region=2, languages=6, displayLocale=7 }
///   Cached          { Base base=1 }
///   Base            { version=7, buildHash=12 }
/// </summary>
public static class ProductDb
{
    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Battle.net", "Agent", "product.db");

    public static List<InstalledProduct> Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var list = new List<InstalledProduct>();
        var r = new Reader(bytes, 0, bytes.Length);
        while (!r.AtEnd)
        {
            var (field, wire) = r.ReadTag();
            if (field == 1 && wire == 2)
                list.Add(ParseInstall(r.ReadLenSpan()));
            else
                r.SkipField(wire);
        }
        return list;
    }

    private static InstalledProduct ParseInstall(Reader r)
    {
        string uid = "", code = "", ipath = "", region = "", langs = "", version = "", hash = "";
        while (!r.AtEnd)
        {
            var (f, w) = r.ReadTag();
            switch ((f, w))
            {
                case (1, 2): uid = r.ReadString(); break;
                case (2, 2): code = r.ReadString(); break;
                case (3, 2):
                    var s = r.ReadLenSpan();
                    while (!s.AtEnd)
                    {
                        var (sf, sw) = s.ReadTag();
                        switch ((sf, sw))
                        {
                            case (1, 2): ipath = s.ReadString(); break;
                            case (2, 2): region = s.ReadString(); break;
                            case (6, 2): langs = s.ReadString(); break;
                            default: s.SkipField(sw); break;
                        }
                    }
                    break;
                case (4, 2):
                    var c = r.ReadLenSpan();
                    while (!c.AtEnd)
                    {
                        var (cf, cw) = c.ReadTag();
                        if (cf == 1 && cw == 2)
                        {
                            var b = c.ReadLenSpan();
                            while (!b.AtEnd)
                            {
                                var (bf, bw) = b.ReadTag();
                                switch ((bf, bw))
                                {
                                    case (7, 2): version = b.ReadString(); break;
                                    case (12, 2): hash = b.ReadString(); break;
                                    default: b.SkipField(bw); break;
                                }
                            }
                        }
                        else c.SkipField(cw);
                    }
                    break;
                default: r.SkipField(w); break;
            }
        }
        return new InstalledProduct
        {
            Uid = uid, ProductCode = code, InstallPath = ipath,
            Region = region, Languages = langs, Version = version, BuildHash = hash
        };
    }

    /// <summary>Small struct cursor over a byte range; sub-messages share the backing array.</summary>
    private ref struct Reader
    {
        private readonly byte[] _b;
        private int _pos;
        private readonly int _end;

        public Reader(byte[] b, int start, int end) { _b = b; _pos = start; _end = end; }
        public bool AtEnd => _pos >= _end;

        public (int field, int wire) ReadTag()
        {
            ulong tag = ReadVarint();
            return ((int)(tag >> 3), (int)(tag & 7));
        }

        public ulong ReadVarint()
        {
            ulong result = 0; int shift = 0;
            while (_pos < _end)
            {
                byte x = _b[_pos++];
                result |= (ulong)(x & 0x7f) << shift;
                if ((x & 0x80) == 0) break;
                shift += 7;
            }
            return result;
        }

        public string ReadString()
        {
            int len = (int)ReadVarint();
            var s = Encoding.UTF8.GetString(_b, _pos, len);
            _pos += len;
            return s;
        }

        public Reader ReadLenSpan()
        {
            int len = (int)ReadVarint();
            var sub = new Reader(_b, _pos, _pos + len);
            _pos += len;
            return sub;
        }

        public void SkipField(int wire)
        {
            switch (wire)
            {
                case 0: ReadVarint(); break;
                case 1: _pos += 8; break;
                case 2: int len = (int)ReadVarint(); _pos += len; break;
                case 5: _pos += 4; break;
                default: _pos = _end; break; // unknown/group: stop to stay safe
            }
        }
    }
}
