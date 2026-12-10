using System.Text.Json;

namespace HomeCom.Core;

internal static class SettingsInterpretation
{
    private static readonly string[] ConstraintNames =
    [
        "minValue",
        "maxValue",
        "stepSize",
        "allowedValues",
        "state",
        "writeable",
    ];

    internal static SettingReading Scalar(SettingSpec spec, ResourceReadResult resource)
    {
        var payload = resource.Payload;
        var unit = payload is { } p ? HomeComClient.Text(p, "unitOfMeasure") : null;
        var raw = Field(payload, "value");
        var outcome =
            resource.Outcome == "success" ? ValueOutcome(payload, raw, spec.Unit) : "unavailable";
        var value = outcome == "usable" ? raw : null;
        var constraints = Constraints(payload);
        return new(
            spec.Key,
            spec.Family,
            spec.CircuitId,
            spec.Role,
            spec.Path,
            outcome,
            value,
            unit,
            constraints,
            resource
        );
    }

    private static Dictionary<string, JsonElement> Constraints(JsonElement? payload)
    {
        var constraints = new Dictionary<string, JsonElement>();
        foreach (var name in ConstraintNames)
            if (Field(payload, name) is { } item)
                constraints[name] = item.Clone();
        return constraints;
    }

    private static JsonElement? Field(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } obj
        && obj.TryGetProperty(name, out var value)
            ? value.Clone()
            : null;

    private static string ValueOutcome(JsonElement? payload, JsonElement? raw, string? expectedUnit)
    {
        if (raw is null)
            return "invalid_value";
        if (raw.Value.ValueKind == JsonValueKind.Null)
            return "unavailable";
        if (!ValidKind(raw.Value, expectedUnit))
            return "invalid_value";
        var unit = HomeComClient.Text(payload!.Value, "unitOfMeasure");
        return ValidUnit(payload.Value, unit, expectedUnit) ? "usable" : "unexpected_unit";
    }

    private static bool ValidKind(JsonElement value, string? unit) =>
        unit is null
            ? value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString())
            : value.ValueKind == JsonValueKind.Number;

    private static bool ValidUnit(JsonElement payload, string? actual, string? expected) =>
        expected is null
            ? !payload.TryGetProperty("unitOfMeasure", out _) || actual is "" or null
            : actual == expected;

    internal static string[]? Children(ResourceReadResult? resource, bool programs)
    {
        if (
            resource?.Outcome != "success"
            || resource.Payload is not { ValueKind: JsonValueKind.Object } payload
            || !payload.TryGetProperty("references", out var references)
            || references.ValueKind != JsonValueKind.Array
        )
            return null;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in references.EnumerateArray())
        {
            var path = Child(reference, resource.ResourcePath);
            if (path is null)
                return null;
            // Advertised program-name resources are context, never read targets.
            if (
                programs
                && path[(resource.ResourcePath.Length + 1)..]
                    .StartsWith("name", StringComparison.OrdinalIgnoreCase)
            )
                continue;
            if (path.EndsWith("/name", StringComparison.OrdinalIgnoreCase))
                return null;
            paths.Add(path);
        }
        return paths.Order(StringComparer.Ordinal).ToArray();
    }

    private static string? Child(JsonElement reference, string parent)
    {
        var path =
            reference.ValueKind == JsonValueKind.String
                ? reference.GetString()
                : HomeComClient.Text(reference, "id");
        if (path is null)
            return null;
        try
        {
            HomeComClient.ValidateResourcePath(path);
        }
        catch (ArgumentException)
        {
            return null;
        }
        var prefix = parent + "/";
        return
            path.StartsWith(prefix, StringComparison.Ordinal)
            && !path[prefix.Length..].Contains('/')
            ? path
            : null;
    }

    internal static string? ProgramId(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.String } element)
            return null;
        var id = element.GetString();
        if (string.IsNullOrEmpty(id) || id.StartsWith("name", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            HomeComClient.ValidateResourcePath("/" + id);
        }
        catch (ArgumentException)
        {
            return null;
        }
        return !id.Contains('/') ? id : null;
    }

    // Defensive local limit, independent of provider scheduling/raster limits.
    internal static (string Outcome, JsonElement[] Points) Schedule(ResourceReadResult? resource)
    {
        if (resource?.Outcome != "success")
            return (resource?.Outcome ?? "not_requested", []);
        if (
            resource.Payload is not { ValueKind: JsonValueKind.Object } payload
            || !payload.TryGetProperty("switchPoints", out var points)
            || points.ValueKind != JsonValueKind.Array
        )
            return ("invalid_definition", []);
        if (points.GetArrayLength() > 256)
            return ("limit_exceeded", []);
        var entries = points.EnumerateArray().Select(p => p.Clone()).ToArray();
        return (entries.All(ValidPoint) ? "valid" : "invalid_definition", entries);
    }

    private static bool ValidPoint(JsonElement point) =>
        point.ValueKind == JsonValueKind.Object
        && point.TryGetProperty("dayOfWeek", out var day)
        && day.ValueKind == JsonValueKind.String
        && point.TryGetProperty("time", out var time)
        && time.ValueKind == JsonValueKind.String
        && point.TryGetProperty("setpoint", out var setpoint)
        && setpoint.ValueKind is JsonValueKind.String or JsonValueKind.Number;
}
