using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HomeCom.Core;

public sealed record EnergyBucket(
    int Index,
    string CalendarLabel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? Value,
    JsonElement Raw,
    string Availability
)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public JsonElement? RawSampleCount =>
        Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("c", out var c) ? c : null;
}

public sealed record EnergySeries(
    string Domain,
    string Metric,
    ResourceReadResult Resource,
    string SourcePeriod,
    string SourceResolution,
    string? Unit,
    string? SampleRate,
    string? RecordingType,
    IReadOnlyList<EnergyBucket> Buckets,
    string Outcome
)
{
    public int RequestedSlots => Buckets.Count;
    public int PopulatedSlots => Buckets.Count(b => b.Availability == "populated");
    public int MissingSlots => Buckets.Count(b => b.Availability == "missing");
    public int InvalidSlots => Buckets.Count(b => b.Availability == "invalid");
    public decimal? ObservedSubtotal =>
        PopulatedSlots == 0 ? null : Buckets.Where(b => b.Value.HasValue).Sum(b => b.Value!.Value);
}

public sealed record EnergySummary(
    string Domain,
    string Metric,
    decimal? ObservedSubtotal,
    string? Unit,
    string SourceResolution,
    string Outcome
);

public sealed record RecordedInput(
    string Domain,
    decimal? ObservedSubtotal,
    string[] IncludedComponents,
    string Meaning =
        "Recorded compressor + electric-heater input; not a whole-installation electricity meter"
);

public sealed record EnergyResult(
    string GatewayId,
    EnergyPeriod Period,
    DateTimeOffset ObservedAt,
    IReadOnlyList<EnergySeries> Series,
    IReadOnlyList<EnergySummary> Summaries,
    IReadOnlyList<RecordedInput> RecordedInput,
    IReadOnlyList<ResourceReadResult> Resources
)
{
    public bool ResourcesComplete => Resources.All(r => r.Outcome == "success");
    public bool HasUsableData => Summaries.Any(s => s.ObservedSubtotal.HasValue);
}

public sealed partial class HomeComClient
{
    private static readonly string[] Metrics = ["compressor", "eheater", "outputProduced"];

    private static string[] Domains(string domain) =>
        domain switch
        {
            "all" => ["total", "heating", "hot-water"],
            "total" or "heating" or "hot-water" => [domain],
            _ => throw new ArgumentException("Domain must be total, heating, hot-water or all."),
        };

    private static string ProviderDomain(string domain) =>
        domain switch
        {
            "heating" => "ch",
            "hot-water" => "dhw",
            _ => "total",
        };

    private static string RecordingPath(string domain, string metric, string interval) =>
        $"/recordings/heatSources/emon/{ProviderDomain(domain)}/{metric}?interval={Uri.EscapeDataString(interval)}";

    public async Task<EnergyResult> ReadEnergyAsync(
        string gatewayId,
        EnergyPeriod period,
        string domain = "all",
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(period);
        var domains = Domains(domain);
        if (period.Kind == "lifetime")
            return await ReadLifetimeAsync(gatewayId, period, domains, cancellationToken);
        var interval =
            period.Kind == "day" && period.Resolution == "daily"
                ? period.Interval[..7]
                : period.Interval;
        var resolution =
            period.Kind == "year" ? "monthly"
            : interval.Length == 7 ? "daily"
            : "hourly";
        var pairs = domains.SelectMany(d => Metrics.Select(m => (Domain: d, Metric: m))).ToArray();
        var read = await ReadBulkValidatedAsync(
            gatewayId,
            pairs.Select(p => RecordingPath(p.Domain, p.Metric, interval)).ToArray(),
            cancellationToken
        );
        var series = read
            .Resources.Select(
                (r, i) => ParseEnergy(pairs[i].Domain, pairs[i].Metric, r, interval, resolution)
            )
            .ToList();
        series.AddRange(await ReadDailyFallbackAsync(gatewayId, period, series, cancellationToken));
        var selected = pairs
            .Select(p =>
                SelectSummarySource(
                    series.Where(s => s.Domain == p.Domain && s.Metric == p.Metric),
                    period
                )
            )
            .ToArray();
        var resources = series.Select(s => s.Resource).ToArray();
        var summaries = selected.Select(s => Summarize(s, period)).ToArray();
        var input = domains.Select(d => CombineInput(d, selected, period)).ToArray();
        return new(gatewayId, period, _clock.GetUtcNow(), series, summaries, input, resources);
    }

