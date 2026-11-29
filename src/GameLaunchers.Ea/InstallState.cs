using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GameLaunchers.Ea;

/// <summary>
/// Reads EA Desktop's local install-state database (<c>IS</c>) — the EA analog of
/// Battle.net's <c>product.db</c>. The file is AES-256-CBC encrypted with a key derived
/// from the machine's hardware fingerprint (so it is bound to this PC and needs no login).
///
/// Algorithm (authoritative, per the open-source GameFinder EA handler):
///   hwString = baseboardMfr;baseboardSerial;biosMfr;biosSerial;volSerial;videoPnpId;cpuMfr;cpuId;cpuName;
///   key      = SHA3-256( "allUsersGenericId" + "IS" + lowerhex(SHA1(hwString)) )
///   iv       = first 16 bytes of SHA3-256("allUsersGenericId" + "IS")   (precomputed below)
///   plaintext= AES-256-CBC-decrypt( key, iv, ISfile[64..] )             (first 64 bytes = integrity hash)
///
/// This reader is deliberately <b>self-verifying</b>: if decryption does not yield parseable
/// UTF-8 JSON (e.g. the hardware fingerprint can't be reproduced — notably on multi-GPU rigs
/// where EA's native <c>Win32_VideoController</c> capture differs from ours, or EA rotates the
/// scheme), it returns an empty list rather than garbage, and callers fall back to the
/// registry / manifest / folder detectors. It never writes to EA's files.
/// </summary>
[SupportedOSPlatform("windows")]
public static class InstallState
{
    private const string EaDesktopDataRoot = @"C:\ProgramData\EA Desktop";

    // Precomputed IV = first 16 bytes of SHA3-256("allUsersGenericId" + "IS").
    private static readonly byte[] Iv =
    {
        0x84, 0xef, 0xc4, 0xb8, 0x36, 0x11, 0x9c, 0x20,
        0x41, 0x93, 0x98, 0xc3, 0xf3, 0xf2, 0xbc, 0xef,
    };

    /// <summary>A single install record recovered from the decrypted IS database.</summary>
    internal sealed class IsRecord
    {
        public string SoftwareId { get; init; } = "";
        public string Slug { get; init; } = "";
        public string InstallPath { get; init; } = "";
        public string ExecutablePath { get; init; } = "";
    }

    /// <summary>Locate the encrypted <c>IS</c> file inside one of EA Desktop's hashed data folders.</summary>
    internal static string? FindIsFile()
    {
        if (!Directory.Exists(EaDesktopDataRoot)) return null;
        foreach (var dir in Directory.EnumerateDirectories(EaDesktopDataRoot))
        {
            var candidate = Path.Combine(dir, "IS");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>
    /// Try to read installed games from the decrypted IS database. Returns an empty list
    /// (never throws) if the file is missing or can't be decrypted/parsed on this machine.
    /// </summary>
    internal static IReadOnlyList<IsRecord> TryRead(Action<string>? log = null)
    {
        try
        {
            var path = FindIsFile();
            if (path is null) { log?.Invoke("no IS file found under EA Desktop data root"); return Array.Empty<IsRecord>(); }

            var encrypted = File.ReadAllBytes(path);
            if (encrypted.Length <= 64) return Array.Empty<IsRecord>();

            var json = Decrypt(encrypted, log);
            if (json is null) return Array.Empty<IsRecord>();

            return ParseInstallInfos(json, log);
        }
        catch (Exception ex)
        {
            log?.Invoke($"IS read failed: {ex.Message}");
            return Array.Empty<IsRecord>();
        }
    }

    private static string? Decrypt(byte[] encrypted, Action<string>? log)
    {
        byte[] key;
        try
        {
            key = CreateKey();
        }
        catch (Exception ex)
        {
            log?.Invoke($"hardware-key derivation failed: {ex.Message}");
            return null;
        }

        var cipher = encrypted.AsSpan(64).ToArray(); // skip the 64-byte integrity-hash header

        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = Iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None; // EA zero/scheme-pads itself; we strip below
            using var dec = aes.CreateDecryptor();
            var plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);

            // Trim trailing padding and anything past the final closing brace, then sanity-check.
            var text = Encoding.UTF8.GetString(plain);
            var end = text.LastIndexOf('}');
            if (text.Length == 0 || text[0] != '{' || end < 0)
            {
                log?.Invoke("decrypted bytes are not JSON (hardware fingerprint mismatch?)");
                return null;
            }
            return text[..(end + 1)];
        }
        catch (Exception ex)
        {
            log?.Invoke($"AES decrypt failed: {ex.Message}");
            return null;
        }
    }

    private static IReadOnlyList<IsRecord> ParseInstallInfos(string json, Action<string>? log)
    {
        var result = new List<IsRecord>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("installInfos", out var infos) ||
                infos.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var info in infos.EnumerateArray())
            {
                result.Add(new IsRecord
                {
                    SoftwareId = Str(info, "softwareId"),
                    Slug = Str(info, "baseSlug"),
                    InstallPath = Str(info, "baseInstallPath").Replace('/', '\\'),
                    ExecutablePath = Str(info, "executablePath"),
                });
            }
        }
        catch (JsonException ex)
        {
            log?.Invoke($"IS JSON parse failed: {ex.Message}");
        }
        return result;

        static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
    }

    // ----- hardware-derived key --------------------------------------------

    private static byte[] CreateKey()
    {
        var hw = GenerateHardwareString();
        var sha1Hex = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes(hw))).ToLowerInvariant();
        var keyInput = "allUsersGenericId" + "IS" + sha1Hex;
        return SHA3_256.HashData(Encoding.ASCII.GetBytes(keyInput));
    }

    private static string GenerateHardwareString()
    {
        var sb = new StringBuilder();
        void Field(string? v) { sb.Append(v); sb.Append(';'); }

        Field(Wmi("Win32_BaseBoard", "Manufacturer"));
        Field(Wmi("Win32_BaseBoard", "SerialNumber"));
        Field(Wmi("Win32_BIOS", "Manufacturer"));
        Field(Wmi("Win32_BIOS", "SerialNumber"));
        Field(VolumeSerialNumber());
        Field(Wmi("Win32_VideoController", "PNPDeviceID"));
        Field(Wmi("Win32_Processor", "Manufacturer"));
        Field(Wmi("Win32_Processor", "ProcessorId"));
        Field(Wmi("Win32_Processor", "Name"));
        return sb.ToString();
    }

    private static string Wmi(string className, string property)
    {
        using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {className}");
        foreach (var o in searcher.Get())
        {
            var value = o[property]?.ToString();
            if (!string.IsNullOrEmpty(value)) return value;
        }
        return "";
    }

    private static string VolumeSerialNumber()
    {
        if (GetVolumeInformationW(@"C:\", null!, 0, out var serial, out _, out _, null!, 0))
            return serial.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
        return "";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(
        string rootPathName,
        StringBuilder volumeNameBuffer,
        int volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        StringBuilder fileSystemNameBuffer,
        int fileSystemNameSize);
}
