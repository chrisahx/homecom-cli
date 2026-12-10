using System.Security.Cryptography;
using System.Text.Json;
using HomeCom.Cli.Storage;
using HomeCom.Core;
using HomeCom.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace HomeCom.Cli.Auth;

internal sealed class LoginRequiredException(string message) : Exception(message);

internal sealed record AuthStatus(string State, DateTimeOffset? AccessExpiresAt = null);

internal sealed class LocalAuth(
    HomeComAuthClient auth,
    LocalStore store,
    TimeProvider clock,
    Func<string, string?> environment
) : IHomeComTokenProvider
{
    private readonly TokenKeys _keys = new(environment);
    private string? EnvironmentToken =>
        environment("HOMECOM_ACCESS_TOKEN") is { } value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
    internal bool IsStateless => EnvironmentToken is not null;

    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        AccessAsync(null, cancellationToken);

    public ValueTask<string> RenewAccessTokenAsync(
        string rejectedAccessToken,
        CancellationToken cancellationToken = default
    ) => AccessAsync(rejectedAccessToken, cancellationToken);

    private async ValueTask<string> AccessAsync(string? rejected, CancellationToken ct)
    {
        if (EnvironmentToken is { } supplied)
            return StatelessAccess(supplied, rejected);
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        var entry = await db.Credentials.SingleOrDefaultAsync(ct) ?? throw LoginRequired();
        if (entry.RefreshPending)
            throw LoginRequired();
        var key = _keys.Load(entry.ExternalKey);
        try
        {
            var tokens = Unlock<HomeComTokens>(entry.EncryptedTokens, key, "tokens");
            // Reload under lock before comparing: another process may have already rotated.
            if (CanReuse(tokens, rejected))
                return tokens.AccessToken;
            return await RefreshAsync(db, entry, tokens, key, ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private async Task<string> RefreshAsync(
        LocalDatabase db,
        Credential entry,
        HomeComTokens tokens,
        byte[] key,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(tokens.RefreshToken))
            throw LoginRequired();
        entry.RefreshPending = true;
        await db.SaveChangesAsync(ct);
        // Every error (including timeout/cancellation/persistence) leaves the durable marker set.
        var rotated = await auth.RefreshTokenAsync(tokens.RefreshToken, ct);
        RequireUsable(rotated, clock);
        entry.EncryptedTokens = TokenCipher.Encrypt(rotated, key, "tokens");
        entry.RefreshPending = false;
        await db.SaveChangesAsync(CancellationToken.None);
        return rotated.AccessToken;
    }

    internal async Task<AuthStatus> StatusAsync(CancellationToken ct)
    {
        if (IsStateless)
            return new("environment");
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        await PendingLoginCleanupAsync(db, ct);
        var entry = await db.Credentials.SingleOrDefaultAsync(ct);
        if (entry is null)
            return new("signed_out");
        if (entry.RefreshPending)
            return new("login_required");
        var key = _keys.Load(entry.ExternalKey);
        try
        {
            var tokens = Unlock<HomeComTokens>(entry.EncryptedTokens, key, "tokens");
            return Describe(tokens);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private async Task PendingLoginCleanupAsync(LocalDatabase db, CancellationToken ct)
    {
        var pending = await db.PendingLogins.SingleOrDefaultAsync(ct);
        if (pending is null)
            return;
        var key = _keys.Load(pending.ExternalKey);
        try
        {
            var session = Unlock<PendingAuthorization>(pending.EncryptedSession, key, "login");
            if (session.ExpiresAt > clock.GetUtcNow())
                return;
            db.PendingLogins.Remove(pending);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal async Task<AuthStatus> LogoutAsync(CancellationToken ct)
    {
        await using var stateLock = await store.LockAsync(ct);
        await using var db = await store.OpenAsync(ct);
        // Attempt removal even after a crash between key creation and saving the database.
        if (
            !_keys.UsesExternalKey
            || await db.Credentials.AnyAsync(x => !x.ExternalKey, ct)
            || await db.PendingLogins.AnyAsync(x => !x.ExternalKey, ct)
        )
            TokenKeys.DeleteNative();
        db.Credentials.RemoveRange(await db.Credentials.ToListAsync(ct));
        db.PendingLogins.RemoveRange(await db.PendingLogins.ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        return new(IsStateless ? "environment" : "signed_out");
    }

    private static string StatelessAccess(string supplied, string? rejected) =>
        rejected is null
            ? supplied
            : throw new LoginRequiredException(
                "Replace HOMECOM_ACCESS_TOKEN; stateless tokens are never refreshed."
            );

    private bool CanReuse(HomeComTokens tokens, string? rejected) =>
        (rejected is null || rejected != tokens.AccessToken) && Current(tokens);

    private AuthStatus Describe(HomeComTokens tokens)
    {
        if (Current(tokens))
            return new("local", tokens.AccessExpiresAt);
        return new(
            string.IsNullOrWhiteSpace(tokens.RefreshToken) ? "login_required" : "refresh_required",
            tokens.AccessExpiresAt
        );
    }

    private bool Current(HomeComTokens tokens) =>
        tokens.AccessExpiresAt > clock.GetUtcNow().AddMinutes(1);

    internal static void RequireUsable(HomeComTokens tokens, TimeProvider clock)
    {
        if (
            string.IsNullOrWhiteSpace(tokens.AccessToken)
            || tokens.AccessExpiresAt <= clock.GetUtcNow()
        )
            throw LoginRequired();
    }

    internal static T Unlock<T>(byte[] value, byte[] key, string purpose)
    {
        try
        {
            return TokenCipher.Decrypt<T>(value, key, purpose);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new LoginRequiredException(
                "Saved authentication could not be unlocked. Check the original encryption key or log out and log in again."
            );
        }
    }

    private static LoginRequiredException LoginRequired() =>
        new(
            "Run homecom auth login. Saved refresh credentials are missing or may have been consumed; they will not be replayed."
        );
}
