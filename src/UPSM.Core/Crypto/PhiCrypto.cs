using System.Security.Cryptography;
using System.Text;

namespace UPSM.Core.Crypto;

/// <summary>
/// Handles AES-256-CBC encryption/decryption for both local Phigros PlayerPrefs XML
/// and Phigros Cloud Save (.save ZIP entries).
/// </summary>
public static class PhiCrypto
{
    public static readonly byte[] LocalAesKey = Convert.FromHexString(
        "627ff1942185e011c815e81e639b9a00001c766b826c29bd96578589f19a6fd6");

    public static readonly byte[] LocalAesIv = Convert.FromHexString(
        "be56167f83da3befeff81861a5c5f3cd");

    public static readonly byte[] CloudAesKey = Convert.FromBase64String(
        "6Jaa0qVAJZuXkZCLiOa/Ax5tIZVu+taKUN1V1nqwkks=");

    public static readonly byte[] CloudAesIv = Convert.FromBase64String(
        "Kk/wisgNYwcAV8WVGMgyUw==");

    public static byte[] DecryptLocalBytes(ReadOnlySpan<byte> cipherBytes)
    {
        if (cipherBytes.IsEmpty) return Array.Empty<byte>();
        return DecryptAesCbc(cipherBytes, LocalAesKey, LocalAesIv);
    }

    public static byte[] EncryptLocalBytes(ReadOnlySpan<byte> plainBytes)
    {
        if (plainBytes.IsEmpty) return Array.Empty<byte>();
        return EncryptAesCbc(plainBytes, LocalAesKey, LocalAesIv);
    }

    public static byte[] DecryptCloudBytes(ReadOnlySpan<byte> cipherBytes)
    {
        if (cipherBytes.IsEmpty) return Array.Empty<byte>();
        return DecryptAesCbc(cipherBytes, CloudAesKey, CloudAesIv);
    }

    public static byte[] EncryptCloudBytes(ReadOnlySpan<byte> plainBytes)
    {
        if (plainBytes.IsEmpty) return Array.Empty<byte>();
        return EncryptAesCbc(plainBytes, CloudAesKey, CloudAesIv);
    }

    public static (string Value, bool IsEncrypted) AesDecryptString(string? dataStr)
    {
        if (string.IsNullOrEmpty(dataStr))
            return (string.Empty, false);

        string unescaped = Uri.UnescapeDataString(dataStr);
        try
        {
            byte[] rawBytes = Convert.FromBase64String(unescaped);
            byte[] decrypted = DecryptLocalBytes(rawBytes);
            return (Encoding.UTF8.GetString(decrypted), true);
        }
        catch
        {
            return (unescaped, false);
        }
    }

    public static string AesEncryptString(string? dataStr)
    {
        if (string.IsNullOrEmpty(dataStr))
            return string.Empty;

        byte[] encrypted = EncryptLocalBytes(Encoding.UTF8.GetBytes(dataStr));
        string b64 = Convert.ToBase64String(encrypted);
        return UrlQuoteStrict(b64);
    }

    /// <summary>
    /// Matches Python's urllib.parse.quote(s, safe="").replace("/", "%2F").
    /// </summary>
    public static string UrlQuoteStrict(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return Uri.EscapeDataString(value).Replace("/", "%2F");
    }

    private static byte[] DecryptAesCbc(ReadOnlySpan<byte> cipherBytes, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.KeySize = 256;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = key;
        aes.IV = iv;

        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipherBytes.ToArray(), 0, cipherBytes.Length);
    }

    private static byte[] EncryptAesCbc(ReadOnlySpan<byte> plainBytes, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.KeySize = 256;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = key;
        aes.IV = iv;

        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plainBytes.ToArray(), 0, plainBytes.Length);
    }
}
