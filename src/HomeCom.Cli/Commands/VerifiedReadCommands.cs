using System.ComponentModel;
using HomeCom.Cli.Output;
using HomeCom.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace HomeCom.Cli.Commands;

internal class VerifiedReadSettings : Settings
{
    [CommandOption("--device <GATEWAY-ID>")]
    [Description(
        "Required gateway ID from 'homecom devices list'. No default gateway, even when only one exists."
    )]
    public string? Device { get; init; }

    internal string RequiredDevice() =>
        !string.IsNullOrWhiteSpace(Device)
            ? Device
            : throw new InvalidArgumentsException(
                "--device is required; no gateway is selected implicitly."
            );
}

internal sealed class EnergySettings : VerifiedReadSettings
{
    [CommandOption("--date <DATE>")]
    [Description(
        "Day as YYYY-MM-DD, today or yesterday. Relative values require --timezone or HOMECOM_TIME_ZONE."
    )]
    public string? Date { get; init; }

    [CommandOption("--month <MONTH>")]
    [Description(
        "Month as YYYY-MM, today (current month) or yesterday (month containing yesterday). Relative values require a timezone."
    )]
    public string? Month { get; init; }

    [CommandOption("--year <YEAR>")]
    [Description(
        "Year as YYYY, today (current year) or yesterday (year containing yesterday). Relative values require a timezone."
    )]
    public string? Year { get; init; }

    [CommandOption("--lifetime")]
    [Description(
        "Read lifetime counters with unknown reset history. Cannot combine with --timezone or --resolution."
    )]
    public bool Lifetime { get; init; }

    [CommandOption("--timezone <IANA-ZONE>")]
    [Description(
        "Calendar basis, e.g. Europe/Stockholm; overrides HOMECOM_TIME_ZONE. Required for relative periods if the environment is unset; optional for absolute periods. Not a verified device timezone."
    )]
    public string? Timezone { get; init; }

    [CommandOption("--resolution <RESOLUTION>")]
    [Description(
        "For --date only: auto (default), hourly or daily. Auto tries hourly readings with a bounded daily fallback for missing older data, not permission/rate failures."
    )]
    public string? Resolution { get; init; }

    [CommandOption("--domain <DOMAIN>")]
    [Description(
        "Energy category: all (default), total, heating or hot-water. Produced heat and recorded electricity remain separate."
    )]
    public string Domain { get; init; } = "all";

    [CommandOption("--details")]
    [Description(
        "Show individual energy buckets in human output. Does not change requests or JSON output."
    )]
    public bool Details { get; init; }
}

internal sealed class ProbeSettings : VerifiedReadSettings
{
    [CommandOption("--probe")]
    [Description(
        "Perform bounded live reads of catalogue resources, discovered circuits and a current UTC-month recording sample. Without this flag, no network requests or availability checks are made."
    )]
    public bool Probe { get; init; }
}

internal sealed class EnergyCommand(
    HomeComClient client,
    CommandOutput output,
    Func<string, string?> environment,
    TimeProvider clock
) : AsyncCommand<EnergySettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        EnergySettings settings,
        CancellationToken ct
    )
    {
        var device = settings.RequiredDevice();
        var configuredZone = settings.Lifetime ? null : environment("HOMECOM_TIME_ZONE");
        var zone = settings.Timezone
            ?? (string.IsNullOrWhiteSpace(configuredZone) ? null : configuredZone);
        var period = EnergyPeriod.Create(
            settings.Date,
            settings.Month,
            settings.Year,
            settings.Lifetime,
            settings.Resolution,
            zone,
            settings.Timezone is null ? "environment" : "option",
            clock
        );
        var result = await client.ReadEnergyAsync(device, period, settings.Domain, ct);
        return output.Aggregate(result, result.Resources, result.HasUsableData, () =>
            EnergyHuman.Render(output.Console, result, settings.Details)
        );
    }
}

internal sealed class CircuitsCommand(HomeComClient client, CommandOutput output)
    : AsyncCommand<VerifiedReadSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        VerifiedReadSettings settings,
        CancellationToken ct
    )
    {
        var result = await client.DiscoverCircuitsAsync(settings.RequiredDevice(), ct);
        return output.Aggregate(result, result.Resources, result.HasUsableData);
    }
}

