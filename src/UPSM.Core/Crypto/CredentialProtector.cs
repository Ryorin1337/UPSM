using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace UPSM.Core.Crypto;

/// <summary>
/// Protects sensitive credentials (TapTap/LeanCloud sessionToken) using Windows DPAPI
/// scoped to the current Windows user account.
/// </summary>
public static class CredentialProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("UPSM-NextGen-SessionToken-v1");

    public static byte[] Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);
        byte[] raw = Encoding.UTF8.GetBytes(plaintext);
        if (OperatingSystem.IsWindows())
        {
            return ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
        }
        return raw;
    }

    public static string Unprotect(byte[] protectedBytes)
    {
        if (protectedBytes is null || protectedBytes.Length == 0)
            return string.Empty;

        byte[] raw = OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser)
            : protectedBytes;
        return Encoding.UTF8.GetString(raw);
    }
}
