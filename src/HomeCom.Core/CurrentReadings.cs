using System.Text.Json;

namespace HomeCom.Core;

public sealed record Circuit(string Family, string Id, string ResourcePath);

public sealed record CircuitDiscoveryResult(
    DateTimeOffset ObservedAt,
    IReadOnlyList<Circuit> Circuits,
    IReadOnlyList<ResourceReadResult> Resources
)
{
    public bool ResourcesComplete => Resources.All(r => r.Outcome == "success");
    public bool HasUsableData => Resources.Any(r => r.Outcome == "success");
}

public sealed record HomeComStatus(CircuitDiscoveryResult Discovery, ResourceSnapshot Snapshot);

public sealed record ResourceCatalogueEntry(
    string ResourcePath,
    string Source,
    string Verification
);

public sealed partial class HomeComClient
{
    private static readonly string[] BaseStatusPaths =
    [
        "/system/sensors/temperatures/outdoor_t1",
        "/heatSources/actualSupplyTemperature",
        "/heatSources/returnTemperature",
        "/heatSources/actualModulation",
        "/heatSources/actualHeatDemand",
        "/heatSources/chStatus",
        "/heatSources/compressor/status",
        "/heatSources/Source/eHeater/status",
        "/heatSources/workingTime/totalSystem",
        "/heatSources/hs1/numberOfStarts",
    ];
    private static readonly string[] HeatingSuffixes =
    [
        "currentRoomSetpoint",
        "operationMode",
        "currentSuWiMode",
    ];
    private static readonly string[] DhwSuffixes =
    [
        "actualTemp",
        "operationMode",
        "currentTemperatureLevel",
        "charge",
    ];
    private static readonly string[] InfoPaths = ["/system/info", "/heatSources/info"];
    private static readonly string[] OptionalPaths =
    [
        "/heatSources/systemPressure",
        "/system/appliance/model",
        "/heatSources/emon/coolingConsumption",
        "/heatSources/emon/poolConsumption",
    ];

    public static IReadOnlyList<ResourceCatalogueEntry> ResourceCatalogue =>
        BaseStatusPaths
            .Concat(InfoPaths)
            .Concat(new[] { "/heatingCircuits", "/dhwCircuits" })
            .Concat(new[] { "total", "ch", "dhw" }.Select(d => $"/heatSources/emon/{d}Consumption"))
            .Select(p => new ResourceCatalogueEntry(
                p,
                "docs/readable-resources.md",
                "survey-readable; not current availability"
            ))
            .Concat(
                OptionalPaths.Select(p => new ResourceCatalogueEntry(
                    p,
                    "docs/readable-resources.md",
                    "survey-failed; not permanent capability"
                ))
            )
            .Concat(
                HeatingSuffixes.Select(s => new ResourceCatalogueEntry(
                    $"/heatingCircuits/{{discovered-id}}/{s}",
                    "docs/readable-resources.md",
                    "discovered circuit template"
                ))
            )
            .Concat(
                DhwSuffixes.Select(s => new ResourceCatalogueEntry(
                    $"/dhwCircuits/{{discovered-id}}/{s}",
                    "docs/readable-resources.md",
                    "discovered circuit template"
                ))
            )
            .Concat(
                new[] { "total", "ch", "dhw" }.SelectMany(d =>
                    Metrics.Select(m => new ResourceCatalogueEntry(
                        $"/recordings/heatSources/emon/{d}/{m}?interval={{period}}",
                        "docs/readable-resources.md",
                        "dated recording template"
                    ))
                )
            )
            .ToArray();