internal sealed class SnapshotCommand(HomeComClient client, CommandOutput output)
    : AsyncCommand<VerifiedReadSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        VerifiedReadSettings settings,
        CancellationToken ct
    )
    {
        var result = await client.ReadStatusAsync(settings.RequiredDevice(), ct);
        var resources = result.Discovery.Resources.Concat(result.Snapshot.Resources).ToArray();
        return output.Aggregate(result, resources, resources.Any(r => r.Outcome == "success"), () =>
            EnergyHuman.Resources(output.Console, resources)
        );
    }
}

internal sealed class InfoCommand(HomeComClient client, CommandOutput output)
    : AsyncCommand<VerifiedReadSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        VerifiedReadSettings settings,
        CancellationToken ct
    )
    {
        var result = await client.ReadInfoAsync(settings.RequiredDevice(), ct);
        return output.Aggregate(
            new
            {
                result.ObservedAt,
                result.Resources,
                result.ResourcesComplete,
                Warning = "Explicit installation information may contain identifiers; sanitize before sharing.",
            },
            result.Resources,
            result.Resources.Any(r => r.Outcome == "success")
        );
    }
}

internal sealed class ResourcesCommand(HomeComClient client, CommandOutput output)
    : AsyncCommand<ProbeSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        ProbeSettings settings,
        CancellationToken ct
    )
    {
        var device = settings.RequiredDevice();
        if (!settings.Probe)
            return output.Data(
                new
                {
                    GatewayId = device,
                    Catalogue = HomeComClient.ResourceCatalogue,
                    Warning = "Catalogue only; no live requests or current availability assertions.",
                }
            );
        var result = await client.ProbeResourcesAsync(device, ct);
        var resources = result.Discovery.Resources.Concat(result.Snapshot.Resources).ToArray();
        return output.Aggregate(result, resources, resources.Any(r => r.Outcome == "success"), () =>
            EnergyHuman.Resources(output.Console, resources)
        );
    }
}

internal static class EnergyHuman
{
    internal static void Render(IAnsiConsole console, EnergyResult result, bool details)
    {
        console.Write(
            new Text(
                $"{result.Period.Interval}: {result.Period.TemporalState}; calendar basis: {result.Period.Timezone ?? "unknown"} (device timezone unverified)\n"
            )
        );
        console.Write(SummaryTable(result));
        console.Write(
            new Text(
                "Observed subtotals are not guaranteed complete period totals. Missing buckets are not zero.\n"
            )
        );
        foreach (var series in result.Series)
        {
            console.Write(
                new Text(
                    $"{series.Domain}/{series.Metric} {series.SourceResolution}: populated {series.PopulatedSlots}/{series.RequestedSlots}, missing {series.MissingSlots}, invalid {series.InvalidSlots}\n"
                )
            );
            if (details)
                console.Write(BucketTable(series));
        }
    }

    private static Table SummaryTable(EnergyResult result)
    {
        var table = new Table()
            .AddColumn("Domain")
            .AddColumn("Metric")
            .AddColumn("Observed subtotal / counter")
            .AddColumn("Source");
        foreach (var summary in result.Summaries)
            table.AddRow(
                new Text(summary.Domain),
                new Text(summary.Metric),
                new Text(
                    summary.ObservedSubtotal is { } v ? $"{v:0.###} {summary.Unit}" : "unavailable"
                ),
                new Text(summary.SourceResolution)
            );
        foreach (var input in result.RecordedInput)
            table.AddRow(
                new Text(input.Domain),
                new Text("recorded input (compressor + eheater)"),
                new Text(input.ObservedSubtotal is { } v ? $"{v:0.###} kWh" : "unavailable"),
                new Text("not whole-installation electricity")
            );
        return table;
    }

    private static Table BucketTable(EnergySeries series)
    {
        var table = new Table().AddColumn("Bucket").AddColumn("kWh").AddColumn("Availability");
        foreach (var bucket in series.Buckets)
            table.AddRow(
                new Text(bucket.CalendarLabel),
                new Text(bucket.Value?.ToString("0.###") ?? "unavailable"),
                new Text(bucket.Availability)
            );
        return table;
    }

    internal static void Resources(IAnsiConsole console, IEnumerable<ResourceReadResult> resources)
    {
        var table = new Table()
            .AddColumn("Resource (system / heating / DHW)")
            .AddColumn("Reading / outcome");
        foreach (var resource in resources)
            table.AddRow(
                new Text(resource.ResourcePath),
                new Text(
                    string.Concat(
                        (resource.Payload?.ToString() ?? $"unavailable ({resource.Outcome})").Where(
                            c => !char.IsControl(c)
                        )
                    )
                )
            );
        console.Write(table);
    }
}
