using System.ComponentModel;
using Spectre.Console.Cli;

namespace HomeCom.Cli.Commands;

internal class Settings : CommandSettings;

internal sealed class LoginSettings : Settings
{
    [CommandOption("--start")]
    [Description(
        "Print a browser sign-in URL and save an encrypted pending session. Replaces any previous session; cannot combine with --complete."
    )]
    public bool Start { get; init; }

    [CommandOption("--complete")]
    [Description(
        "Finish a started login using one redirect URL line from redirected stdin. Never pass the redirect as an argument; cannot combine with --start."
    )]
    public bool Complete { get; init; }
}

internal sealed class DeviceSettings : Settings
{
    [CommandArgument(0, "<gateway-id>")]
    [Description(
        "Gateway ID from 'homecom devices list'. Required; no gateway is selected automatically."
    )]
    public string Id { get; init; } = "";
}

internal sealed class ResourceSettings : Settings
{
    [CommandArgument(0, "<resource-path>")]
    [Description(
        "Resource suffix such as /system/info. Begin with /, omit /resource; no URLs, traversal, percent escapes, query or fragment."
    )]
    public string Path { get; init; } = "";

    [CommandOption("--device <GATEWAY-ID>")]
    [Description(
        "Required gateway ID from 'homecom devices list'. No default gateway, even when only one exists."
    )]
    public string? Device { get; init; }
}