    private async Task<EnergySeries[]> ReadDailyFallbackAsync(
        string gateway,
        EnergyPeriod period,
        List<EnergySeries> hourly,
        CancellationToken ct
    )
    {
        if (period.Kind != "day" || period.Resolution != "auto")
            return [];
        var needed = hourly.Where(s => NeedsFallback(s, period)).ToArray();
        if (needed.Length == 0)
            return [];
        var month = period.Interval[..7];
        var read = await ReadBulkValidatedAsync(
            gateway,
            needed.Select(s => RecordingPath(s.Domain, s.Metric, month)).ToArray(),
            ct
        );
        return read
            .Resources.Select(
                (r, i) => ParseEnergy(needed[i].Domain, needed[i].Metric, r, month, "daily")
            )
            .ToArray();
    }

    private static EnergySeries SelectSummarySource(
        IEnumerable<EnergySeries> sources,
        EnergyPeriod period
    ) =>
        sources.LastOrDefault(s => SelectedBuckets(s, period).Any(b => b.Value.HasValue))
        ?? sources.First();

    private static bool NeedsFallback(EnergySeries series, EnergyPeriod period) =>
        series.Resource.Outcome is "success" or "not_found" or "no_data"
        && (
            series.PopulatedSlots == 0
            || period.TemporalState == "ended"
                && (series.MissingSlots > 0 || series.InvalidSlots > 0)
        );

    private static IEnumerable<EnergyBucket> SelectedBuckets(
        EnergySeries series,
        EnergyPeriod period
    ) =>
        period.Kind == "day" && series.SourceResolution == "daily"
            ? series.Buckets.Where(b => b.Index == period.Date!.Value.Day - 1)
            : series.Buckets;

    private static EnergySummary Summarize(EnergySeries series, EnergyPeriod period)
    {
        var buckets = SelectedBuckets(series, period).Where(b => b.Value.HasValue).ToArray();
        return new(
            series.Domain,
            series.Metric,
            buckets.Length == 0 ? null : buckets.Sum(b => b.Value!.Value),
            series.Unit,
            series.SourceResolution,
            buckets.Length == 0 ? "no_data" : "available"
        );
    }

    private static RecordedInput CombineInput(
        string domain,
        EnergySeries[] selected,
        EnergyPeriod period
    )
    {
        var a = selected.Single(s => s.Domain == domain && s.Metric == "compressor");
        var b = selected.Single(s => s.Domain == domain && s.Metric == "eheater");
        var aa = SelectedBuckets(a, period).Where(v => v.Value.HasValue).ToArray();
        var bb = SelectedBuckets(b, period).Where(v => v.Value.HasValue).ToArray();
        var sameCoverage =
            a.SourceResolution == b.SourceResolution
            && aa.Select(v => v.Index).SequenceEqual(bb.Select(v => v.Index));
        // Do not infer matching coverage across hourly and daily sources.
        decimal? value =
            aa.Length > 0 && bb.Length > 0 && a.Unit == b.Unit && sameCoverage
                ? aa.Sum(v => v.Value!.Value) + bb.Sum(v => v.Value!.Value)
                : null;
        return new(domain, value, ["compressor", "eheater"]);
    }

    private static EnergySeries ParseEnergy(
        string domain,
        string metric,
        ResourceReadResult resource,
        string interval,
        string resolution
    )
    {
        var payload = resource.Payload ?? default;
        var unit = Text(payload, "unitOfMeasure");
        var rate = Text(payload, "sampleRate");
        var type = Text(payload, "recordingType");
        var buckets = new List<EnergyBucket>();
        var outcome = resource.Outcome;
        if (outcome == "success")
        {
            var array = RecordingArray(payload, interval, resolution);
            if (array is null)
                outcome = "invalid_recording";
            else
            {
                buckets.AddRange(
                    array
                        .Value.EnumerateArray()
                        .Select(
                            (raw, index) =>
                                ParseBucket(
                                    raw,
                                    index,
                                    resolution == "hourly"
                                        ? $"{interval} bucket {index}"
                                        : $"{interval}-{index + 1:00}"
                                )
                        )
                );
                if (!buckets.Any(b => b.Value.HasValue))
                    outcome = "no_data";
            }
        }
        return new(
            domain,
            metric,
            resource,
            interval,
            resolution,
            unit,
            rate,
            type,
            buckets,
            outcome
        );
    }

