using System.Security.Cryptography;
using HomeCom.Cli.Storage;
using HomeCom.Core;
using HomeCom.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace HomeCom.Cli.Auth;

internal sealed record LoginWarning(string Code, string Message);

internal sealed record LoginStart(
    Uri AuthorizationUrl,
    DateTimeOffset ExpiresAt,
    LoginWarning[]? Warnings = null
);

internal sealed class LocalLogin(
    HomeComAuthClient auth,
    LocalAuth localAuth,
    LocalStore store,
    TimeProvider clock,
    Func<string, string?> environment,
    INativeTokenKeyStore? native = null
)
{
    private readonly TokenKeys _keys = new(store, environment, native);

    internal async Task<LoginStart> StartAsync(CancellationToken ct)
    {
        RequireStateful();
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        if (await db.KeyCleanups.AnyAsync(ct))
            throw new LoginRequiredException(
                "Key cleanup is incomplete. Retry logout before starting a saved login."
            );
        var entry = await db.Credentials.SingleOrDefaultAsync(ct);
        var pending = await LivePendingAsync(db, ct);
        var selected = Resolve(entry, pending);
        try
        {
            VerifyCredential(entry, selected);
            VerifyPending(pending, selected);
            _keys.CheckOverride(selected.Provider);
            var session = auth.CreateAuthorization();
            if (pending is not null)
                db.PendingLogins.Remove(pending);
            db.PendingLogins.Add(ProtectPending(session, selected));
            await db.SaveChangesAsync(ct);
            return DescribeStart(session, selected.Provider);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(selected.Bytes);
        }
    }

    private async Task<PendingLogin?> LivePendingAsync(LocalDatabase db, CancellationToken ct)
    {
        var pending = await db.PendingLogins.SingleOrDefaultAsync(ct);
        if (pending is null)
            return null;
        TokenKeys.Validate(pending.KeyProvider);
        if (PendingExpiry(pending) > clock.GetUtcNow())
            return pending;
        db.PendingLogins.Remove(pending);
        return null;
    }

    private DateTimeOffset PendingExpiry(PendingLogin pending)
    {
        if (pending.ExpiresAt is { } expires)
            return expires;
        // Migrated sessions have no plaintext expiry. Decrypt without creating a key.
        var key = _keys.Load(pending.KeyProvider, pending.FileKeyLocation);
        try
        {
            return LocalAuth
                .Unlock<PendingAuthorization>(pending.EncryptedSession, key, "login")
                .ExpiresAt;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private SelectedKey Resolve(Credential? entry, PendingLogin? pending)
    {
        if (entry is not null)
            return Recorded(entry.KeyProvider, entry.FileKeyLocation);
        return pending is not null
            ? Recorded(pending.KeyProvider, pending.FileKeyLocation)
            : _keys.Select();
    }

    private SelectedKey Recorded(KeyProvider provider, string? location)
    {
        _keys.CheckOverride(provider);
        return new(provider, location, _keys.Load(provider, location));
    }

    private static PendingLogin ProtectPending(PendingAuthorization session, SelectedKey key) =>
        new()
        {
            KeyProvider = key.Provider,
            FileKeyLocation = key.Location,
            ExpiresAt = session.ExpiresAt,
            EncryptedSession = TokenCipher.Encrypt(session, key.Bytes, "login"),
        };

    private static LoginStart DescribeStart(PendingAuthorization session, KeyProvider provider)
    {
        LoginWarning[]? warnings =
            provider == KeyProvider.File
                ? new[]
                {
                    new LoginWarning(
                        "file_key_storage",
                        "User permissions, not an OS vault, protect the file key. Obtaining both the key and database allows decryption."
                    ),
                }
                : null;
        return new(session.AuthorizationUrl, session.ExpiresAt, warnings);
    }

    private static void VerifyPending(PendingLogin? pending, SelectedKey selected)
    {
        if (pending is null)
            return;
        RequireMatching(pending.KeyProvider, pending.FileKeyLocation, selected);
        LocalAuth.Unlock<PendingAuthorization>(pending.EncryptedSession, selected.Bytes, "login");
    }

    internal async Task<AuthStatus> CompleteAsync(string redirect, CancellationToken ct)
    {
        RequireStateful();
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var pending = await db.PendingLogins.SingleOrDefaultAsync(ct)
            ?? throw new LoginRequiredException("Start a new login first.");
        var selected = new SelectedKey(
            pending.KeyProvider,
            pending.FileKeyLocation,
            _keys.Load(pending.KeyProvider, pending.FileKeyLocation)
        );
        try
        {
            var session = LocalAuth.Unlock<PendingAuthorization>(
                pending.EncryptedSession,
                selected.Bytes,
                "login"
            );
            var entry = await db.Credentials.SingleOrDefaultAsync(ct);
            VerifyCredential(entry, selected);
            // Consume locally BEFORE exchange, including invalid/expired completions.
            db.PendingLogins.Remove(pending);
            await db.SaveChangesAsync(ct);
            var tokens = await auth.CompleteAuthorizationAsync(session, redirect, ct);
            LocalAuth.RequireUsable(tokens, clock);
            if (entry is null)
            {
                entry = new Credential { EncryptedTokens = Array.Empty<byte>() };
                db.Credentials.Add(entry);
            }
            entry.KeyProvider = selected.Provider;
            entry.FileKeyLocation = selected.Location;
            entry.RefreshPending = false;
            entry.EncryptedTokens = TokenCipher.Encrypt(tokens, selected.Bytes, "tokens");
            await db.SaveChangesAsync(CancellationToken.None);
            return new("local", tokens.AccessExpiresAt, LocalAuth.ProviderName(entry.KeyProvider));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(selected.Bytes);
        }
    }

    private static void VerifyCredential(Credential? entry, SelectedKey selected)
    {
        if (entry is null)
            return;
        RequireMatching(entry.KeyProvider, entry.FileKeyLocation, selected);
        LocalAuth.Unlock<HomeComTokens>(entry.EncryptedTokens, selected.Bytes, "tokens");
    }

    private static void RequireMatching(
        KeyProvider provider,
        string? location,
        SelectedKey selected
    )
    {
        TokenKeys.Validate(provider);
        if (provider != selected.Provider || location != selected.Location)
            throw new LoginRequiredException(
                "Saved authentication key providers do not match. Log out and log in again."
            );
    }

    private void RequireStateful()
    {
        if (localAuth.IsStateless)
            throw new LoginRequiredException(
                "Unset HOMECOM_ACCESS_TOKEN before saving a local login."
            );
    }
}
