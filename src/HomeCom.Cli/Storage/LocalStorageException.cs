namespace HomeCom.Cli.Storage;

internal enum StorageStage
{
    StatePreparation,
    LockAcquisition,
    LockTimeout,
    MetadataInspection,
    UnsafeKeyPath,
    KeyRead,
    KeyCreation,
    DirectoryFlush,
}

// Only allowlisted stage information crosses the command-output boundary.
internal sealed class LocalStorageException(StorageStage stage) : IOException
{
    internal string Guidance =>
        stage switch
        {
            StorageStage.StatePreparation =>
                "state_preparation: Check access to the configured local state directory.",
            StorageStage.LockAcquisition =>
                "lock_acquisition: Check access to the local state lock file.",
            StorageStage.LockTimeout =>
                "lock_timeout: Another HomeCom command holds the state lock; wait and retry.",
            StorageStage.MetadataInspection =>
                "metadata_inspection: Could not verify local filesystem metadata on this platform. Use a supported platform and filesystem.",
            StorageStage.UnsafeKeyPath =>
                "unsafe_key_path: Verify key-path ownership, permissions and absence of links. Existing key permissions were not changed.",
            StorageStage.KeyRead =>
                "key_read: Check access to the original configuration and file key; preserve existing keys.",
            StorageStage.KeyCreation =>
                "key_creation: Check configuration-directory access and available storage; preserve existing keys.",
            StorageStage.DirectoryFlush =>
                "directory_flush: The filesystem could not durably save the key directory. Use storage supporting directory flush and retry.",
            _ => "local_storage: Check local storage access.",
        };

    internal static T Run<T>(StorageStage stage, Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (Exception ex)
            when (ex is not LocalStorageException
                && ex is IOException or UnauthorizedAccessException
            )
        {
            throw new LocalStorageException(stage);
        }
    }

    internal static void Run(StorageStage stage, Action operation) => Run(stage, () =>
        {
            operation();
            return true;
        });
}
