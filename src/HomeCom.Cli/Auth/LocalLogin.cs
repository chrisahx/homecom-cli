using System.Security.Cryptography;
using HomeCom.Cli.Storage;
using HomeCom.Core;
using HomeCom.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace HomeCom.Cli.Auth;

internal sealed record LoginStart(Uri AuthorizationUrl, DateTimeOffset ExpiresAt);

internal sealed class LocalLogin(
    HomeComAuthClient auth,
    LocalAuth localAuth,
    LocalStore store,
    TimeProvider clock,
    Func<string, string?> environment
)
{
    private readonly TokenKeys _keys = new(environment);

    internal async Task<LoginStart> StartAsync(CancellationToken ct)
    {
        RequireStateful();
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var external = _keys.UsesExternalKey;
        if (await db.Credentials.AnyAsync(x => x.ExternalKey != external, ct))
            throw new LoginRequiredException("Log out before switching encryption key providers.");
        var session = auth.CreateAuthorization();
        var key = _keys.Load(external, create: true);
        try
        {
            var pending = await db.PendingLogins.SingleOrDefaultAsync(ct);
            if (pending is null)
            {
                pending = new PendingLogin { EncryptedSession = [] };
                db.PendingLogins.Add(pending);
            }
            pending.ExternalKey = external;
            pending.EncryptedSession = TokenCipher.Encrypt(session, key, "login");
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
        return new(session.AuthorizationUrl, session.ExpiresAt);
    }

    internal async Task<AuthStatus> CompleteAsync(string redirect, CancellationToken ct)
    {
        RequireStateful();
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var pending = await db.PendingLogins.SingleOrDefaultAsync(ct)
            ?? throw new LoginRequiredException("Start a new login first.");
        var key = _keys.Load(pending.ExternalKey);
        try
        {
            var session = LocalAuth.Unlock<PendingAuthorization>(
                pending.EncryptedSession,
                key,
                "login"
            );
            // Consume locally BEFORE exchange. Validation errors also require a new start.
            // A crash or lost response must never replay a single-use authorization code.
            db.PendingLogins.Remove(pending);
            await db.SaveChangesAsync(ct);
            var tokens = await auth.CompleteAuthorizationAsync(session, redirect, ct);
            LocalAuth.RequireUsable(tokens, clock);
            var entry = await db.Credentials.SingleOrDefaultAsync(ct);
            if (entry is null)
            {
                entry = new Credential { EncryptedTokens = [] };
                db.Credentials.Add(entry);
            }
            entry.ExternalKey = pending.ExternalKey;
            entry.RefreshPending = false;
            entry.EncryptedTokens = TokenCipher.Encrypt(tokens, key, "tokens");
            await db.SaveChangesAsync(CancellationToken.None);
            return new("local", tokens.AccessExpiresAt);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private void RequireStateful()
    {
        if (localAuth.IsStateless)
            throw new LoginRequiredException(
                "Unset HOMECOM_ACCESS_TOKEN before saving a local login."
            );
    }
}
