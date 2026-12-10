using System.Security.Cryptography;
using System.Text.Json;

namespace HomeCom.Cli.Auth;

internal static class TokenCipher
{
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int PrefixLength = NonceLength + TagLength;

    internal static byte[] Encrypt<T>(T value, byte[] key, string purpose)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            var result = new byte[PrefixLength + bytes.Length];
            RandomNumberGenerator.Fill(result.AsSpan(0, NonceLength));
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(
                result.AsSpan(0, NonceLength),
                bytes,
                result.AsSpan(PrefixLength),
                result.AsSpan(NonceLength, TagLength),
                System.Text.Encoding.UTF8.GetBytes("HomeCom.Cli v1 " + purpose)
            );
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static T Decrypt<T>(ReadOnlySpan<byte> encrypted, byte[] key, string purpose)
    {
        if (encrypted.Length <= PrefixLength)
            throw new CryptographicException();
        var bytes = new byte[encrypted.Length - PrefixLength];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(
                encrypted[..NonceLength],
                encrypted[PrefixLength..],
                encrypted[NonceLength..PrefixLength],
                bytes,
                System.Text.Encoding.UTF8.GetBytes("HomeCom.Cli v1 " + purpose)
            );
            return JsonSerializer.Deserialize<T>(bytes) ?? throw new CryptographicException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
