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
            PrivateKeyFile.ValidateRegularFile(stream.SafeFileHandle);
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
            PrivateKeyFile.ValidateRegularFile(stream.SafeFileHandle);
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
    internal static void RestrictWindows(FileSystemSecurity security, InheritanceFlags flags)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User
            ?? throw new IOException("Unable to determine the local Windows user.");
        security.SetOwner(user);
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

    internal static void RejectLinkedPath(string path)
    {
        for (
            string? current = Path.GetFullPath(path);
            current is not null;
            current = Path.GetDirectoryName(current)
        )
        {
            RejectLink(current);
            ValidatePathSpelling(current);
        }
    }

    private static void ValidatePathSpelling(string path)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            return;
        if (OperatingSystem.IsWindows())
        {
            PrivateKeyFile.ValidateWindowsPath(path);
            return;
        }
        var parent = Path.GetDirectoryName(path);
        if (parent is null || !Path.Exists(path))
            return;
        if (
            !Directory
                .EnumerateFileSystemEntries(parent)
                .Any(entry => entry.Equals(path, StringComparison.Ordinal))
        )
            throw new UnauthorizedAccessException(
                "HomeCom storage cannot use alternate path spellings or aliases."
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
