namespace HomeCom.Tests.Cli;

internal static class TestDirectories
{
    // macOS commonly supplies /var/... as TMPDIR, but /var is a symlink.
    internal static string TemporaryRoot => CanonicalDirectory(Path.GetTempPath());

    private static string CanonicalDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.ResolveLinkTarget(true) is { } target)
            return target.FullName;
        return directory.Parent is { } parent
            ? Path.Combine(CanonicalDirectory(parent.FullName), directory.Name)
            : directory.FullName;
    }
}
