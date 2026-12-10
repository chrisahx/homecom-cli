namespace HomeCom.Core;

public sealed partial class HomeComClient
{
    /// <summary>Reads a bounded, non-atomic configuration snapshot. Does not read names or schedules by default.</summary>
    public Task<HomeComSettings> ReadSettingsAsync(
        string gatewayId,
        SettingsReadOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        _ = GatewaySegment(gatewayId);
        options ??= new();
        options.Validate();
        return new SettingsReadSession(this, gatewayId, options, cancellationToken).ReadAsync();
    }

    private sealed class SettingsReadSession(
        HomeComClient client,
        string gateway,
        SettingsReadOptions options,
        CancellationToken ct
    )
    {
        private readonly DateTimeOffset _started = client._clock.GetUtcNow();
        private readonly List<ResourceReadResult> _resources = [];
        private readonly List<Circuit> _circuits = [];
        private readonly List<SettingSpec> _specs = [];
        private readonly List<SettingsNotice> _notices = [];
        private readonly Dictionary<string, string> _scheduleOutcomes = [];
        private readonly Dictionary<string, string> _programPaths = [];
        private bool _failed;
        private bool _stopped;

        internal async Task<HomeComSettings> ReadAsync()
        {
            await DiscoverAsync();
            if (!_stopped)
            {
                var fixedPaths = FixedPaths();
                await FetchAsync(fixedPaths);
            }
            if (!_stopped)
            {
                var leaves = FinalPaths();
                if (!_stopped)
                    await FetchAsync(leaves);
            }
            return Assemble();
        }

        private async Task DiscoverAsync()
        {
            var families = options.Section switch
            {
                "heat-source" => Array.Empty<string>(),
                "heating" => ["/heatingCircuits"],
                "hot-water" => ["/dhwCircuits"],
                _ => new[] { "/heatingCircuits", "/dhwCircuits" },
            };
            await FetchAsync(families);
            foreach (var resource in _resources.ToArray())
            {
                if (resource.Outcome != "success")
                    continue;
                var circuits = ParseCircuits(resource);
                if (circuits is null)
                    Fail("malformed_circuits", resource.ResourcePath);
                else
                    _circuits.AddRange(circuits);
            }
            if (_circuits.Count > 16)
                Fail("limit_exceeded", "discovery");
            _circuits.Sort(
                (a, b) => StringComparer.Ordinal.Compare(a.ResourcePath, b.ResourcePath)
            );
        }

        private string[] FixedPaths()
        {
            _specs.AddRange(SettingsResourcePlan.Scalars(options, _circuits));
            return _specs
                .Select(s => s.Path)
                .Concat(SettingsResourcePlan.Collections(options, _circuits))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        private string[] FinalPaths()
        {
            var paths = new List<string>();
            foreach (var circuit in _circuits)
            {
                AddPresets(circuit, paths);
                if (circuit.Family == "heatingCircuits" && options.IncludeSchedules)
                    SelectProgram(circuit, paths);
            }
            return paths.Distinct(StringComparer.Ordinal).ToArray();
        }

        private void AddPresets(Circuit circuit, List<string> paths)
        {
            var collection = Find(circuit.ResourcePath + "/temperatureLevels");
            var children = SettingsInterpretation.Children(collection, false);
            if (children is null)
                CollectionNotice(collection);
            else if (children.Length > 8)
                Fail("limit_exceeded", circuit.ResourcePath + "/temperatureLevels");
            else
                foreach (var path in children)
                {
                    paths.Add(path);
                    _specs.Add(SettingsResourcePlan.Preset(circuit, path));
                }
        }

        private void CollectionNotice(ResourceReadResult? resource)
        {
            var code =
                resource?.Outcome == "success" ? "invalid_references" : "collection_unavailable";
            Notice(
                code,
                resource?.ResourcePath ?? "collection",
                "No children guessed; collection unavailable or malformed."
            );
            if (code == "invalid_references")
                Fail(code, resource!.ResourcePath);
        }

        private void SelectProgram(Circuit circuit, List<string> paths)
        {
            var id = SettingsInterpretation.ProgramId(
                ScalarValue(circuit.ResourcePath + "/activeSwitchProgram")
            );
            var collection = Find(circuit.ResourcePath + "/switchPrograms");
            var programs = SettingsInterpretation.Children(collection, true);
            if (programs is null)
                CollectionNotice(collection);
            var path = circuit.ResourcePath + "/switchPrograms/" + id;
            var outcome =
                id is null ? "selection_unavailable_or_invalid"
                : programs is null ? "collection_unavailable_or_invalid"
                : !programs.Contains(path, StringComparer.Ordinal)
                    ? "selected_program_not_advertised"
                : "pending";
            _scheduleOutcomes[circuit.ResourcePath] = outcome;
            if (outcome == "pending")
            {
                _programPaths[circuit.ResourcePath] = path;
                paths.Add(path);
            }
            else
                Notice(
                    outcome,
                    circuit.ResourcePath,
                    "Selected definition not requested; no program guessed."
                );
        }

        private async Task FetchAsync(IEnumerable<string> candidates)
        {
            if (ct.IsCancellationRequested)
            {
                Fail("cancelled", "invocation");
                return;
            }
            var requested = _resources
                .Select(r => r.ResourcePath)
                .ToHashSet(StringComparer.Ordinal);
            var paths = candidates
                .Distinct(StringComparer.Ordinal)
                .Where(p => !requested.Contains(p))
                .ToArray();
            if (requested.Count + paths.Length > 128)
            {
                Fail("limit_exceeded", "invocation");
                return;
            }
            if (paths.Length == 0)
                return;
            var read = await client.ReadBulkAsync(gateway, paths, ct);
            _resources.AddRange(read.Resources);
            if (
                read.Resources.Any(r =>
                    r.BatchFailure
                    || r.Outcome
                        is "authentication_required"
                            or "malformed_response"
                            or "missing_response"
                            or "duplicate_response"
                            or "unexpected_response"
                )
            )
            {
                _stopped = true;
                _failed = true;
            }
        }

        private ResourceReadResult? Find(string path) =>
            _resources.Find(r => r.ResourcePath == path);

        private System.Text.Json.JsonElement? ScalarValue(string path)
        {
            var spec = _specs.Find(s => s.Path == path);
            var resource = Find(path);
            return spec is not null && resource is not null
                ? SettingsInterpretation.Scalar(spec, resource).Value
                : null;
        }

        private void Notice(string code, string scope, string message) =>
            _notices.Add(new(code, scope, message, "current invocation", true));

        private void Fail(string code, string scope)
        {
            _failed = true;
            _stopped = true;
            Notice(
                code,
                scope,
                "Settings stage stopped before further requests; earlier observations retained."
            );
        }

        private HomeComSettings Assemble()
        {
            var settings = _specs
                .Where(s => Find(s.Path) is not null)
                .Select(s => SettingsInterpretation.Scalar(s, Find(s.Path)!))
                .OrderBy(s => s.Family, StringComparer.Ordinal)
                .ThenBy(s => s.CircuitId, StringComparer.Ordinal)
                .ThenBy(s => s.Key, StringComparer.Ordinal)
                .ToArray();
            var schedules = _circuits
                .Where(c => c.Family == "heatingCircuits")
                .Select(Schedule)
                .ToArray();
            var now = client._clock.GetUtcNow();
            var discovery = new CircuitDiscoveryResult(
                now,
                _circuits.ToArray(),
                _resources
                    .Where(r => r.ResourcePath is "/heatingCircuits" or "/dhwCircuits")
                    .ToArray()
            );
            return new(
                gateway,
                options,
                _started,
                now,
                discovery,
                settings,
                schedules,
                _resources.ToArray(),
                HistoricalNotices().Concat(_notices).ToArray(),
                _failed,
                options.Section is "heating" or "hot-water"
                    && _circuits.Count == 0
                    && discovery.ResourcesComplete
                    && !_failed
            );
        }

        private SettingsSchedule Schedule(Circuit circuit)
        {
            var resource = _programPaths.TryGetValue(circuit.ResourcePath, out var path)
                ? Find(path)
                : null;
            var parsed = SettingsInterpretation.Schedule(resource);
            var outcome =
                !options.IncludeSchedules ? "not_requested"
                : resource is not null ? parsed.Outcome
                : _scheduleOutcomes.GetValueOrDefault(
                    circuit.ResourcePath,
                    "not_requested_after_failure"
                );
            if (outcome == "pending")
                outcome = "not_requested_after_failure";
            if (outcome == "limit_exceeded")
            {
                _failed = true;
                Notice(
                    outcome,
                    circuit.ResourcePath,
                    "Program exceeds the defensive 256-switch-point limit; raw payload retained, no truncated interpretation."
                );
            }
            return new(
                circuit.Id,
                SettingsInterpretation.ProgramId(
                    ScalarValue(circuit.ResourcePath + "/activeSwitchProgram")
                ),
                ScalarValue(circuit.ResourcePath + "/operationMode"),
                ScalarValue(circuit.ResourcePath + "/switchProgramMode"),
                outcome,
                resource,
                parsed.Points
            );
        }

        private static IEnumerable<SettingsNotice> HistoricalNotices()
        {
            yield return new(
                "heating_curve_unverified",
                "heating",
                "Not requested in this invocation. Prior survey: heating-curve/room-offset parents returned cloud 403; individual curve parameters remain unverified.",
                "docs/readable-settings.md: prior survey evidence",
                false
            );
            yield return new(
                "dhw_schedule_unavailable",
                "hot-water",
                "Not requested in this invocation. Prior survey: singular DHW schedule and plural collection returned 403; not proof of permanent incapability.",
                "docs/readable-settings.md: prior survey evidence",
                false
            );
            yield return new(
                "installer_settings_unverified",
                "all",
                "Not requested in this invocation. Detailed backup-heater limits, pumps and full thermal-disinfection settings are not established as readable. Parent permission does not establish child permission.",
                "docs/readable-settings.md: prior survey evidence",
                false
            );
        }
    }
}
