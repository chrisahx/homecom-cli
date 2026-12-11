using System.Security.Cryptography;
using HomeCom.Cli;
using HomeCom.Cli.Auth;
using HomeCom.Cli.Storage;
using HomeCom.Core;
using HomeCom.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HomeCom.Tests.Cli;

public sealed class HeadlessAuthTests : IDisposable
{
    private readonly string _root = Path.Combine(
        TestDirectories.TemporaryRoot,
        "homecom-headless-" + Guid.NewGuid()
    );
    private readonly TestClock _clock = new(DateTimeOffset.UtcNow);
    private readonly FakeNative _native = new() { FailRead = true };
    private readonly Dictionary<string, string?> _environment = [];
    private readonly HttpClient _http;
    private int _requests;
    private LocalStore Store => new(Path.Combine(_root, "data"));

    private string? Environment(string name) => _environment.GetValueOrDefault(name);

    private FileTokenKeys Files => new(Store, Environment);
    private HomeComAuthClient Client => new(_http, _clock);
    private LocalAuth Local => new(Client, Store, _clock, Environment, _native);
    private LocalLogin Login => new(Client, Local, Store, _clock, Environment, _native);

    public HeadlessAuthTests()
    {
        _environment["XDG_CONFIG_HOME"] = Path.Combine(_root, "config");
        _http = new HttpClient(
            new FakeHttp(
                (_, _) =>
                {
                    _requests++;
                    return Task.FromResult(FakeHttp.Json(Fixtures.Read("tokens")));
                }
            )
        );
    }

