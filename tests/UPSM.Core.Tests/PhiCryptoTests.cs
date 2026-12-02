using System.Text;
using UPSM.Core.Crypto;
using Xunit;

namespace UPSM.Core.Tests;

public sealed class PhiCryptoTests
{
    [Fact]
    public void LocalAesString_MatchesPythonReferenceExactly()
    {
        string encKey = PhiCrypto.AesEncryptString("0keyIntroduction");
        Assert.Equal("SrUhnC%2BtHyhrZMyiCN6Msn%2BgkMv3OWXjcpOOTK3%2Fwpg%3D", encKey);

        string encVal = PhiCrypto.AesEncryptString("1");
        Assert.Equal("84nt4CDG41fhF5EXHkVpow%3D%3D", encVal);

        var (decKey, isEnc1) = PhiCrypto.AesDecryptString(encKey);
        Assert.True(isEnc1);
        Assert.Equal("0keyIntroduction", decKey);

        var (decVal, isEnc2) = PhiCrypto.AesDecryptString(encVal);
        Assert.True(isEnc2);
        Assert.Equal("1", decVal);
    }

    [Fact]
    public void LocalAesDecrypt_FallbackUnescapedWhenPlaintext()
    {
        var (val, isEnc) = PhiCrypto.AesDecryptString("Hello%20World");
        Assert.False(isEnc);
        Assert.Equal("Hello World", val);
    }

    [Fact]
    public void CloudAes_RoundTripsBytes()
    {
        byte[] plain = Encoding.UTF8.GetBytes("Phigros Cloud Payload φ 100.00%");
        byte[] cipher = PhiCrypto.EncryptCloudBytes(plain);
        byte[] decoded = PhiCrypto.DecryptCloudBytes(cipher);
        Assert.Equal(plain, decoded);
    }

    [Fact]
    public void DpapiProtector_RoundTripsSessionToken()
    {
        const string token = "test_session_token_abc123XYZ";
        byte[] protectedBytes = CredentialProtector.Protect(token);
        Assert.NotEqual(Encoding.UTF8.GetBytes(token), protectedBytes);
        string unprotected = CredentialProtector.Unprotect(protectedBytes);
        Assert.Equal(token, unprotected);
    }
}
