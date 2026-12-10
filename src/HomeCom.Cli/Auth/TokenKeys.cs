using System.Security.Cryptography;
using Latchkey;

namespace HomeCom.Cli.Auth;

internal sealed class TokenKeys(Func<string, string?> environment)
{
    private const string KeyName = "token-encryption-v1";
    private const int KeySize = 32;

    private static ILatchkey OsStore() => LatchkeyFactory.Create("com.github.chrisahx.homecom-cli");

    internal bool UsesExternalKey => environment("HOMECOM_ENCRYPTION_KEY") is not null;

    internal byte[] Load(bool external, bool create = false)
    {
        try
        {
            var key = external ? ExternalKey() : LoadNative(create);
            if (key?.Length == KeySize)
                return key;
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Unavailable();
        }
        throw Unavailable();
    }

    internal static void DeleteNative()
    {
        try
        {
            OsStore().Delete(KeyName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new LoginRequiredException(
                "Could not remove the key from the OS credential store. Unlock the store and retry logout."
            );
        }
    }

    private byte[]? ExternalKey() =>
        environment("HOMECOM_ENCRYPTION_KEY") is { } key ? Convert.FromBase64String(key) : null;

    private static byte[]? LoadNative(bool create)
    {
        var store = OsStore();
        var existing = store.GetBytes(KeyName);
        if (existing is not null || !create)
            return existing;

        var key = RandomNumberGenerator.GetBytes(KeySize);
        try
        {
            store.Set(KeyName, key);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    private static LoginRequiredException Unavailable() =>
        new(
            "The token encryption key is unavailable. Unlock the OS credential store, supply the original HOMECOM_ENCRYPTION_KEY, or use HOMECOM_ACCESS_TOKEN for a stateless run."
        );
}
