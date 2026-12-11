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
            catch (IOException ex) when (IsLockContention(ex))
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

    // .NET reports sharing violations as Win32 32/33 or Unix EAGAIN (11).
    private static bool IsLockContention(IOException error) =>
        error is not LocalStorageException && (error.HResult & 0xFFFF) is 11 or 32 or 33;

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
