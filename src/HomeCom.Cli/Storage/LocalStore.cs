using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomeCom.Cli.Storage;

internal sealed class LocalStore(string directory)
{
    private string DirectoryPath
    {
        get
        {
            try
            {
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
                PrivateFiles.RejectLinkedPath(path);
                return path;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                throw new IOException("Invalid HomeCom state directory.");
            }
        }
    }
    internal string DatabasePath => Path.Combine(DirectoryPath, "homecom.db");
    internal string StateDirectory => DirectoryPath;

    internal async Task<FileStream> LockAsync(CancellationToken ct)
    {
        LocalStorageException.Run(StorageStage.StatePreparation, () =>
            PrivateFiles.PrepareDirectory(DirectoryPath)
        );
        var path = Path.Combine(DirectoryPath, "state.lock");
        var wait = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return PrivateFiles.Open(path, FileShare.None);
            }
            catch (IOException ex) when (IsLockContention(ex, OperatingSystem.IsMacOS()))
            {
                if (wait.Elapsed >= TimeSpan.FromSeconds(20))
                    throw new LocalStorageException(StorageStage.LockTimeout);
                await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            }
            catch (Exception ex)
                when (ex is not LocalStorageException
                    && ex is IOException or UnauthorizedAccessException
                )
            {
                throw new LocalStorageException(StorageStage.LockAcquisition);
            }
        }
    }

    // .NET can report Win32 sharing violations or a raw Unix errno.
    // EAGAIN/EWOULDBLOCK is 35 on Darwin, not Linux's 11.
    internal static bool IsLockContention(IOException error, bool macOS) =>
        error is not LocalStorageException
        && ((error.HResult & 0xFFFF) is 32 or 33 || (error.HResult & 0xFFFF) == (macOS ? 35 : 11));

    // Call under the state lock, including the first time migrations are applied.
    internal async Task<LocalDatabase> OpenAsync(CancellationToken ct)
    {
        using (
            LocalStorageException.Run(StorageStage.StatePreparation, () =>
                PrivateFiles.Open(DatabasePath, FileShare.ReadWrite)
            )
        ) { }
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
            DefaultTimeout = 5,
        };
        var db = new LocalDatabase(
            new DbContextOptionsBuilder<LocalDatabase>().UseSqlite(connection.ToString()).Options
        );
        try
        {
            await db.Database.MigrateAsync(ct);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }
}
