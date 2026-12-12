using System.ComponentModel;
using HomeCom.Cli.Output;
using HomeCom.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace HomeCom.Cli.Commands;

internal sealed class ConfigurationSettings : VerifiedReadSettings
{
    internal static void ValidateInvocation(string[] args)
    {
        if (args.FirstOrDefault() != "settings")
            return;
        var options = args.Skip(1)
            .TakeWhile(a => a != "--")
            .Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .Select(a => a.Split('=')[0]);
        if (options.GroupBy(a => a, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new InvalidArgumentsException("Settings options may only be specified once.");
    }

    [CommandOption("--section <SECTION>")]
    [Description("Configuration section: all (default), heating, hot-water or heat-source.")]
    public string Section { get; init; } = "all";

    [CommandOption("--include-schedules")]
    [Description(
        "Read only advertised selected heating programs; excluded by default. Not valid for hot-water or heat-source sections. JSON/details can reveal household routines; sanitize before sharing."
    )]
    public bool IncludeSchedules { get; init; }

    [CommandOption("--details")]
    [Description(
        "Show provider constraints and already-requested switch points in human output; does not fetch schedules or change JSON output."
    )]
    public bool Details { get; init; }
}

internal sealed class SettingsCommand(HomeComClient client, CommandOutput output)
    : AsyncCommand<ConfigurationSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        ConfigurationSettings settings,
        CancellationToken ct
    )
    {
        var device = settings.RequiredDevice();
        var options = new SettingsReadOptions(settings.Section, settings.IncludeSchedules);
        options.Validate();
        var result = await client.ReadSettingsAsync(device, options, ct);
        return output.Aggregate(
            result,
            result.Resources,
            result.HasUsableSettings || result.EmptySelectedSection,
            () => SettingsHuman.Render(output.Console, result, settings.Details),
            result.ExecutionFailed
        );
    }
}

internal static class SettingsHuman
{
    internal static void Render(IAnsiConsole console, HomeComSettings result, bool details)
    {
        console.Write(new Text(HomeComSettings.ScopeWarning + "\n"));
        console.Write(
            new Text(
                "Targets are not measured temperatures; modes do not prove operation. Non-atomic snapshot.\n"
            )
        );
        foreach (var group in result.Settings.GroupBy(s => (s.Family, s.CircuitId)))
            RenderGroup(console, group, details);
        foreach (var program in result.SelectedPrograms)
            RenderProgram(console, program, details && result.SchedulesIncluded);
        foreach (var resource in result.Resources.Where(r => r.Outcome != "success"))
            console.Write(new Text(Clean(resource.ResourcePath + ": " + resource.Outcome) + "\n"));
        foreach (var notice in result.Notices)
            console.Write(new Text(Clean(notice.Code + ": " + notice.Message) + "\n"));
        if (result.EmptySelectedSection)
            console.Write(new Text("No circuits: selected section is not applicable.\n"));
        console.Write(
            new Text(
                "Provider bounds may depend on other settings; writeable metadata is not permission or safety advice.\n"
            )
        );
    }

    private static void RenderGroup(
        IAnsiConsole console,
        IGrouping<(string Family, string? CircuitId), SettingReading> group,
        bool details
    )
    {
        console.Write(new Text(Clean(group.Key.Family + " " + group.Key.CircuitId) + "\n"));
        var table = new Table()
            .AddColumn("Setting")
            .AddColumn("Value / availability")
            .AddColumn("Role");
        foreach (var setting in group)
        {
            var value = setting.Value is { } v
                ? v + " " + setting.Unit
                : "unavailable (" + setting.Resource.Outcome + "; " + setting.Interpretation + ")";
            table.AddRow(
                new Text(Clean(setting.Key)),
                new Text(Clean(value)),
                new Text(setting.Role)
            );
            if (details && setting.Constraints.Count > 0)
                RenderConstraints(table, setting);
        }
        console.Write(table);
    }

    private static void RenderConstraints(Table table, SettingReading setting) =>
        table.AddRow(
            new Text("Provider constraints"),
            new Text(
                Clean(string.Join("; ", setting.Constraints.Select(c => c.Key + "=" + c.Value)))
            ),
            new Text("not control permission")
        );

    private static void RenderProgram(IAnsiConsole console, SettingsSchedule program, bool points)
    {
        console.Write(
            new Text(
                Clean(
                    $"Selected program {program.CircuitId}/{program.ProgramId}: {program.Outcome}; not proof of effective schedule"
                ) + "\n"
            )
        );
        if (points)
            foreach (var point in program.SwitchPoints)
                console.Write(new Text(Clean(point.ToString()) + "\n"));
    }

    private static string Clean(string value) =>
        string.Concat(value.Where(c => !char.IsControl(c)));
}
