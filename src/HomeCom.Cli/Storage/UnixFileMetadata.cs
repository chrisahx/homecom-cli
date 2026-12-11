using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HomeCom.Cli.Storage;

// libc stat layouts for the standalone targets. Never guess a layout on another architecture.
internal sealed record UnixFileMetadata(int Mode, uint Owner, long Links)
{
    internal bool IsRegular => (Mode & 0xF000) == 0x8000 && Links == 1;
    internal bool IsDirectory => (Mode & 0xF000) == 0x4000;
    internal bool IsOwned => Owner == geteuid();

    internal bool IsPrivate(int permissions) => IsOwned && (Mode & 0xFFF) == permissions;

    internal bool IsTrustedAncestorWithin(bool privateBoundary) =>
        (IsOwned || Owner == 0) && (privateBoundary || SafeAncestorPermissions);

    private bool SafeAncestorPermissions => (Mode & 18) == 0 || (Owner == 0 && (Mode & 0x200) != 0);

    internal static UnixFileMetadata Read(SafeFileHandle handle)
    {
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw new LocalStorageException(StorageStage.MetadataInspection);
        var stat = Marshal.AllocHGlobal(512);
        try
        {
            if (ReadNativeStat(handle, stat) != 0)
                throw new LocalStorageException(StorageStage.MetadataInspection);
            if (OperatingSystem.IsMacOS())
                return new(
                    (ushort)Marshal.ReadInt16(stat, 4),
                    (uint)Marshal.ReadInt32(stat, 16),
                    (ushort)Marshal.ReadInt16(stat, 6)
                );
            return ReadLinux(stat);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            throw new LocalStorageException(StorageStage.MetadataInspection);
        }
        finally
        {
            Marshal.FreeHGlobal(stat);
        }
    }

    private static UnixFileMetadata ReadLinux(IntPtr stat) =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? new(
                Marshal.ReadInt32(stat, 16),
                (uint)Marshal.ReadInt32(stat, 24),
                Marshal.ReadInt32(stat, 20)
            )
            : new(
                Marshal.ReadInt32(stat, 24),
                (uint)Marshal.ReadInt32(stat, 28),
                Marshal.ReadInt64(stat, 16)
            );

    // Intel macOS still exports legacy fstat with a different struct layout.
    // ARM64 macOS uses the 64-bit inode layout for the unsuffixed symbol.
    private static int ReadNativeStat(SafeFileHandle handle, IntPtr stat) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? FStatDarwinInode64(handle, stat)
            : fstat(handle, stat);

    [DllImport("libc", SetLastError = true)]
    private static extern int fstat(SafeFileHandle fd, IntPtr stat);

    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int FStatDarwinInode64(SafeFileHandle fd, IntPtr stat);

    [DllImport("libc")]
    private static extern uint geteuid();
}