    public async Task<CircuitDiscoveryResult> DiscoverCircuitsAsync(
        string gatewayId,
        CancellationToken cancellationToken = default
    )
    {
        var read = await ReadBulkAsync(
            gatewayId,
            ["/heatingCircuits", "/dhwCircuits"],
            cancellationToken
        );
        var circuits = new List<Circuit>();
        var results = new List<ResourceReadResult>();
        foreach (var resource in read.Resources)
        {
            if (resource.Outcome != "success")
            {
                results.Add(resource);
                continue;
            }
            var parsed = ParseCircuits(resource);
            if (parsed is null)
                results.Add(resource with { Outcome = "malformed_circuits", Payload = null });
            else
            {
                circuits.AddRange(parsed);
                results.Add(resource);
            }
        }
        if (circuits.Count > 16)
            return new(
                read.ObservedAt,
                [],
                results.Select(r => r with { Outcome = "limit_exceeded", Payload = null }).ToArray()
            );
        return new(read.ObservedAt, circuits, results);
    }

    private static Circuit[]? ParseCircuits(ResourceReadResult resource)
    {
        if (
            resource.Payload is not { ValueKind: JsonValueKind.Object } payload
            || !payload.TryGetProperty("references", out var references)
            || references.ValueKind != JsonValueKind.Array
        )
            return null;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in references.EnumerateArray())
        {
            var path = CircuitReference(reference, resource.ResourcePath);
            if (path is null)
                return null;
            paths.Add(path);
        }
        return paths
            .Select(p => new Circuit(
                resource.ResourcePath[1..],
                p[(resource.ResourcePath.Length + 1)..],
                p
            ))
            .ToArray();
    }

    private static string? CircuitReference(JsonElement reference, string family)
    {
        var path =
            reference.ValueKind == JsonValueKind.String
                ? reference.GetString()
                : Text(reference, "id");
        if (path is null)
            return null;
        try
        {
            ValidateResourcePath(path);
        }
        catch (ArgumentException)
        {
            return null;
        }
        var prefix = family + "/";
        return
            path.StartsWith(prefix, StringComparison.Ordinal)
            && !path[prefix.Length..].Contains('/')
            ? path
            : null;
    }

    private static string[] StatusPaths(CircuitDiscoveryResult discovery) =>
        BaseStatusPaths
            .Concat(
                discovery.Circuits.SelectMany(c =>
                    (c.Family == "heatingCircuits" ? HeatingSuffixes : DhwSuffixes).Select(s =>
                        c.ResourcePath + "/" + s
                    )
                )
            )
            .ToArray();

    public async Task<HomeComStatus> ReadStatusAsync(
        string gatewayId,
        CancellationToken cancellationToken = default
    )
    {
        var discovery = await DiscoverCircuitsAsync(gatewayId, cancellationToken);
        if (discovery.Resources.Any(r => r.Outcome == "limit_exceeded"))
            return new(discovery, new(_clock.GetUtcNow(), []));
        var snapshot = await ReadBulkAsync(gatewayId, StatusPaths(discovery), cancellationToken);
        return new(discovery, snapshot);
    }

    /// <summary>Explicit installation information may contain identifiers. Payloads are not redacted.</summary>
    public Task<ResourceSnapshot> ReadInfoAsync(
        string gatewayId,
        CancellationToken cancellationToken = default
    ) => ReadBulkAsync(gatewayId, InfoPaths, cancellationToken);

    public async Task<HomeComStatus> ProbeResourcesAsync(
        string gatewayId,
        CancellationToken cancellationToken = default
    )
    {
        var discovery = await DiscoverCircuitsAsync(gatewayId, cancellationToken);
        if (discovery.Resources.Any(r => r.Outcome == "limit_exceeded"))
            return new(discovery, new(_clock.GetUtcNow(), []));
        // The current UTC month is a literal sample interval, not a claim about gateway timezone.
        var period = _clock
            .GetUtcNow()
            .ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var staticPaths = ResourceCatalogue
            .Where(r => !r.ResourcePath.Contains('{'))
            .Select(r => r.ResourcePath);
        var paths = staticPaths
            .Concat(StatusPaths(discovery))
            .Concat(
                new[] { "total", "heating", "hot-water" }.SelectMany(d =>
                    Metrics.Select(m => RecordingPath(d, m, period))
                )
            )
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var snapshot = await ReadBulkValidatedAsync(gatewayId, paths, cancellationToken);
        return new(discovery, snapshot);
    }
}
