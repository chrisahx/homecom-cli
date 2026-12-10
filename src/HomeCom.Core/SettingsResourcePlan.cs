namespace HomeCom.Core;

// Settings-only evidence catalogue. Deliberately not shared with resources --probe/status.
internal static class SettingsResourcePlan
{
    private sealed record Definition(string Key, string Role, string? Unit = null);

    private static readonly Definition[] Heating =
    [
        new("controlType", "mode/type"),
        new("heatingType", "mode/type"),
        new("currentRoomSetpoint", "target", "C"),
        new("manualRoomSetpoint", "target", "C"),
        new("operationMode", "mode/type"),
        new("currentSuWiMode", "operating context"),
        new("suWiSwitchMode", "mode/type"),
        new("suWiThreshold", "threshold/duration", "C"),
        new("maxFlowTemp", "limit", "C"),
        new("activeSwitchProgram", "operating context"),
        new("switchProgramMode", "mode/type"),
    ];
    private static readonly Definition[] HotWater =
    [
        new("operationMode", "mode/type"),
        new("currentTemperatureLevel", "operating context"),
        new("currentSetpoint", "target", "C"),
        new("singleChargeSetpoint", "target", "C"),
        new("chargeDuration", "threshold/duration", "mins"),
        new("dhwType", "mode/type"),
        new("tdMode", "mode/type"),
        new("reduceTempOnAlarm", "mode/type"),
    ];

    internal static IEnumerable<SettingSpec> Scalars(
        SettingsReadOptions options,
        IEnumerable<Circuit> circuits
    )
    {
        if (options.Section is "all" or "heat-source")
        {
            yield return new(
                "/heatSources/additionalHeater/operationMode",
                "auxiliaryHeaterMode",
                "heat-source",
                null,
                "mode/type",
                null
            );
            yield return new(
                "/heatSources/standbyMode",
                "standbyMode",
                "heat-source",
                null,
                "operating context",
                null
            );
        }
        foreach (var circuit in circuits)
        {
            var definitions = circuit.Family == "heatingCircuits" ? Heating : HotWater;
            foreach (var definition in definitions)
                yield return new(
                    circuit.ResourcePath + "/" + definition.Key,
                    definition.Key,
                    Family(circuit),
                    circuit.Id,
                    definition.Role,
                    definition.Unit
                );
        }
    }

    internal static IEnumerable<string> Collections(
        SettingsReadOptions options,
        IEnumerable<Circuit> circuits
    )
    {
        foreach (var circuit in circuits)
        {
            yield return circuit.ResourcePath + "/temperatureLevels";
            if (options.IncludeSchedules && circuit.Family == "heatingCircuits")
                yield return circuit.ResourcePath + "/switchPrograms";
        }
    }

    internal static SettingSpec Preset(Circuit circuit, string path) =>
        new(
            path,
            "temperatureLevels/" + path.Split('/')[^1],
            Family(circuit),
            circuit.Id,
            "preset",
            "C"
        );

    private static string Family(Circuit circuit) =>
        circuit.Family == "heatingCircuits" ? "heating" : "hot-water";
}
