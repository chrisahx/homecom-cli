namespace HomeCom.Tests.Cli;

// XDG path tests must never inspect or write a developer's real Windows/macOS key root.
internal sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
            Skip = "Requires an isolated XDG_CONFIG_HOME (Linux).";
    }
}

internal sealed class LinuxTheoryAttribute : TheoryAttribute
{
    public LinuxTheoryAttribute()
    {
        if (!OperatingSystem.IsLinux())
            Skip = "Requires an isolated XDG_CONFIG_HOME (Linux).";
    }
}
