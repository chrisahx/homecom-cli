using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace HomeCom.Cli;

internal sealed class HomeComHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    private static readonly IReadOnlyDictionary<string, string> Notes = new Dictionary<
        string,
        string
    >
    {
        ["auth login"] =
            "Open the printed URL locally or on another machine. In browser developer tools, enable Preserve log in Network, sign in, and copy the failed custom-scheme redirect into the hidden prompt.\n\n"
            + "JSON/noninteractive login requires --start or --complete. Complete via a secure input pipe supplying one redirect URL line on stdin; never put it in arguments, shell history or logs. A new start replaces the pending session; after a completion attempt, start again rather than replaying the redirect.",
        ["auth status"] =
            "For system readings, use 'homecom status'. This command only inspects local authentication state.",
        ["auth logout"] =
            "Clean up associated CLI-managed keys, but do not unset HOMECOM_ACCESS_TOKEN or delete externally managed keys. A shared native key may affect other local stores.",
        ["energy"] =
            "Require exactly one of --date, --month, --year or --lifetime. Values are observed subtotals, not guaranteed complete totals; missing readings are not zero. Recorded electricity is not whole-installation consumption.",
        ["settings"] =
            "Targets, presets, limits and modes are non-atomic observations, not a complete installer export. Schedules are excluded by default; --include-schedules may reveal household routines in JSON/details. Provider constraints are not control permission or safety advice.",
        ["circuits"] =
            "Availability and per-resource outcomes are reported explicitly; not all installations expose every resource.",
        ["status"] =
            "Setpoints are targets, not measured temperatures. For local authentication status, use 'homecom auth status'.",
        ["info"] = "Output may contain installation identifiers; sanitize before sharing.",
        ["resources"] =
            "The catalogue does not establish current availability. Without --probe there are no network requests; an explicit --device is still required.",
        ["get"] =
            "Sends GET only; there is no method override. Raw output may contain identifiers; sanitize before sharing.",
    };

    public override IEnumerable<IRenderable> GetHeader(ICommandModel model, ICommandInfo? command)
    {
        if (command is null)
            yield return new Text(
                "Unofficial read-only Bosch HomeCom Easy CLI. No physical controls.\n\n"
            );
    }

    public override IEnumerable<IRenderable> GetFooter(ICommandModel model, ICommandInfo? command)
    {
        var commandPath = command?.Parent is { } parent
            ? $"{parent.Name} {command.Name}"
            : command?.Name ?? "";
        if (Notes.TryGetValue(commandPath, out var notes))
            yield return new Text($"\nNOTES\n{notes}\n\n");

        // --json is consumed before Spectre parses commands, so document it here rather
        // than adding a settings property that could imply Spectre controls output mode.
        yield return new Text(
            "\nGLOBAL OUTPUT\n"
                + "    --json    Emit one JSON document for results, errors, help and version; no prompts or ANSI.\n"
                + "              Available with every command, before or after its options (before --).\n"
        );
    }
}
