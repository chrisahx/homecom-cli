using System.Text.Json;

namespace HomeCom.Core;

public sealed record ResourceReadResult(
    string GatewayId,
    string ResourcePath,
    string Outcome,
    int? ServerStatus = null,
    int? GatewayStatus = null,
    JsonElement? Payload = null,
    bool BatchFailure = false
);

public sealed record ResourceSnapshot(
    DateTimeOffset ObservedAt,
    IReadOnlyList<ResourceReadResult> Resources
)
{
    public bool ResourcesComplete => Resources.All(r => r.Outcome == "success");
}

public sealed partial class HomeComClient
{
    public Task<ResourceSnapshot> ReadBulkAsync(
        string gatewayId,
        IEnumerable<string> resourcePaths,
        CancellationToken cancellationToken = default
    ) =>
        ReadBulkValidatedAsync(
            gatewayId,
            resourcePaths.Select(ValidateResourcePath).ToArray(),
            cancellationToken
        );

    private async Task<ResourceSnapshot> ReadBulkValidatedAsync(
        string gatewayId,
        string[] paths,
        CancellationToken ct
    )
    {
        _ = GatewaySegment(gatewayId);
        if (paths.Length > 128 || paths.Distinct(StringComparer.Ordinal).Count() != paths.Length)
            throw new ArgumentException("Request at most 128 distinct resources.");
        var results = new List<ResourceReadResult>();
        string? failure = null;
        foreach (var batch in paths.Chunk(30))
        {
            if (failure is not null)
            {
                results.AddRange(
                    batch.Select(p => new ResourceReadResult(
                        gatewayId,
                        p,
                        failure,
                        BatchFailure: true
                    ))
                );
                continue;
            }
            var read = await ReadBatchAsync(gatewayId, batch, ct);
            results.AddRange(read);
            failure = read.FirstOrDefault(r => r.BatchFailure)?.Outcome;
        }
        return new(_clock.GetUtcNow(), results);
    }

    private async Task<ResourceReadResult[]> ReadBatchAsync(
        string gateway,
        string[] paths,
        CancellationToken ct
    )
    {
        string failure;
        int? status = null;
        try
        {
            var body = JsonSerializer.Serialize(
                new[] { new { gatewayId = gateway, resourcePaths = paths } }
            );
            var response = await ReadAsync("bulk", ct, body);
            return ParseBulk(gateway, paths, response).ToArray();
        }
        catch (HomeComApiException ex)
        {
            failure = ex.Category;
            status = (int?)ex.StatusCode;
        }
        catch (OperationCanceledException)
        {
            failure = "cancelled";
        }
        catch (IOException)
        {
            failure = "local_failure";
        }
        catch (UnauthorizedAccessException)
        {
            failure = "local_failure";
        }
        return paths
            .Select(p => new ResourceReadResult(gateway, p, failure, status, BatchFailure: true))
            .ToArray();
    }

    private static IEnumerable<ResourceReadResult> ParseBulk(
        string gateway,
        string[] paths,
        JsonElement response
    )
    {
        var entries = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
        string? anomaly = response.ValueKind != JsonValueKind.Array ? "malformed_response" : null;
        if (anomaly is null)
        {
            foreach (var group in response.EnumerateArray())
            {
                if (
                    group.ValueKind != JsonValueKind.Object
                    || Text(group, "gatewayId") is null
                    || !group.TryGetProperty("resourcePaths", out var resources)
                    || resources.ValueKind != JsonValueKind.Array
                )
                {
                    anomaly = "malformed_response";
                    continue;
                }
                if (Text(group, "gatewayId") != gateway)
                {
                    anomaly = "unexpected_response";
                    continue;
                }
                foreach (var resource in resources.EnumerateArray())
                {
                    var path = Text(resource, "resourcePath");
                    if (path is null || !paths.Contains(path, StringComparer.Ordinal))
                    {
                        anomaly = path is null ? "malformed_response" : "unexpected_response";
                        continue;
                    }
                    if (!entries.TryGetValue(path, out var list))
                        entries[path] = list = [];
                    list.Add(resource);
                }
            }
        }
        foreach (var path in paths)
        {
            if (anomaly is not null)
            {
                yield return new(gateway, path, anomaly);
                continue;
            }
            if (!entries.TryGetValue(path, out var list))
            {
                yield return new(gateway, path, "missing_response");
                continue;
            }
            if (list.Count != 1)
            {
                yield return new(gateway, path, "duplicate_response");
                continue;
            }
            yield return ParseResource(gateway, path, list[0]);
        }
    }

    private static ResourceReadResult ParseResource(string gateway, string path, JsonElement entry)
    {
        var server = Number(entry, "serverStatus");
        if (server != 200)
            return new(gateway, path, StatusOutcome(server, "cloud_failure"), server);
        if (
            !entry.TryGetProperty("gatewayResponse", out var response)
            || response.ValueKind != JsonValueKind.Object
        )
            return new(gateway, path, "malformed_response", server);
        var status = Number(response, "status");
        if (status != 200)
            return new(gateway, path, StatusOutcome(status, "gateway_failure"), server, status);
        if (
            !response.TryGetProperty("payload", out var payload)
            || payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        )
            return new(gateway, path, "no_data", server, status);
        return new(gateway, path, "success", server, status, payload.Clone());
    }

    private static string StatusOutcome(int? status, string fallback) =>
        status switch
        {
            null => "malformed_response",
            401 => "authentication_required",
            403 => "permission_denied",
            404 => "not_found",
            429 => "rate_limited",
            _ => fallback,
        };

    internal static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static int? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var v)
        && v.TryGetInt32Safe(out var n)
            ? n
            : null;
}

internal static class JsonNumbers
{
    internal static bool TryGetInt32Safe(this JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }

    internal static decimal? Decimal(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var n) ? n : null;
}
