using System.Text.Json;
using HomeCom.Cli.Output;
using HomeCom.Cli.Storage;
using Spectre.Console;

namespace HomeCom.Tests.Cli;

public sealed class StorageFailureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StorageStagesAreAllowlistedAndUseTheExistingOutputStream(bool json)
    {
        foreach (var stage in Enum.GetValues<StorageStage>())
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var output = new CommandOutput(json, false, stdout, stderr, AnsiConsole.Console);
            var failure = Assert.Throws<LocalStorageException>(() =>
                LocalStorageException.Run(stage, () =>
                    throw new IOException(
                        "/secret/path key-id synthetic-token https://secret.invalid/?code=private"
                    )
                )
            );
            Assert.Equal(1, output.Failure(failure));
            var text = json ? stdout.ToString() : stderr.ToString();
            Assert.Equal("", json ? stderr.ToString() : stdout.ToString());
            Assert.Contains("local_state_error", text);
            Assert.DoesNotContain("secret", text);
            Assert.DoesNotContain("key-id", text);
            Assert.DoesNotContain("synthetic-token", text);
            Assert.DoesNotContain("https:", text);
            if (json)
            {
                using var document = JsonDocument.Parse(text);
                Assert.Contains(
                    ":",
                    document.RootElement.GetProperty("error").GetProperty("message").GetString()!
                );
            }
        }
    }

    [Theory]
    [InlineData(11, false, true)]
    [InlineData(35, true, true)]
    [InlineData(11, true, false)]
    [InlineData(35, false, false)]
    [InlineData(32, true, true)]
    [InlineData(33, false, true)]
    [InlineData(unchecked((int)0x80070020), true, true)]
    [InlineData(13, true, false)]
    [InlineData(5, false, false)]
    public void LockContentionUsesPlatformSpecificWouldBlockErrors(
        int code,
        bool macOS,
        bool expected
    )
    {
        Assert.Equal(
            expected,
            LocalStore.IsLockContention(new IOException("synthetic", code), macOS)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TypedStorageValidationNeverCountsAsLockContention(bool macOS)
    {
        Assert.False(
            LocalStore.IsLockContention(
                new LocalStorageException(StorageStage.MetadataInspection),
                macOS
            )
        );
    }

    [Fact]
    public async Task ContendedLockCanBeAcquiredAfterTheHolderReleasesIt()
    {
        var root = Path.Combine(
            TestDirectories.TemporaryRoot,
            "homecom-contention-" + Guid.NewGuid()
        );
        try
        {
            var store = new LocalStore(root);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var held = await store.LockAsync(timeout.Token);
            Task<FileStream> waiting;
            try
            {
                waiting = new LocalStore(root).LockAsync(timeout.Token);
                await Task.Delay(250, timeout.Token);
                Assert.False(waiting.IsCompleted);
            }
            finally
            {
                await held.DisposeAsync();
            }
            await using var acquired = await waiting;
            Assert.True(acquired.CanWrite);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [LinuxFact]
    public async Task DeterministicUnsafeLockFileFailsWithoutContentionRetry()
    {
        var root = Path.Combine(TestDirectories.TemporaryRoot, "homecom-lock-" + Guid.NewGuid());
        try
        {
            PrivateFiles.PrepareDirectory(root);
            var path = Path.Combine(root, "state.lock");
            File.WriteAllText(path, "fixture");
            var alias = Path.Combine(root, "alias");
            Assert.Equal(0, link(path, alias));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Assert.ThrowsAsync<LocalStorageException>(() =>
                new LocalStore(root).LockAsync(timeout.Token)
            );
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int link(string existing, string target);
}
