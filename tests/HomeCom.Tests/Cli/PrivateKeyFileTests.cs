using System.Security.AccessControl;
using System.Security.Principal;
using HomeCom.Cli.Storage;

namespace HomeCom.Tests.Cli;

public sealed class PrivateKeyFileTests
{
    [Fact]
    public void KeyFilesArePrivateAndNeverTruncatedOrPermissionRepaired()
    {
        var root = Path.Combine(TestDirectories.TemporaryRoot, "homecom-private-" + Guid.NewGuid());
        try
        {
            PrivateKeyFile.PrepareDirectory(root);
            using (var file = PrivateKeyFile.Open(root, "test.key", create: true))
            {
                file.Write(new byte[32]);
                file.Flush(true);
            }
            Assert.ThrowsAny<IOException>(() =>
                PrivateKeyFile.Open(root, "test.key", create: true)
            );
            using (var file = PrivateKeyFile.Open(root, "test.key", create: false))
                Assert.Equal(32, file.Length);
            if (OperatingSystem.IsWindows())
                CheckWindowsAcl(Path.Combine(root, "test.key"));
            else
            {
                Assert.Equal((UnixFileMode)448, File.GetUnixFileMode(root));
                Assert.Equal(
                    (UnixFileMode)384,
                    File.GetUnixFileMode(Path.Combine(root, "test.key"))
                );
            }
            PrivateKeyFile.Delete(root, "test.key");
            PrivateKeyFile.Delete(root, "test.key");
            Assert.Empty(Directory.GetFiles(root));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [LinuxTheory]
    [InlineData(448, true)]
    [InlineData(493, false)]
    public void WritableAncestorsRequireAnEnclosingPrivateBoundary(int boundaryMode, bool allowed)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(TestDirectories.TemporaryRoot, "homecom-trust-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(root);
            File.SetUnixFileMode(root, (UnixFileMode)boundaryMode);
            var shared = Path.Combine(root, "shared");
            Directory.CreateDirectory(shared);
            File.SetUnixFileMode(shared, (UnixFileMode)511);
            var keys = Path.Combine(shared, "homecom", "keys");
            if (allowed)
                PrivateKeyFile.PrepareDirectory(keys);
            else
                Assert.ThrowsAny<IOException>(() => PrivateKeyFile.PrepareDirectory(keys));
            Assert.Equal((UnixFileMode)511, File.GetUnixFileMode(shared));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [LinuxFact]
    public void OpenedMetadataMatchesKnownFileAndDirectoryFixtures()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            TestDirectories.TemporaryRoot,
            "homecom-metadata-" + Guid.NewGuid()
        );
        try
        {
            PrivateKeyFile.PrepareDirectory(root);
            using var file = PrivateKeyFile.Open(root, "metadata.key", true);
            var metadata = UnixFileMetadata.Read(file.SafeFileHandle);
            Assert.True(metadata.IsRegular);
            Assert.True(metadata.IsOwned);
            Assert.Equal(1, metadata.Links);
            Assert.Equal(384, metadata.Mode & 0xFFF);
            Assert.Equal((UnixFileMode)384, File.GetUnixFileMode(file.SafeFileHandle));
            using var directory = new Microsoft.Win32.SafeHandles.SafeFileHandle(
                (IntPtr)open(root, 0x10000),
                true
            );
            Assert.False(directory.IsInvalid);
            var parent = UnixFileMetadata.Read(directory);
            Assert.True(parent.IsDirectory);
            Assert.True(parent.IsOwned);
            Assert.Equal(448, parent.Mode & 0xFFF);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int open(string path, int flags);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CheckWindowsAcl(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new FileInfo(path).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        Assert.Equal(identity.User, acl.GetOwner(typeof(SecurityIdentifier)));
        foreach (
            FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier))
        )
            Assert.Equal(identity.User, rule.IdentityReference);
    }
}
