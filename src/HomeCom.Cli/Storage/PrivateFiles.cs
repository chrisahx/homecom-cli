using System.Security.AccessControl;
using System.Security.Principal;

namespace HomeCom.Cli.Storage;

internal static class PrivateFiles
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerDirectory = OwnerReadWrite | UnixFileMode.UserExecute;

    internal static void PrepareDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            PrepareWindowsDirectory(path);
            return;
        }

        Directory.CreateDirectory(path, OwnerDirectory);
        RejectLink(path);
        File.SetUnixFileMode(path, OwnerDirectory);
    }

    internal static FileStream Open(string path, FileShare share)
    {
        RejectLink(path);
        if (OperatingSystem.IsWindows())
            return OpenWindowsFile(path, share);

        var stream = new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = share,
                UnixCreateMode = OwnerReadWrite,
            }
        );
        try
        {
            File.SetUnixFileMode(stream.SafeFileHandle, OwnerReadWrite);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileStream OpenWindowsFile(string path, FileShare share)
    {
        var security = new FileSecurity();
        RestrictWindows(security, InheritanceFlags.None);
        var file = new FileInfo(path);
        var stream = file.Create(
            FileMode.OpenOrCreate,
            FileSystemRights.FullControl,
            share,
            4096,
            FileOptions.None,
            security
        );
        try
        {
            stream.SetAccessControl(security);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void PrepareWindowsDirectory(string path)
    {
        var security = new DirectorySecurity();
        RestrictWindows(
            security,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
        );
        var directory = new DirectoryInfo(path);
        directory.Create(security);
        RejectLink(path);
        directory.SetAccessControl(security);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RestrictWindows(FileSystemSecurity security, InheritanceFlags flags)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User
            ?? throw new IOException("Unable to determine the local Windows user.");
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(
            new FileSystemAccessRule(
                user,
                FileSystemRights.FullControl,
                flags,
                PropagationFlags.None,
                AccessControlType.Allow
            )
        );
    }

    private static void RejectLink(string path)
    {
        if (
            new FileInfo(path).LinkTarget is not null
            || (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        )
            throw new UnauthorizedAccessException(
                "HomeCom local state cannot use linked directories or files."
            );
    }
}
