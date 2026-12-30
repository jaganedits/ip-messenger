using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace IPMessenger;

/// <summary>Another person's public key and the ciphers their app supports.</summary>
public record PeerKey(RSA Rsa, uint Capa);

/// <summary>
/// The IPMsg encrypted message format, RSA-2048 + AES-256 only: "capa:encryptedAesKey:encryptedText:signature".
/// Older ciphers the original still knows (RSA-1024, Blowfish) are refused on purpose.
/// </summary>
public static partial class Crypto
{
    public const uint FileCapa = Aes256 | PacketNoIv;

    const uint Rsa2048 = 0x4, Aes256 = 0x100000, PacketNoIv = 0x800000, Base64 = 0x1000000,
               SignSha1 = 0x20000000, SignSha256 = 0x40000000;
    public const uint Capa = Rsa2048 | Aes256 | PacketNoIv | Base64 | SignSha1 | SignSha256;

    /// <summary>This Windows user's private key. Windows keeps it in its own key store; it cannot be exported.</summary>
    public static RSA LoadOrCreateKey()
    {
        const string name = "IPMessenger";
        if (CngKey.Exists(name)) return new RSACng(CngKey.Open(name));
        var size = new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None);
        return new RSACng(CngKey.Create(CngAlgorithm.Rsa, name, new CngKeyCreationParameters { Parameters = { size } }));
    }

    // --- Names carry a fingerprint of the key, "user-<0123456789abcdef>", so nobody can use your name with another key.

    [GeneratedRegex("-<([0-9a-fA-F]{16})>$")]
    private static partial Regex NameSuffix();

    public static string PlainName(string user) => NameSuffix().Replace(user, "");
    public static bool HasFingerprint(string user) => NameSuffix().IsMatch(user);
    public static string SignedName(string user, RSA key) => $"{user}-<{Fingerprint(key)}>";
    public static bool Matches(string user, RSA key) =>
        NameSuffix().Match(user) is not { Success: true } m
        || m.Groups[1].Value.Equals(Fingerprint(key), StringComparison.OrdinalIgnoreCase);

    static string Fingerprint(RSA key)
    {
        // SHA-1 is fixed by the protocol; the original hashes the little-endian modulus and reverses the digest.
        var modulus = key.ExportParameters(false).Modulus!;
        Array.Reverse(modulus);
        var hash = SHA1.HashData(modulus);
        Array.Reverse(hash);
        var folded = new byte[8];
        for (var i = 0; i < hash.Length; i++) folded[i % 8] ^= hash[i];
        return Convert.ToHexStringLower(folded);
    }

    // --- Public key exchange: "capa:exponent-modulus" in hex

    public static string PublicKeyText(RSA key)
    {
        var p = key.ExportParameters(false);
        return $"{Capa:X}:{Convert.ToHexString(p.Exponent!).TrimStart('0')}-{Convert.ToHexStringLower(p.Modulus!)}";
    }

    public static PeerKey? ParsePublicKey(string text)
    {
        var parts = text.Split(':', '-');
        if (parts.Length < 3
            || !uint.TryParse(parts[0], NumberStyles.HexNumber, null, out var capa)
            || !uint.TryParse(parts[1], NumberStyles.HexNumber, null, out var e) || e < 3 || e % 2 == 0
            || parts[2].Length != 512) return null;
        const uint needed = Rsa2048 | Aes256;
        if ((capa & needed) != needed || (capa & (SignSha1 | SignSha256)) == 0) return null;
        try
        {
            var exponent = Convert.FromHexString(e.ToString("X8")).SkipWhile(b => b == 0).ToArray();
            return new PeerKey(RSA.Create(new RSAParameters { Exponent = exponent, Modulus = Convert.FromHexString(parts[2]) }), capa);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return null; }
    }

    // --- Messages

    public static string Seal(string text, uint packetNo, Encoding encoding, PeerKey to, RSA me)
    {
        var capa = Rsa2048 | Aes256 | (to.Capa & (PacketNoIv | Base64))
                   | ((to.Capa & SignSha256) != 0 ? SignSha256 : SignSha1);
        var plain = encoding.GetBytes(text.ReplaceLineEndings("\n") + "\0");
        using var aes = Aes.Create(); // new random 256-bit key for every message
        var sealedKey = to.Rsa.Encrypt(aes.Key, RSAEncryptionPadding.Pkcs1);
        var body = aes.EncryptCbc(plain, Iv(capa, packetNo));
        var sign = me.SignData(plain, HashOf(capa), RSASignaturePadding.Pkcs1);
        return $"{capa:X}:{ToText(sealedKey, capa)}:{ToText(body, capa)}:{ToText(sign, capa)}";
    }

    /// <summary>
    /// Decrypts and checks the signature. Null for every kind of failure, without saying which:
    /// an attacker must not learn whether decryption or the signature failed.
    /// </summary>
    public static string? Open(string sealedText, uint packetNo, Encoding encoding, PeerKey from, RSA me)
    {
        var parts = sealedText.Split(':');
        const uint needed = Rsa2048 | Aes256;
        if (parts.Length < 4 || !uint.TryParse(parts[0], NumberStyles.HexNumber, null, out var capa)
            || (capa & needed) != needed || (capa & (SignSha1 | SignSha256)) == 0) return null;
        try
        {
            using var aes = Aes.Create();
            aes.Key = me.Decrypt(FromText(parts[1], capa), RSAEncryptionPadding.Pkcs1);
            var plain = aes.DecryptCbc(FromText(parts[2], capa), Iv(capa, packetNo));
            if (!from.Rsa.VerifyData(plain, FromText(parts[3], capa), HashOf(capa), RSASignaturePadding.Pkcs1)) return null;
            return encoding.GetString(plain).TrimEnd('\0'); // may still hold "text\0file list"
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return null; }
    }

    static HashAlgorithmName HashOf(uint capa) => (capa & SignSha256) != 0 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1;

    static byte[] Iv(uint capa, uint packetNo)
    {
        var iv = new byte[16];
        if ((capa & PacketNoIv) != 0) Encoding.ASCII.GetBytes(packetNo.ToString(), iv);
        return iv;
    }

    static string ToText(byte[] data, uint capa) => (capa & Base64) != 0 ? Convert.ToBase64String(data) : Convert.ToHexString(data);
    static byte[] FromText(string text, uint capa) => (capa & Base64) != 0 ? Convert.FromBase64String(text) : Convert.FromHexString(text);
}
