using Spectre.Console.Cli;

namespace HomeCom.Cli.Commands;

internal class Settings : CommandSettings;

internal sealed class LoginSettings : Settings
{
    [CommandOption("--start")]
    public bool Start { get; init; }

    [CommandOption("--complete")]
    public bool Complete { get; init; }
}

internal sealed class DeviceSettings : Settings
{
    [CommandArgument(0, "<gateway-id>")]
    public string Id { get; init; } = "";
}

internal sealed class ResourceSettings : Settings
{
    [CommandArgument(0, "<resource-path>")]
    public string Path { get; init; } = "";

    [CommandOption("--device <GATEWAY-ID>")]
    public string? Device { get; init; }
}
