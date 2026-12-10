using HomeCom.Cli.Output;
using HomeCom.Core;
using Spectre.Console.Cli;

namespace HomeCom.Cli.Commands;

internal sealed class DeviceList(HomeComClient client, CommandOutput output)
    : AsyncCommand<Settings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken ct
    ) => output.Data(await client.ListGatewaysAsync(ct));
}

internal sealed class DeviceGet(HomeComClient client, CommandOutput output)
    : AsyncCommand<DeviceSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        DeviceSettings settings,
        CancellationToken ct
    ) => output.Data(await client.GetGatewayAsync(settings.Id, ct));
}

internal sealed class ResourceGet(HomeComClient client, CommandOutput output)
    : AsyncCommand<ResourceSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        ResourceSettings settings,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(settings.Device))
            throw new InvalidArgumentsException(
                "--device is required; no gateway is selected implicitly."
            );
        return output.Data(await client.ReadResourceAsync(settings.Device, settings.Path, ct));
    }
}
