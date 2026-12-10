using System.Text.Json;
using System.Text.Json.Serialization;

namespace HomeCom.Core;

/// <summary>Read-only scope. Schedule definitions are opt-in and may expose household routines.</summary>
public sealed record SettingsReadOptions(string Section = "all", bool IncludeSchedules = false)
{
    public void Validate()
    {
        if (Section is not ("all" or "heating" or "hot-water" or "heat-source"))
            throw new ArgumentException("Unknown settings section.");
        if (IncludeSchedules && Section is "hot-water" or "heat-source")
            throw new ArgumentException("Schedules require the all or heating section.");
    }
}

public sealed record SettingReading(
    string Key,
    string Family,
    string? CircuitId,
    string Role,
    string ResourcePath,
    string Interpretation,
    JsonElement? Value,
    string? Unit,
    IReadOnlyDictionary<string, JsonElement> Constraints,
    ResourceReadResult Resource
);

/// <summary>Selected program, not proof of an effective schedule. Switch points retain provider representations and order.</summary>
public sealed record SettingsSchedule(
    string CircuitId,
    string? ProgramId,
    JsonElement? OperationMode,
    JsonElement? SwitchProgramMode,
    string Outcome,
    ResourceReadResult? Resource,
    IReadOnlyList<JsonElement> SwitchPoints
);

public sealed record SettingsGroup(
    string Family,
    string? CircuitId,
    IReadOnlyList<SettingReading> Readings
);

public sealed record SettingsNotice(
    string Code,
    string Scope,
    string Message,
    string EvidenceSource,
    bool ObservedNow
);

/// <summary>A non-atomic observation, not a complete installer export or control authorization.</summary>
public sealed record HomeComSettings(
    string GatewayId,
    SettingsReadOptions Options,
    DateTimeOffset ObservationStartedAt,
    DateTimeOffset ObservedAt,
    CircuitDiscoveryResult Discovery,
    [property: JsonIgnore] IReadOnlyList<SettingReading> Settings,
    IReadOnlyList<SettingsSchedule> SelectedPrograms,
    IReadOnlyList<ResourceReadResult> Resources,
    IReadOnlyList<SettingsNotice> Notices,
    bool ExecutionFailed,
    bool EmptySelectedSection
)
{
    public const string ScopeWarning =
        "Partial readable configuration; heating curve/installer settings may be unavailable.";
    public string Warning => ScopeWarning;
    public IReadOnlyList<SettingsGroup> Groups =>
        Settings
            .GroupBy(s => (s.Family, s.CircuitId))
            .Select(g => new SettingsGroup(g.Key.Family, g.Key.CircuitId, g.ToArray()))
            .ToArray();
    public bool SchedulesIncluded => Options.IncludeSchedules;
    public bool ResourcesComplete => !ExecutionFailed && Resources.All(r => r.Outcome == "success");
    public int UsableSettings => Settings.Count(s => s.Interpretation == "usable");
    public int UnavailableSettings => Settings.Count(s => s.Interpretation == "unavailable");
    public int InvalidSettings =>
        Settings.Count(s => s.Interpretation is not ("usable" or "unavailable"));
    public bool HasUsableSettings =>
        UsableSettings > 0 || SelectedPrograms.Any(s => s.Outcome == "valid");
    public bool InterpretationComplete =>
        ResourcesComplete
        && UnavailableSettings == 0
        && InvalidSettings == 0
        && SelectedPrograms.All(s => s.Outcome is "valid" or "not_requested")
        && !Notices.Any(n => n.ObservedNow);
}

internal sealed record SettingSpec(
    string Path,
    string Key,
    string Family,
    string? CircuitId,
    string Role,
    string? Unit
);
