namespace HomeCom.Tests.Cli;

internal static class TestDirectories
{
    // macOS commonly supplies /var/... as TMPDIR, but /var is a symlink.
    internal static string TemporaryRoot => CanonicalDirectory(Path.GetTempPath());

    private static string CanonicalDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        // Windows cannot resolve a link target for the drive root itself.
        if (directory.Parent is not { } parent)
            return directory.FullName;
        if (directory.ResolveLinkTarget(true) is { } target)
            return target.FullName;
        return Path.Combine(CanonicalDirectory(parent.FullName), directory.Name);
    }
}
