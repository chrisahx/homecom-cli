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
            Assert.Throws<IOException>(() => PrivateKeyFile.Open(root, "test.key", create: true));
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