    public void Dispose()
    {
        _http.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private static Task<AuthStatus> Complete(LocalLogin login, LoginStart start) =>
        login.CompleteAsync(
            HomeComAuthClient.RedirectUri
                + "?code=synthetic&state="
                + start
                    .AuthorizationUrl.Query.Split('&')
                    .Single(x => x.StartsWith("state=", StringComparison.Ordinal))[6..],
            default
        );

    [LinuxFact]
    public async Task FileLoginSurvivesNewServicesAndRefreshNeverProbesNative()
    {
        var start = await Login.StartAsync(default);
        Assert.Equal("file_key_storage", Assert.Single(start.Warnings!).Code);
        Assert.Equal("file", (await Local.StatusAsync(default)).KeyProvider);
        var probes = _native.Reads;
        await Complete(Login, start);
        Assert.Equal("synthetic-access", await Local.GetAccessTokenAsync());
        _clock.Now = _clock.Now.AddHours(2);
        Assert.Equal("synthetic-access", await Local.GetAccessTokenAsync());
        Assert.Equal(probes, _native.Reads);
        Assert.Equal(2, _requests);
        await Local.LogoutAsync(default);
        Assert.Empty(Directory.GetFiles(Files.DirectoryPath));
        Assert.Equal(0, _native.Deletes);
    }

    [LinuxTheory]
    [InlineData(448, false)]
    [InlineData(493, true)]
    [InlineData(509, true)]
    public async Task PrivateHomeAllowsOrdinaryConfigurationDescendants(int mode, bool existing)
    {
        if (!OperatingSystem.IsLinux())
            return;
        Directory.CreateDirectory(_root, (UnixFileMode)448);
        var shared = Path.Combine(_root, "shared");
        Directory.CreateDirectory(shared, (UnixFileMode)mode);
        File.SetUnixFileMode(shared, (UnixFileMode)mode);
        _environment["XDG_CONFIG_HOME"] = Path.Combine(shared, "config");
        if (existing)
        {
            Directory.CreateDirectory(_environment["XDG_CONFIG_HOME"]!, (UnixFileMode)mode);
            File.SetUnixFileMode(_environment["XDG_CONFIG_HOME"]!, (UnixFileMode)mode);
        }
        var start = await Login.StartAsync(default);
        Assert.Equal("file", (await Local.StatusAsync(default)).KeyProvider);
        await Complete(Login, start);
        _clock.Now = _clock.Now.AddHours(2);
        Assert.Equal("synthetic-access", await Local.GetAccessTokenAsync());
        await Local.LogoutAsync(default);
        Assert.Equal((UnixFileMode)mode, File.GetUnixFileMode(shared));
    }

    [LinuxTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeIsPreferredButWriteFailureFallsBack(bool failWrite)
    {
        _native.FailRead = false;
        _native.FailWrite = failWrite;
        var start = await Login.StartAsync(default);
        Assert.Equal(failWrite ? "file" : "native", (await Local.StatusAsync(default)).KeyProvider);
        Assert.Equal(failWrite, start.Warnings is not null);
        await Complete(Login, start);
        await Local.LogoutAsync(default);
        Assert.Equal(failWrite ? 0 : 1, _native.Deletes);
    }

    [LinuxFact]
    public async Task FailedNativeReadBackFallsBackToFile()
    {
        _native.FailRead = false;
        _native.FailReadBack = true;
        await Login.StartAsync(default);
        Assert.Equal("file", (await Local.StatusAsync(default)).KeyProvider);
        Assert.Equal(2, _native.Reads);
    }

    [LinuxFact]
    public async Task UnsafeOrphanIsNotBypassedWhenNativeBecomesAvailable()
    {
        if (!OperatingSystem.IsLinux())
            return;
        await using var locked = await Store.LockAsync(default);
        var bytes = Files.Load(create: true);
        CryptographicOperations.ZeroMemory(bytes);
        var path = Path.Combine(Files.DirectoryPath, Files.StoreId + ".key");
        File.SetUnixFileMode(path, (UnixFileMode)420);
        _native.FailRead = false;
        Assert.Throws<LocalStorageException>(() =>
            new TokenKeys(Store, Environment, _native).Select()
        );
        Assert.Equal(0, _native.Reads);
        Assert.Equal((UnixFileMode)420, File.GetUnixFileMode(path));
    }

    [LinuxTheory]
    [InlineData("")]
    [InlineData("not base64")]
    [InlineData("YWJj")]
    public async Task InvalidOverrideDoesNotProbeOrCreateKeys(string value)
    {
        _environment["HOMECOM_ENCRYPTION_KEY"] = value;
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        Assert.Equal(0, _native.Reads);
        Assert.False(Directory.Exists(Files.DirectoryPath));
    }

    [LinuxFact]
    public async Task ExternalOverrideWinsAndLogoutDoesNotTouchNative()
    {
        _environment["HOMECOM_ENCRYPTION_KEY"] = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(32)
        );
        await Complete(Login, await Login.StartAsync(default));
        Assert.Equal("external", (await Local.StatusAsync(default)).KeyProvider);
        await Local.LogoutAsync(default);
        Assert.Equal(0, _native.Reads);
        Assert.Equal(0, _native.Deletes);
    }

    [LinuxFact]
    public async Task ExistingFileProviderCannotBeSwitchedByOverride()
    {
        await Login.StartAsync(default);
        _environment["HOMECOM_ENCRYPTION_KEY"] = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(32)
        );
        var error = await Assert.ThrowsAsync<LoginRequiredException>(() =>
            Login.StartAsync(default)
        );
        Assert.Contains("Log out", error.Message);
        Assert.Equal(0, _requests);
    }

    [LinuxTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrWrongRecordedKeyNeverCreatesReplacementOrExchanges(bool missing)
    {
        var start = await Login.StartAsync(default);
        var path = Path.Combine(Files.DirectoryPath, Files.StoreId + ".key");
        if (missing)
            File.Delete(path);
        else
            File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(32));
        await Assert.ThrowsAsync<LoginRequiredException>(() => Complete(Login, start));
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        Assert.Equal(!missing, File.Exists(path));
        Assert.Equal(0, _requests);
    }

