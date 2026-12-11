using System.Security.Cryptography;
using System.Text;
using HomeCom.Cli.Storage;

namespace HomeCom.Cli.Auth;

internal sealed class FileTokenKeys(LocalStore store, Func<string, string?> environment)
{
    private static string Identity(string path) =>
        OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal string StoreId => Hash(Identity(store.DatabasePath));
    internal string DirectoryPath
    {
        get
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ConfigDirectory()));
            PrivateFiles.RejectLinkedPath(root);
            var state = store.StateDirectory;
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (
                root.Equals(state, comparison)
                || root.StartsWith(state + Path.DirectorySeparatorChar, comparison)
            )
                throw new LoginRequiredException(
                    "The file-key directory must be outside the database directory. Restore the original configuration or use a separate data directory."
                );
            return root;
        }
    }

    private string ConfigDirectory()
    {
        if (!OperatingSystem.IsLinux())
            return Path.Combine(
                System.Environment.GetFolderPath(
                    OperatingSystem.IsMacOS()
                        ? System.Environment.SpecialFolder.ApplicationData
                        : System.Environment.SpecialFolder.LocalApplicationData
                ),
                "homecom-keys"
            );
        var configured = environment("XDG_CONFIG_HOME");
        var root =
            configured is not null && Path.IsPathFullyQualified(configured)
                ? configured
                : Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
                    ".config"
                );
        return Path.Combine(root, "homecom", "keys");
    }

    internal string LocationId => Hash(Identity(Path.Combine(DirectoryPath, StoreId + ".key")));

    internal void ValidateLocation(string? recorded)
    {
        if (recorded != LocationId)
            throw new LoginRequiredException(
                "The file-key location has changed. Restore the original database and configuration locations, or restore them to log out before logging in again."
            );
    }

    // All operations are called while LocalStore.LockAsync is held.
    internal byte[]? LoadExisting() => LocalStorageException.Run(StorageStage.KeyRead, () =>
        {
            try
            {
                // Unlike Exists, GetAttributes does not treat access failures as absence.
                File.GetAttributes(DirectoryPath);
                return Read();
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        });

    internal byte[] Load(bool create) =>
        LocalStorageException.Run(create ? StorageStage.KeyCreation : StorageStage.KeyRead, () =>
            LoadCore(create)
        );

    private byte[] LoadCore(bool create)
    {
        if (create)
            PrivateKeyFile.PrepareDirectory(DirectoryPath);
        try
        {
            return Read();
        }
        catch (FileNotFoundException) when (create)
        {
            return Create();
        }
        catch (FileNotFoundException)
        {
            throw new LoginRequiredException(
                "The recorded file key is missing. Restore the original key and locations, or log out and log in again."
            );
        }
    }

    private byte[] Read()
    {
        using var existing = PrivateKeyFile.Open(DirectoryPath, StoreId + ".key", false);
        if (existing.Length != 32)
            throw new LoginRequiredException(
                "The file key is incomplete or invalid. Restore the original key; remove an unbound orphan manually before retrying login."
            );
        var bytes = new byte[32];
        try
        {
            existing.ReadExactly(bytes);
            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    private byte[] Create()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        try
        {
            using var file = PrivateKeyFile.Open(DirectoryPath, StoreId + ".key", true);
            file.Write(bytes);
            file.Flush(flushToDisk: true);
            PrivateKeyFile.FlushDirectory(DirectoryPath);
            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    internal void Delete(string? location)
    {
        ValidateLocation(location);
        PrivateKeyFile.Delete(DirectoryPath, StoreId + ".key");
    }
}
