using System.Security.Cryptography;
using HomeCom.Cli.Storage;
using Latchkey;

namespace HomeCom.Cli.Auth;

internal interface INativeTokenKeyStore
{
    byte[]? Read();
    void Write(byte[] key);
    void Delete();
}

internal sealed class NativeTokenKeyStore : INativeTokenKeyStore
{
    private const string KeyName = "token-encryption-v1";

    private static ILatchkey Store() => LatchkeyFactory.Create("com.github.chrisahx.homecom-cli");

    public byte[]? Read() => Store().GetBytes(KeyName);

    public void Write(byte[] key) => Store().Set(KeyName, key);

    public void Delete() => Store().Delete(KeyName);
}

internal sealed record SelectedKey(KeyProvider Provider, string? Location, byte[] Bytes);

internal sealed class TokenKeys(
    LocalStore store,
    Func<string, string?> environment,
    INativeTokenKeyStore? native = null
)
{
    private readonly INativeTokenKeyStore _native = native ?? new NativeTokenKeyStore();
    private readonly FileTokenKeys _files = new(store, environment);
    internal bool UsesExternalKey => environment("HOMECOM_ENCRYPTION_KEY") is not null;

    internal SelectedKey Select()
    {
        if (UsesExternalKey)
            return new(KeyProvider.External, null, External());
        var orphan = _files.LoadExisting();
        if (orphan is not null)
            return new(KeyProvider.File, _files.LocationId, orphan);
        var key = TryNative();
        return key is not null
            ? new(KeyProvider.Native, null, key)
            : new(KeyProvider.File, _files.LocationId, _files.Load(create: true));
    }

    internal void CheckOverride(KeyProvider provider)
    {
        Validate(provider);
        if (UsesExternalKey && provider != KeyProvider.External)
            throw new LoginRequiredException(
                "Log out and log in again before switching encryption key providers."
            );
    }

    internal byte[] Load(KeyProvider provider, string? location)
    {
        Validate(provider);
        if (provider == KeyProvider.File)
        {
            _files.ValidateLocation(location);
            return _files.Load(create: false);
        }
        if (provider == KeyProvider.External)
            return External();
        try
        {
            return RequireKey(_native.Read());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Unavailable();
        }
    }

    internal void Delete(KeyProvider provider, string? location)
    {
        Validate(provider);
        if (provider == KeyProvider.File)
            _files.Delete(location);
        else if (provider == KeyProvider.Native)
        {
            try
            {
                _native.Delete();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw Unavailable();
            }
        }
    }

    private byte[]? TryNative()
    {
        byte[]? generated = null;
        try
        {
            var existing = _native.Read();
            if (existing is not null)
                return RequireKey(existing);
            generated = RandomNumberGenerator.GetBytes(32);
            _native.Write(generated);
            var verified = RequireKey(_native.Read());
            if (!CryptographicOperations.FixedTimeEquals(generated, verified))
            {
                CryptographicOperations.ZeroMemory(verified);
                throw Unavailable();
            }
            return verified;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (generated is not null)
                CryptographicOperations.ZeroMemory(generated);
        }
    }

    private byte[] External()
    {
        try
        {
            return RequireKey(
                Convert.FromBase64String(environment("HOMECOM_ENCRYPTION_KEY") ?? "")
            );
        }
        catch (Exception ex) when (ex is FormatException or LoginRequiredException)
        {
            throw new LoginRequiredException(
                "Supply the original HOMECOM_ENCRYPTION_KEY as base64 encoding exactly 32 bytes, or log out and log in again. An empty override is invalid."
            );
        }
    }

    private static byte[] RequireKey(byte[]? key)
    {
        if (key?.Length == 32)
            return key;
        if (key is not null)
            CryptographicOperations.ZeroMemory(key);
        throw Unavailable();
    }

    internal static void Validate(KeyProvider provider)
    {
        if (!Enum.IsDefined(provider))
            throw new LoginRequiredException(
                "Unknown saved key provider. Use a compatible CLI or log out after restoring a supported database backup."
            );
    }

    private static LoginRequiredException Unavailable() =>
        new(
            "The recorded encryption key is unavailable. Unlock the OS credential store or restore the original key; otherwise log out and log in again. HOMECOM_ACCESS_TOKEN permits stateless reads."
        );
}