    [LinuxFact]
    public async Task CorruptCredentialPreventsReplacingPendingOrExchanging()
    {
        await Complete(Login, await Login.StartAsync(default));
        var start = await Login.StartAsync(default);
        await using (var locked = await Store.LockAsync(default))
        await using (var db = await Store.OpenAsync(default))
        {
            (await db.Credentials.SingleAsync()).EncryptedTokens = [1, 2, 3];
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        await Assert.ThrowsAsync<LoginRequiredException>(() => Complete(Login, start));
        Assert.Equal(1, _requests);
    }

    [LinuxFact]
    public async Task ProviderMismatchRejectsBeforeExchange()
    {
        await Complete(Login, await Login.StartAsync(default));
        var start = await Login.StartAsync(default);
        await using (var locked = await Store.LockAsync(default))
        await using (var db = await Store.OpenAsync(default))
        {
            (await db.Credentials.SingleAsync()).KeyProvider = KeyProvider.Native;
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<LoginRequiredException>(() => Complete(Login, start));
        Assert.Equal(1, _requests);
    }

    [LinuxFact]
    public async Task ExpiredPendingDoesNotPinNextProvider()
    {
        var start = await Login.StartAsync(default);
        _clock.Now = start.ExpiresAt;
        _environment["HOMECOM_ENCRYPTION_KEY"] = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(32)
        );
        await Login.StartAsync(default);
        Assert.Equal("external", (await Local.StatusAsync(default)).KeyProvider);
    }

    [LinuxFact]
    public async Task ChangedConfigRootFailsClosedAndCleanupCanBeRetried()
    {
        await Complete(Login, await Login.StartAsync(default));
        var original = _environment["XDG_CONFIG_HOME"];
        _environment["XDG_CONFIG_HOME"] = Path.Combine(_root, "elsewhere");
        await Assert.ThrowsAsync<LoginRequiredException>(() => Local.StatusAsync(default));
        var error = await Assert.ThrowsAsync<LoginRequiredException>(() =>
            Local.LogoutAsync(default)
        );
        Assert.Contains("credentials were removed", error.Message);
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        await using (var locked = await Store.LockAsync(default))
        await using (var db = await Store.OpenAsync(default))
        {
            Assert.Empty(await db.Credentials.ToListAsync());
            Assert.Single(await db.KeyCleanups.ToListAsync());
        }
        _environment["XDG_CONFIG_HOME"] = original;
        await Local.LogoutAsync(default);
        Assert.Empty(Directory.GetFiles(Files.DirectoryPath));
    }

    [LinuxFact]
    public async Task FailedNativeDeletionClearsCredentialsAndRetriesOnlyRecordedTarget()
    {
        _native.FailRead = false;
        await Complete(Login, await Login.StartAsync(default));
        _native.FailDelete = true;
        await Assert.ThrowsAsync<LoginRequiredException>(() => Local.LogoutAsync(default));
        Assert.Equal("signed_out", (await Local.StatusAsync(default)).State);
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        _native.FailDelete = false;
        _environment["HOMECOM_ENCRYPTION_KEY"] = "ignored-on-logout";
        await Local.LogoutAsync(default);
        Assert.Equal(2, _native.Deletes);
    }

    [LinuxTheory]
    [InlineData(32)]
    [InlineData(7)]
    public async Task OrphanKeysAreReusedOrRejectedWithoutOverwrite(int length)
    {
        await using var locked = await Store.LockAsync(default);
        PrivateKeyFile.PrepareDirectory(Files.DirectoryPath);
        var bytes = RandomNumberGenerator.GetBytes(length);
        using (var file = PrivateKeyFile.Open(Files.DirectoryPath, Files.StoreId + ".key", true))
        {
            file.Write(bytes);
            file.Flush(true);
        }
        _native.FailRead = false; // A newly available vault must not bypass an orphan.
        var keys = new TokenKeys(Store, Environment, _native);
        if (length == 32)
        {
            var selected = keys.Select();
            Assert.Equal(bytes, selected.Bytes);
            CryptographicOperations.ZeroMemory(selected.Bytes);
        }
        else
            Assert.Throws<LoginRequiredException>(() => keys.Select());
        Assert.Equal(0, _native.Reads);
        Assert.Equal(
            bytes,
            File.ReadAllBytes(Path.Combine(Files.DirectoryPath, Files.StoreId + ".key"))
        );
    }

    [LinuxFact]
    public async Task ConcurrentStartsShareOneFileAndSeparateStoresHaveDistinctKeys()
    {
        await Task.WhenAll(Login.StartAsync(default), Login.StartAsync(default));
        Assert.Single(Directory.GetFiles(Files.DirectoryPath));
        var otherStore = new LocalStore(Path.Combine(_root, "other"));
        var other = new LocalAuth(Client, otherStore, _clock, Environment, _native);
        var login = new LocalLogin(Client, other, otherStore, _clock, Environment, _native);
        await login.StartAsync(default);
        Assert.Equal(2, Directory.GetFiles(Files.DirectoryPath).Length);
        await Local.LogoutAsync(default);
        Assert.Single(Directory.GetFiles(Files.DirectoryPath));
        Assert.Equal("file", (await other.StatusAsync(default)).KeyProvider);
    }

    [LinuxFact]
    public async Task StatelessReadsAndStatusDoNotTouchLocalStorage()
    {
        _environment["HOMECOM_ACCESS_TOKEN"] = "supplied";
        Assert.Equal("supplied", await Local.GetAccessTokenAsync());
        Assert.Equal("environment", (await Local.StatusAsync(default)).State);
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        await Assert.ThrowsAsync<LoginRequiredException>(() =>
            Local.RenewAccessTokenAsync("supplied").AsTask()
        );
        Assert.False(Directory.Exists(_root));
        Assert.Equal(0, _native.Reads);
    }

    [LinuxTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task OldSchemaMigrationPreservesCiphertextAndRefreshMarker(int providerValue)
    {
        var provider = (KeyProvider)providerValue;
        var key = RandomNumberGenerator.GetBytes(32);
        var tokens = new HomeComTokens
        {
            AccessToken = "migration-access",
            AccessExpiresAt = _clock.Now.AddHours(1),
        };
        var session = Client.CreateAuthorization();
        var tokenCipher = TokenCipher.Encrypt(tokens, key, "tokens");
        var sessionCipher = TokenCipher.Encrypt(session, key, "login");
        await using var locked = await Store.LockAsync(default);
        var options = new DbContextOptionsBuilder<LocalDatabase>()
            .UseSqlite("Data Source=" + Store.DatabasePath)
            .Options;
        await using (var old = new LocalDatabase(options))
        {
            await old.GetService<IMigrator>().MigrateAsync("20261210094102_InitialState");
            await old.Database.ExecuteSqlRawAsync(
                "INSERT INTO Credentials (Id, EncryptedTokens, RefreshPending, ExternalKey) VALUES (1, {0}, 1, {1})",
                tokenCipher,
                (int)provider
            );
            await old.Database.ExecuteSqlRawAsync(
                "INSERT INTO PendingLogins (Id, EncryptedSession, ExternalKey) VALUES (1, {0}, {1})",
                sessionCipher,
                (int)provider
            );
        }
        await using var db = await Store.OpenAsync(default);
        var credential = await db.Credentials.SingleAsync();
        Assert.Equal(provider, credential.KeyProvider);
        Assert.True(credential.RefreshPending);
        Assert.Equal(tokenCipher, credential.EncryptedTokens);
        Assert.Equal(
            tokens.AccessToken,
            TokenCipher
                .Decrypt<HomeComTokens>(credential.EncryptedTokens, key, "tokens")
                .AccessToken
        );
        var pending = await db.PendingLogins.SingleAsync();
        Assert.Equal(provider, pending.KeyProvider);
        Assert.Equal(sessionCipher, pending.EncryptedSession);
        Assert.Equal(
            session.State,
            TokenCipher.Decrypt<PendingAuthorization>(pending.EncryptedSession, key, "login").State
        );
    }

    [LinuxFact]
    public async Task CommandsEmitOneDocumentWithWarningOnlyAtStart()
    {
        async Task<System.Text.Json.JsonElement> Run(string mode, string input = "")
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            using var stdin = new StringReader(input);
            var args =
                mode == "status"
                    ? new[] { "auth", "status", "--json" }
                    : new[] { "auth", "login", mode, "--json" };
            Assert.Equal(
                0,
                await CliApplication.RunAsync(
                    args,
                    _http,
                    Store.StateDirectory,
                    Environment,
                    stdin,
                    stdout,
                    stderr,
                    false,
                    _clock,
                    default,
                    _native
                )
            );
            using var doc = System.Text.Json.JsonDocument.Parse(stdout.ToString());
            Assert.DoesNotContain(_root, stdout.ToString());
            Assert.DoesNotContain(Files.StoreId, stdout.ToString());
            return doc.RootElement.GetProperty("data").Clone();
        }
        var start = await Run("--start");
        Assert.Equal(
            "file_key_storage",
            start.GetProperty("warnings")[0].GetProperty("code").GetString()
        );
        var url = new Uri(start.GetProperty("authorizationUrl").GetString()!);
        var state = url
            .Query.Split('&')
            .Single(x => x.StartsWith("state=", StringComparison.Ordinal))[6..];
        var completed = await Run(
            "--complete",
            HomeComAuthClient.RedirectUri + "?code=synthetic&state=" + state
        );
        Assert.False(completed.TryGetProperty("warnings", out _));
        var status = await Run("status");
        Assert.Equal("file", status.GetProperty("keyProvider").GetString());
        Assert.False(status.TryGetProperty("warnings", out _));
    }

    [LinuxFact]
    public async Task UnsafeKeyModesLinksAndSpecialFilesAreRejected()
    {
        if (!OperatingSystem.IsLinux())
            return;
        await Login.StartAsync(default);
        var path = Path.Combine(Files.DirectoryPath, Files.StoreId + ".key");
        Assert.Equal((UnixFileMode)384, File.GetUnixFileMode(path));
        Assert.Equal((UnixFileMode)448, File.GetUnixFileMode(Files.DirectoryPath));
        File.SetUnixFileMode(path, (UnixFileMode)420);
        await Assert.ThrowsAnyAsync<IOException>(() => Local.StatusAsync(default));
        Assert.Equal((UnixFileMode)420, File.GetUnixFileMode(path));
        File.Delete(path);
        var target = Path.Combine(_root, "target");
        File.WriteAllBytes(target, RandomNumberGenerator.GetBytes(32));
        File.CreateSymbolicLink(path, target);
        await Assert.ThrowsAnyAsync<IOException>(() => Local.StatusAsync(default));
        File.Delete(path);
        Directory.CreateDirectory(path);
        await Assert.ThrowsAnyAsync<IOException>(() => Local.StatusAsync(default));
    }

    [LinuxFact]
    public async Task LinkedStateDirectoryIsRejectedAndNormalizedIdentityIsStable()
    {
        if (OperatingSystem.IsWindows())
            return;
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Store.StateDirectory);
        var alias = Path.Combine(_root, "alias");
        Directory.CreateSymbolicLink(alias, Store.StateDirectory);
        await Assert.ThrowsAsync<LocalStorageException>(() =>
            new LocalStore(alias).LockAsync(default)
        );
        var normalized = new LocalStore(Path.Combine(Store.StateDirectory, ".", "child", ".."));
        Assert.Equal(Files.StoreId, new FileTokenKeys(normalized, Environment).StoreId);
    }

