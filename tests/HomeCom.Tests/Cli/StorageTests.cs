using System.Security.Cryptography;
using System.Text;
using HomeCom.Cli.Auth;
using HomeCom.Cli.Storage;
using HomeCom.Core;
using HomeCom.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace HomeCom.Tests.Cli;

public sealed class StorageTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        TestDirectories.TemporaryRoot,
        "homecom-tests-" + Guid.NewGuid()
    );
    private readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly TestClock _clock = new(DateTimeOffset.UtcNow);

    private string? Environment(string name) => name == "HOMECOM_ENCRYPTION_KEY" ? _key : null;

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public async Task LoginUsesMigrationsAndEncryptsAllSecrets()
    {
        using var http = TokenHttp();
        var store = new LocalStore(_directory);
        var authClient = new HomeComAuthClient(http, _clock);
        var local = new LocalAuth(authClient, store, _clock, Environment);
        var login = new LocalLogin(authClient, local, store, _clock, Environment);
        var started = await login.StartAsync(default);
        await Complete(login, started);
        Assert.Equal("synthetic-access", await local.GetAccessTokenAsync());
        Assert.Equal("local", (await local.StatusAsync(default)).State);
        await using (var locked = await store.LockAsync(default))
        await using (var db = await store.OpenAsync(default))
        {
            Assert.Equal(2, (await db.Database.GetAppliedMigrationsAsync()).Count());
            Assert.Empty(await db.PendingLogins.ToListAsync());
            var entry = Assert.Single(await db.Credentials.ToListAsync());
            Assert.Equal(KeyProvider.External, entry.KeyProvider);
            Assert.DoesNotContain("synthetic", Encoding.UTF8.GetString(entry.EncryptedTokens));
        }
        Assert.DoesNotContain(
            "synthetic-access",
            Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_directory, "homecom.db")))
        );
        await local.LogoutAsync(default);
        Assert.Equal("signed_out", (await local.StatusAsync(default)).State);
    }

    [Fact]
    public async Task RestartedLoginInvalidatesOldStateAndConsumesInvalidCompletion()
    {
        using var http = TokenHttp();
        var store = new LocalStore(_directory);
        var client = new HomeComAuthClient(http, _clock);
        var local = new LocalAuth(client, store, _clock, Environment);
        var login = new LocalLogin(client, local, store, _clock, Environment);
        var first = await login.StartAsync(default);
        await login.StartAsync(default);
        await Assert.ThrowsAsync<HomeComApiException>(() => Complete(login, first));
        await Assert.ThrowsAsync<LoginRequiredException>(() => Complete(login, first));
    }

    [Fact]
    public async Task ExpiredPendingLoginIsRemovedByLocalStatus()
    {
        using var http = TokenHttp();
        var store = new LocalStore(_directory);
        var client = new HomeComAuthClient(http, _clock);
        var local = new LocalAuth(client, store, _clock, Environment);
        var login = new LocalLogin(client, local, store, _clock, Environment);
        var started = await login.StartAsync(default);
        _clock.Now = started.ExpiresAt;
        await local.StatusAsync(default);
        await using var locked = await store.LockAsync(default);
        await using var db = await store.OpenAsync(default);
        Assert.Empty(await db.PendingLogins.ToListAsync());
    }

    [Fact]
    public void CipherIsRandomizedPurposeBoundAndRejectsTamperAndWrongKey()
    {
        var key = Convert.FromBase64String(_key);
        var tokens = new HomeComTokens
        {
            AccessToken = "synthetic",
            AccessExpiresAt = _clock.Now.AddHours(1),
        };
        var cipher = TokenCipher.Encrypt(tokens, key, "tokens");
        Assert.NotEqual(cipher, TokenCipher.Encrypt(tokens, key, "tokens"));
        Assert.Equal(
            "synthetic",
            TokenCipher.Decrypt<HomeComTokens>(cipher, key, "tokens").AccessToken
        );
        Assert.ThrowsAny<CryptographicException>(() =>
            TokenCipher.Decrypt<HomeComTokens>(cipher, key, "login")
        );
        Assert.ThrowsAny<CryptographicException>(() =>
            TokenCipher.Decrypt<HomeComTokens>(cipher, RandomNumberGenerator.GetBytes(32), "tokens")
        );
        cipher[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() =>
            TokenCipher.Decrypt<HomeComTokens>(cipher, key, "tokens")
        );
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task PendingRefreshNeverReplaysEvenIfAccessStillCurrent()
    {
        using var http = TokenHttp();
        var store = new LocalStore(_directory);
        var client = new HomeComAuthClient(http, _clock);
        var local = new LocalAuth(client, store, _clock, Environment);
        var login = new LocalLogin(client, local, store, _clock, Environment);
        await Complete(login, await login.StartAsync(default));
        await using (var locked = await store.LockAsync(default))
        await using (var db = await store.OpenAsync(default))
        {
            (await db.Credentials.SingleAsync()).RefreshPending = true;
            await db.SaveChangesAsync();
        }
        Assert.Equal("login_required", (await local.StatusAsync(default)).State);
        await Assert.ThrowsAsync<LoginRequiredException>(async () =>
            await local.GetAccessTokenAsync()
        );
    }

    [Fact]
    public async Task LostRefreshResponseLeavesDurableMarker()
    {
        var fail = false;
        using var http = new HttpClient(
            new FakeHttp(
                (_, _) =>
                    fail
                        ? throw new HttpRequestException("secret transport")
                        : Task.FromResult(FakeHttp.Json(Fixtures.Read("tokens")))
            )
        );
        var store = new LocalStore(_directory);
        var client = new HomeComAuthClient(http, _clock);
        var local = new LocalAuth(client, store, _clock, Environment);
        var login = new LocalLogin(client, local, store, _clock, Environment);
        await Complete(login, await login.StartAsync(default));
        _clock.Now = _clock.Now.AddHours(2);
        fail = true;
        await Assert.ThrowsAsync<HomeComApiException>(async () =>
            await local.GetAccessTokenAsync()
        );
        await Assert.ThrowsAsync<LoginRequiredException>(async () =>
            await local.GetAccessTokenAsync()
        );
        await using var locked = await store.LockAsync(default);
        await using var db = await store.OpenAsync(default);
        Assert.True((await db.Credentials.SingleAsync()).RefreshPending);
    }

    [Fact]
    public async Task TwoHostsRotateOnceAndCompareRejectedTokenAfterLock()
    {
        var refreshes = 0;
        using var http = new HttpClient(
            new FakeHttp(
                async (request, ct) =>
                {
                    var form = await request.Content!.ReadAsStringAsync(ct);
                    if (form.Contains("grant_type=refresh_token"))
                    {
                        Interlocked.Increment(ref refreshes);
                        await Task.Delay(50, ct);
                        return FakeHttp.Json(
                            Fixtures
                                .Read("tokens")
                                .Replace("synthetic-access", "rotated-access")
                                .Replace("synthetic-refresh", "rotated-refresh")
                        );
                    }
                    return FakeHttp.Json(Fixtures.Read("tokens"));
                }
            )
        );
        var store = new LocalStore(_directory);
        var client = new HomeComAuthClient(http, _clock);
        var first = new LocalAuth(client, store, _clock, Environment);
        var second = new LocalAuth(client, new LocalStore(_directory), _clock, Environment);
        var login = new LocalLogin(client, first, store, _clock, Environment);
        await Complete(login, await login.StartAsync(default));
        _clock.Now = _clock.Now.AddHours(2);
        var results = await Task.WhenAll(
            first.GetAccessTokenAsync().AsTask(),
            second.GetAccessTokenAsync().AsTask()
        );
        Assert.All(results, result => Assert.Equal("rotated-access", result));
        Assert.Equal(1, refreshes);
        Assert.Equal("rotated-access", await second.RenewAccessTokenAsync("synthetic-access"));
        Assert.Equal(1, refreshes);
        await using var locked = await store.LockAsync(default);
        await using var db = await store.OpenAsync(default);
        var entry = await db.Credentials.SingleAsync();
        Assert.False(entry.RefreshPending);
        var saved = TokenCipher.Decrypt<HomeComTokens>(
            entry.EncryptedTokens,
            Convert.FromBase64String(_key),
            "tokens"
        );
        Assert.Equal("rotated-refresh", saved.RefreshToken);
    }

    private static HttpClient TokenHttp() =>
        new(new FakeHttp((_, _) => Task.FromResult(FakeHttp.Json(Fixtures.Read("tokens")))));

    private static Task<AuthStatus> Complete(LocalLogin login, LoginStart start)
    {
        var state = start
            .AuthorizationUrl.Query.Split('&')
            .Single(p => p.StartsWith("state=", StringComparison.Ordinal))[6..];
        return login.CompleteAsync(
            HomeComAuthClient.RedirectUri + "?code=synthetic-code&state=" + state,
            default
        );
    }
}