    private static JsonElement? RecordingArray(
        JsonElement payload,
        string interval,
        string resolution
    )
    {
        if (!ValidRecordingHeader(payload, interval, resolution))
            return null;
        if (
            !payload.TryGetProperty("recording", out var array)
            || array.ValueKind != JsonValueKind.Array
        )
            return null;
        return ValidLength(array.GetArrayLength(), interval, resolution) ? array : null;
    }

    private static bool ValidRecordingHeader(
        JsonElement payload,
        string interval,
        string resolution
    )
    {
        var expectedRate = resolution switch
        {
            "hourly" => "P1H",
            "daily" => "P1D",
            _ => "P31D",
        };
        return Text(payload, "interval") == interval
            && Text(payload, "unitOfMeasure") == "kWh"
            && Text(payload, "sampleRate") == expectedRate;
    }

    private static EnergyBucket ParseBucket(JsonElement raw, int index, string label)
    {
        var count = BucketNumber(raw, "c");
        var value = BucketNumber(raw, "y");
        var state = BucketState(count, value);
        return new(index, label, state == "populated" ? value : null, raw.Clone(), state);
    }

    private static decimal? BucketNumber(JsonElement raw, string key) =>
        raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty(key, out var value)
            ? JsonNumbers.Decimal(value)
            : null;

    private static string BucketState(decimal? count, decimal? value)
    {
        if (count == 0)
            return "missing";
        return count > 0 && count == decimal.Truncate(count.Value) && value.HasValue
            ? "populated"
            : "invalid";
    }

    private static bool ValidLength(int length, string interval, string resolution) =>
        resolution switch
        {
            "hourly" => length is >= 1 and <= 25,
            "daily" => length
                == DateTime.DaysInMonth(
                    int.Parse(interval[..4], CultureInfo.InvariantCulture),
                    int.Parse(interval[5..7], CultureInfo.InvariantCulture)
                ),
            _ => length == 12,
        };

    private static decimal? CounterMetric(JsonElement? payload, string metric)
    {
        if (
            payload is not { ValueKind: JsonValueKind.Object } p
            || Text(p, "unit") != "kWh"
            || !p.TryGetProperty("values", out var values)
        )
            return null;
        if (values.ValueKind == JsonValueKind.Object)
            return BucketNumber(values, metric);
        if (values.ValueKind != JsonValueKind.Array)
            return null;
        var matches = values
            .EnumerateArray()
            .Where(v => v.ValueKind == JsonValueKind.Object && v.TryGetProperty(metric, out _))
            .ToArray();
        return matches.Length == 1 ? BucketNumber(matches[0], metric) : null;
    }

    private async Task<EnergyResult> ReadLifetimeAsync(
        string gateway,
        EnergyPeriod period,
        string[] domains,
        CancellationToken ct
    )
    {
        var paths = domains
            .Select(d => $"/heatSources/emon/{ProviderDomain(d)}Consumption")
            .ToArray();
        var read = await ReadBulkValidatedAsync(gateway, paths, ct);
        var summaries = new List<EnergySummary>();
        foreach (var (resource, i) in read.Resources.Select((r, i) => (r, i)))
        {
            foreach (var metric in Metrics)
            {
                var value = CounterMetric(resource.Payload, metric);
                summaries.Add(
                    new(
                        domains[i],
                        metric,
                        value,
                        "kWh",
                        "counter (reset history unknown)",
                        value.HasValue ? "available" : "no_data"
                    )
                );
            }
        }
        return new(gateway, period, read.ObservedAt, [], summaries, [], read.Resources);
    }
}