    [LinuxFact]
    public async Task RecordedNativeFailureDoesNotFallBackOrOverwrite()
    {
        _native.FailRead = false;
        var start = await Login.StartAsync(default);
        _native.FailRead = true;
        await Assert.ThrowsAsync<LoginRequiredException>(() => Complete(Login, start));
        Assert.False(Directory.Exists(Files.DirectoryPath));
        Assert.Equal(0, _requests);
    }

    [LinuxTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CancellationNeverSelectsFileFallback(int stage)
    {
        var keys = new TokenKeys(Store, Environment, new CancelledNative(stage));
        Assert.Throws<OperationCanceledException>(() => keys.Select());
        Assert.False(Directory.Exists(_root));
    }

    [LinuxTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorruptPendingAndUnknownProvidersFailClosed(bool unknown)
    {
        var start = await Login.StartAsync(default);
        await using (var locked = await Store.LockAsync(default))
        await using (var db = await Store.OpenAsync(default))
        {
            var pending = await db.PendingLogins.SingleAsync();
            if (unknown)
                pending.KeyProvider = (KeyProvider)99;
            else
                pending.EncryptedSession = [1, 2, 3];
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<LoginRequiredException>(() => Complete(Login, start));
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        await Assert.ThrowsAsync<LoginRequiredException>(() => Local.StatusAsync(default));
        Assert.Equal(0, _requests);
        Assert.Single(Directory.GetFiles(Files.DirectoryPath));
    }

    [LinuxFact]
    public async Task FileKeysCannotBeInsideDataDirectory()
    {
        _environment["XDG_CONFIG_HOME"] = Path.Combine(Store.StateDirectory, "config");
        await Assert.ThrowsAsync<LoginRequiredException>(() => Login.StartAsync(default));
        Assert.False(Directory.Exists(_environment["XDG_CONFIG_HOME"]));
    }

    [LinuxFact]
    public async Task UnsafeDedicatedDirectoryIsNotRepaired()
    {
        if (!OperatingSystem.IsLinux())
            return;
        await Login.StartAsync(default);
        File.SetUnixFileMode(Files.DirectoryPath, (UnixFileMode)493);
        await Assert.ThrowsAnyAsync<IOException>(() => Local.StatusAsync(default));
        Assert.Equal((UnixFileMode)493, File.GetUnixFileMode(Files.DirectoryPath));
        Assert.Equal(0, _requests);
    }

    [LinuxFact]
    public async Task FifoAndHardLinkedKeysAreRejectedWithoutBlocking()
    {
        await Login.StartAsync(default);
        var path = Path.Combine(Files.DirectoryPath, Files.StoreId + ".key");
        var original = Path.Combine(_root, "original.key");
        File.Move(path, original);
        Assert.Equal(0, link(original, path));
        await Assert.ThrowsAnyAsync<IOException>(() => Local.StatusAsync(default));
        File.Delete(path);
        Assert.Equal(0, mkfifo(path, 384));
        await Assert.ThrowsAnyAsync<IOException>(() =>
            Local.StatusAsync(default).WaitAsync(TimeSpan.FromSeconds(5))
        );
    }

    [LinuxFact]
    public async Task UnsafeDirectoryDuringLogoutLeavesRetryableFileCleanup()
    {
        if (!OperatingSystem.IsLinux())
            return;
        await Complete(Login, await Login.StartAsync(default));
        File.SetUnixFileMode(Files.DirectoryPath, (UnixFileMode)320);
        await Assert.ThrowsAsync<LoginRequiredException>(() => Local.LogoutAsync(default));
        Assert.Equal("signed_out", (await Local.StatusAsync(default)).State);
        File.SetUnixFileMode(Files.DirectoryPath, (UnixFileMode)448);
        await Local.LogoutAsync(default);
        Assert.Empty(Directory.GetFiles(Files.DirectoryPath));
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int link(string existing, string target);

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int mkfifo(string path, int mode);

    private sealed class CancelledNative(int stage) : INativeTokenKeyStore
    {
        private int _reads;

        public byte[]? Read()
        {
            if (stage == 0 || _reads++ > 0)
                throw new OperationCanceledException();
            return null;
        }

        public void Write(byte[] key)
        {
            if (stage == 1)
                throw new OperationCanceledException();
        }

        public void Delete() => throw new OperationCanceledException();
    }

    internal sealed class FakeNative : INativeTokenKeyStore
    {
        internal bool FailRead,
            FailWrite,
            FailDelete,
            FailReadBack;
        internal int Reads,
            Deletes;
        private byte[]? _key;

        public byte[]? Read()
        {
            Reads++;
            if (FailRead || (FailReadBack && Reads > 1))
                throw new IOException("Unavailable");
            return _key?.ToArray();
        }

        public void Write(byte[] key)
        {
            if (FailWrite)
                throw new IOException("Unavailable");
            _key = key.ToArray();
        }

        public void Delete()
        {
            Deletes++;
            if (FailDelete)
                throw new IOException("Unavailable");
            _key = null;
        }
    }
}
