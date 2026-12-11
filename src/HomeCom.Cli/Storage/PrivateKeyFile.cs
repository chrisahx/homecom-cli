using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace HomeCom.Cli.Storage;

// No permission repair and no OpenOrCreate: an existing key must already be private.
internal static class PrivateKeyFile
{
    private const UnixFileMode DirectoryMode = (UnixFileMode)448; // 0700

    internal static void PrepareDirectory(string directory)
    {
        PrivateFiles.RejectLinkedPath(directory);
        if (OperatingSystem.IsWindows())
        {
            PrepareWindowsDirectory(directory);
            return;
        }
        if (Path.GetFileName(directory) == "keys")
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!, DirectoryMode);
        Directory.CreateDirectory(directory, DirectoryMode);
        ValidateAncestors(directory);
    }

    internal static FileStream Open(string directory, string name, bool create)
    {
        PrivateFiles.RejectLinkedPath(directory);
        if (OperatingSystem.IsWindows())
            return OpenWindows(directory, name, create);
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new IOException("Private key files are unsupported on this platform.");
        if (!Directory.Exists(directory))
            throw new FileNotFoundException("The recorded file key directory is missing.");
        ValidateAncestors(directory);
        using var parent = OpenUnix(directory);
        ValidateUnix(parent, directory: true);
        var handle = OpenUnixKey(parent, name, create);
        try
        {
            ValidateUnix(handle, directory: false);
            return new FileStream(handle, create ? FileAccess.ReadWrite : FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenUnixKey(SafeFileHandle parent, string name, bool create)
    {
        var flags = OperatingSystem.IsMacOS() ? 0x100 | 0x4 | 0x1000000 : 0x20000 | 0x800 | 0x80000; // NOFOLLOW | NONBLOCK | CLOEXEC
        if (create)
            flags |= OperatingSystem.IsMacOS() ? 0x200 | 0x800 | 2 : 0x40 | 0x80 | 2;
        var fd = OpenKeyDescriptor(parent.DangerousGetHandle().ToInt32(), name, flags);
        if (fd >= 0)
            return new SafeFileHandle((IntPtr)fd, true);
        var error = Marshal.GetLastPInvokeError();
        if (error == 2)
            throw new FileNotFoundException("The recorded file key is missing.");
        if (error == (OperatingSystem.IsMacOS() ? 62 : 40)) // ELOOP / NOFOLLOW
            throw Unsafe();
        throw new LocalStorageException(create ? StorageStage.KeyCreation : StorageStage.KeyRead);
    }

    private static int OpenKeyDescriptor(int directory, string name, int flags) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? OpenAtDarwinArm64(directory, name, flags, 0, 0, 0, 0, 0, 384)
            : openat(directory, name, flags, 384);

    internal static void FlushDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
            return;
        using var handle = OpenUnix(directory);
        if (fsync(handle) != 0)
            throw new LocalStorageException(StorageStage.DirectoryFlush);
    }

    internal static void Delete(string directory, string name)
    {
        // Missing files are already cleaned up; unsafe existing files are never followed.
        try
        {
            using var file = Open(directory, name, false);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        File.Delete(Path.Combine(directory, name));
        FlushDirectory(directory);
    }

    private static SafeFileHandle OpenUnix(string path)
    {
        var flags = OperatingSystem.IsMacOS()
            ? 0x100 | 0x100000 | 0x1000000
            : 0x20000 | 0x10000 | 0x80000; // NOFOLLOW | DIRECTORY | CLOEXEC
        var fd = open(path, flags, 0);
        if (fd < 0)
            throw Unsafe();
        return new SafeFileHandle((IntPtr)fd, true);
    }

    private static void ValidateAncestors(string directory)
    {
        PrivateFiles.RejectLinkedPath(directory);
        using (var dedicated = OpenUnix(directory))
            ValidateUnix(dedicated, directory: true);
        if (Path.GetFileName(directory) == "keys")
        {
            using var dedicatedParent = OpenUnix(Path.GetDirectoryName(directory)!);
            ValidateUnix(dedicatedParent, directory: true);
        }
        var ancestors = new Stack<string>();
        for (
            var path = Path.GetDirectoryName(directory);
            path is not null;
            path = Path.GetDirectoryName(path)
        )
            ancestors.Push(path);
        var privateBoundary = false;
        foreach (var path in ancestors)
        {
            using var handle = OpenUnix(path);
            var metadata = UnixFileMetadata.Read(handle);
            // Evaluate from the root: a private user-owned boundary must itself have
            // trusted ancestry. Writable descendants behind it are not reachable by
            // other users, but must still be owned by this user (or root).
            if (!metadata.IsDirectory || !metadata.IsTrustedAncestorWithin(privateBoundary))
                throw Unsafe();
            privateBoundary |= metadata.IsPrivate(448);
        }
    }

    private static void ValidateUnix(SafeFileHandle handle, bool directory)
    {
        var metadata = UnixFileMetadata.Read(handle);
        var validType = directory ? metadata.IsDirectory : metadata.IsRegular;
        var validAccess = metadata.IsPrivate(directory ? 448 : 384);
        if (!validType || !validAccess)
            throw Unsafe();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileStream OpenWindows(string directory, string name, bool create)
    {
        if (!Directory.Exists(directory))
            throw new FileNotFoundException("The recorded file key directory is missing.");
        ValidateWindows(new DirectoryInfo(directory).GetAccessControl());
        var file = new FileInfo(Path.Combine(directory, name));
        PrivateFiles.RejectLinkedPath(file.FullName);
        if (create)
        {
            var acl = new FileSecurity();
            PrivateFiles.RestrictWindows(acl, InheritanceFlags.None);
            return file.Create(
                FileMode.CreateNew,
                FileSystemRights.FullControl,
                FileShare.None,
                4096,
                FileOptions.WriteThrough,
                acl
            );
        }
        return ReadWindows(file.FullName);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileStream ReadWindows(string path)
    {
        var handle = CreateFileW(path, 0x80020000, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            if (Marshal.GetLastPInvokeError() is 2 or 3)
                throw new FileNotFoundException("The recorded file key is missing.");
            throw Unsafe();
        }
        var stream = new FileStream(handle, FileAccess.Read);
        try
        {
            ValidateRegularFile(handle);
            ValidateWindows(stream.GetAccessControl());
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void PrepareWindowsDirectory(string directory)
    {
        var security = new DirectorySecurity();
        PrivateFiles.RestrictWindows(
            security,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
        );
        new DirectoryInfo(directory).Create(security);
        PrivateFiles.RejectLinkedPath(directory);
        ValidateWindows(new DirectoryInfo(directory).GetAccessControl());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ValidateWindows(FileSystemSecurity security)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!Equals(security.GetOwner(typeof(SecurityIdentifier)), identity.User))
            throw Unsafe();
        foreach (
            FileSystemAccessRule rule in security.GetAccessRules(
                true,
                true,
                typeof(SecurityIdentifier)
            )
        )
            if (
                rule.AccessControlType == AccessControlType.Allow
                && !Equals(rule.IdentityReference, identity.User)
            )
                throw Unsafe();
    }

    internal static void ValidateRegularFile(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            if (
                !GetFileInformationByHandle(handle, out var information)
                || (information.Attributes & (0x400u | 0x10u)) != 0
                || information.Links != 1
            )
                throw Unsafe();
            return;
        }
        if (!UnixFileMetadata.Read(handle).IsRegular)
            throw new LocalStorageException(StorageStage.StatePreparation);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static void ValidateWindowsPath(string path)
    {
        if (
            path.StartsWith(@"\\")
            || Path.GetFileName(path).TrimEnd(' ', '.') != Path.GetFileName(path)
        )
            throw Unsafe();
        if (!Path.Exists(path))
            return;
        using var handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        var final = new System.Text.StringBuilder(32768);
        var length = GetFinalPathNameByHandleW(handle, final, final.Capacity, 0);
        if (length == 0 || length >= final.Capacity)
            throw Unsafe();
        var resolved = final.ToString();
        if (resolved.StartsWith(@"\\?\"))
            resolved = resolved[4..];
        if (
            !Path.TrimEndingDirectorySeparator(resolved)
                .Equals(Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase)
        )
            throw Unsafe();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle handle,
        System.Text.StringBuilder path,
        int capacity,
        uint flags
    );

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation,
            Access,
            Write;
        public uint Volume,
            SizeHigh,
            SizeLow,
            Links,
            IndexHigh,
            IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string path,
        uint access,
        uint share,
        IntPtr security,
        uint disposition,
        uint flags,
        IntPtr template
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle handle,
        out WindowsFileInformation information
    );

    private static IOException Unsafe() => new LocalStorageException(StorageStage.UnsafeKeyPath);

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string path, int flags, int mode);

    [DllImport("libc", SetLastError = true)]
    private static extern int openat(int directory, string path, int flags, int mode);

    // Apple ARM64 puts variadic arguments on the stack, unlike other supported
    // ABIs. openat's mode is variadic: occupy x3-x7 so the ninth argument lands
    // in the first stack slot. The ordinary four-argument import would pass mode
    // in x3 and create a file with unrelated stack bytes as its permissions.
    // https://developer.apple.com/documentation/xcode/writing-arm64-code-for-apple-platforms
    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAtDarwinArm64(
        int directory,
        string path,
        int flags,
        nint x3,
        nint x4,
        nint x5,
        nint x6,
        nint x7,
        int mode
    );

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(SafeFileHandle fd);
}
