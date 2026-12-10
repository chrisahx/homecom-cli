# Plan: read-only configuration snapshot (`settings`)

Status: proposed implementation plan. **Planning only; no implementation, further live requests, device changes or publication authorized by this document.**

Extends [read-commands-plan.md](read-commands-plan.md), using the installation evidence in [readable-settings.md](readable-settings.md). Preserve existing authentication, encrypted storage, package boundaries, strict diagnostic reads and release gates.

## 1. Outcome and boundaries

Provide a supported configuration snapshot that a user or agent can review alongside separate `energy` and `status` results:

- Heating control/type, modes, room targets, temperature presets, summer/winter switching and maximum flow-temperature limit.
- Hot-water modes, reported target, presets, single-charge target, charge duration and the verified miscellaneous configuration enums.
- Auxiliary-heater operating mode and standby state.
- Optional **selected heating-program** definition, with schedule interpretation limits explicit.

This is not a complete installer-settings export or an efficiency adviser. No writes, generic method override, heating-curve guessing, automatic tuning, COP calculation, combined history download, settings persistence, polling or configuration diff engine.

The first usable increment answers “what configuration can this account actually read?” without the temporary research helper.

## 2. CLI contract and proposed defaults

```sh
homecom settings --device '<gateway-id>'
homecom settings --device '<gateway-id>' --json
homecom settings --section heating --device '<gateway-id>' --json
homecom settings --section hot-water --device '<gateway-id>'
homecom settings --section heat-source --device '<gateway-id>'
homecom settings --include-schedules --device '<gateway-id>' --json
homecom settings --include-schedules --details --device '<gateway-id>'
```

- Require an explicit `--device`; never select a gateway implicitly.
- `--section all|heating|hot-water|heat-source`, default `all`. One section per invocation; no separate circuit filter in this increment.
- Include all discovered circuits of the selected families. Do not hardcode `hc1`, `dhw1`, preset IDs or program A.
- `--include-schedules` opts into reading selected heating-program definitions. It changes requests and JSON, and may expose household routines. Reject it with `--section hot-water` or `heat-source` before authentication/network access: readable DHW schedules have not been established.
- Default reads include selected heating-program ID/mode but **not schedule definitions or user-defined names**.
- `--details` changes only human rendering: bounds, allowed values and, if already requested with `--include-schedules`, switch points. JSON always includes the full requested result. Do not let `--details` silently fetch schedules.
- No date, timezone, resolution, write or set-value options. A configuration snapshot is current observations, not dated configuration history.
- Validate missing/conflicting/unknown arguments before network access. Reuse existing login and `--json` handling.

Keep `status`, `energy`, `info`, diagnostic `get` and existing `resources --probe` request semantics unchanged. Do not widen live probes accidentally by adding settings to their shared catalogue. Initially document settings routes separately; catalogue/probe expansion is not required for this increment.

## 3. Resource selection

Use the verified readable resources as normal defaults, not every candidate from the research. Every path remains a validated query-free suffix read through existing bulk transport.

| Group | Scalar/context resources |
| --- | --- |
| Heating circuit | `controlType`, `heatingType`, `currentRoomSetpoint`, `manualRoomSetpoint`, `operationMode`, `currentSuWiMode`, `suWiSwitchMode`, `suWiThreshold`, `maxFlowTemp`, `activeSwitchProgram`, `switchProgramMode` |
| Hot-water circuit | `operationMode`, `currentTemperatureLevel`, `currentSetpoint`, `singleChargeSetpoint`, `chargeDuration`, `dhwType`, `tdMode`, `reduceTempOnAlarm` |
| Heat source | `/heatSources/additionalHeater/operationMode`, `/heatSources/standbyMode` |

For each selected circuit, also read its `temperatureLevels` collection and then its validated direct-child preset references. Retain the preset identifier rather than assuming a universal fixed preset list. Do not guess missing preset paths when the collection is unreadable.

With `--include-schedules`, also read each selected heating circuit's `switchPrograms` collection. Read **only the program identified by `activeSwitchProgram`**, after validating its identifier and matching it against the collection's direct-child references. Do not fetch every inactive program, manufacture A/B, follow `nameA`/other name resources, or interpret arbitrary returned URLs as request targets. If the selection/collection is unavailable or malformed, report why the definition was not requested; do not guess a program.

A selected schedule can exist while manual mode is active. Call it a **selected program**, not proof of an effective schedule. Do not reconstruct an effective target timeline until override, mode and schedule semantics are verified.

### Known limitations, without extra default requests

Return explicit catalogue/evidence notices for:

- Heating-curve parameters and room offset: advertised parent resources returned cloud 403 during the survey; individual curve-parameter endpoints remain unverified.
- Hot-water schedule: surveyed singular path and advertised plural collection both returned 403.
- Detailed backup-heater thresholds/power limits, pump settings and full thermal-disinfection configuration: not established as readable.

Notices must say **not requested in this invocation** and identify their source as prior survey evidence. Do not attach a fabricated current HTTP status, claim permanent hardware incapability or conflate these notices with requested-resource failures. A forbidden parent does not establish that every child is forbidden: the auxiliary-heater mode was readable despite its parent collection being forbidden.

No new “probe restricted settings” option in the initial command. Future investigation requires source-backed endpoints and separate authorization, not a crawler or permission bypass.

## 4. Core API and owned models

Add one focused public operation on the existing partial `HomeComClient`, implemented in a settings-specific file rather than growing CLI interpretation logic:

```csharp
Task<HomeComSettings> ReadSettingsAsync(
    string gatewayId,
    SettingsReadOptions? options = null,
    CancellationToken cancellationToken = default);
```

Suggested records, with final names following repository conventions:

- `SettingsReadOptions`: section selection and schedule inclusion, validated in Core too.
- `HomeComSettings`: explicit gateway, selected scope/options, observation window, circuit discovery, circuit/heat-source groups, per-resource results, notices and completeness/usability indicators.
- `SettingReading`: stable semantic key, circuit/family, source path, role, normalized scalar value/unit where verified, interpretation outcome, owned raw payload and returned constraint metadata.
- `SettingsSchedule`: circuit/program ID, selection/mode context, resource outcome, owned payload, ordered switch points or an explicit invalid/uninterpreted result.
- `SettingsNotice`: stable reason code, affected scope, evidence source and whether observed now or historical/unverified.

Roles distinguish **target**, **preset**, **limit**, **mode/type**, and **operating context**. Do not present every read value as an adjustable setting.

Keep Core independent of Spectre, CLI settings classes, EF/SQLite, filesystem and persistent configuration. Reuse `HttpClient`, `IHomeComTokenProvider`, owned `JsonElement`, injected `TimeProvider`, `CircuitDiscoveryResult`, `ResourceReadResult` and existing bounded transport. No interface per record/service and no new resilience framework.

### Value and constraint semantics

- Preserve numeric precision, original enum strings, units, unknown fields and per-resource statuses.
- Missing/malformed/null values are unavailable, never zero or an invented default. Legitimate numeric zero remains numeric zero, including the provider's off-preset representation.
- Keep `minValue`, `maxValue`, `stepSize`, `allowedValues`, `state` and `writeable` metadata when present. Optional missing constraints do not invalidate an otherwise usable value.
- Validate returned scalar kind and known unit before normalization. Unexpected types/units remain inspectable raw data with an explicit interpretation warning, not normalized usable settings.
- Bounds can depend on other settings. They are reported provider constraints, not tuning advice or proof that every number within a range can safely be applied.
- `writeable` is provider metadata only. It never grants CLI control permission; do not label it “safe to change”.
- Room targets are not measured room temperature. `maxFlowTemp` is a limit, not actual supply temperature.
- DHW `currentSetpoint` and level presets are distinct observations; do not force equality or infer the active heating/hygiene strategy.
- Auxiliary-heater mode does not imply the heater is running. `tdMode` alone is not a hygiene/safety assessment. Preserve uncertain enums such as `wdcsimplified` without inventing detailed algorithm translations.

## 5. Bounded retrieval and partial failures

Use a small, explicit staged read operation:

1. Validate arguments/options. For `heat-source` only, skip circuit discovery entirely.
2. Discover selected circuit families through existing validated discovery. Reusing the existing two-family discovery is acceptable initially; do not interpret an unselected family's failure as failure of selected data, while retaining its observation if it was requested.
3. Calculate/deduplicate the full fixed second-phase request set, including preset collections and optional heating-program collections, before fetching it.
4. Validate collection references and selected program IDs. Calculate the complete final preset/program request set before fetching it. Never follow references beyond these named collection types.
5. Read final leaves and assemble results in deterministic section/circuit/setting order, independent of bulk response order.

Retain current limits of **16 discovered circuits**, **30 paths per sequential batch**, plus an invocation-wide bound of **128 distinct requested paths across all phases**, including discovery/collections. The existing per-call bulk limit alone is insufficient for a staged operation.

Additional initial bounds: at most **8 preset children per circuit** and **one selected schedule definition per heating circuit**. Validate/deduplicate references before counting. Reject URLs, encoded paths, queries, traversal, cross-family/cross-circuit references and nested descendants. Do not silently discard malformed references or truncate a set to fit a limit.

When a later stage exceeds a bound, stop before fetching that stage, return a safe limit failure and retain successful earlier observations. A selection that fits discovery but exceeds total settings limits must fail explicitly, not lose circuits silently. Do not apply a theoretical worst-case reservation that rejects a small actual final set unnecessarily.

For schedules, impose a documented defensive maximum of **256 switch points per returned program**, separate from provider-reported limits. Preserve ordered entries and returned scheduling/raster metadata. Preserve raw day/time/setpoint representations; no timezone conversion, invented UTC timestamps or execution simulation. Malformed/oversized definitions produce explicit invalid/limit outcomes, never silent truncation. Do not reject an entire valid program solely because an enum value is unfamiliar; retain it as uninterpreted.

Reuse existing one-401 renewal/replay, bounded transport retries, Retry-After policy and fresh request content. Nested forbidden/not-found failures remain visible without per-resource retries. Stop subsequent network phases after cancellation, authentication rejection or an overall transport/batch failure; preserve earlier results. Optional circuit/leaf failures need not prevent useful reads for other selected groups.

The snapshot is **not atomic**. Include local `observationStartedAt`/`observedAt` from the injected clock; these are neither device measurement timestamps nor proof that every setting applied at one instant.

## 6. JSON, human output and exits

Reuse the existing single-document `data`/`meta` envelope and aggregate error retention. Do not print progress, ANSI, prompts or extra documents in JSON mode.

The JSON result should include:

- Explicit target and requested section/schedule options.
- Discovery/family outcomes and actual circuit IDs.
- Grouped settings with semantic keys/roles, source paths, owned payloads and available constraints.
- Selected-program context, optional definition/switch points and explicit reasons for omitted definitions.
- `resourcesComplete`: success of all **requested** discovery/collection/leaf reads.
- A separate interpretation-completeness indicator and counts of usable/unavailable/invalid settings; successful HTTP does not prove a usable schema.
- `hasUsableSettings`: actual scalar/preset settings or valid requested schedule data, **not merely a readable reference collection**.
- Explicit `schedulesIncluded`/not-requested state and independent limitation notices. Neither `resourcesComplete` nor interpretation completeness means full installer configuration is known.
- Per-resource server/gateway statuses, safe categories and local observation metadata. If failure occurs partway, emit one `error` plus retained `data`/`meta` document.

Human output groups heat source, each heating circuit and each hot-water circuit. Show setting label, value/unit, role and availability. `--details` adds returned constraints, raw enum context and requested schedule switch points. Escape untrusted Spectre markup/control characters, including values and circuit/program identifiers. Avoid repeating large raw JSON blobs in the normal human table.

Always make the principal scope warning visible: **partial readable configuration; heating curve/installer settings may be unavailable**. Show permission/collection/interpretation failures explicitly. Do not claim that a readable setting has its default value or that the system is optimally configured.

Keep existing exits:

- `0`: some usable requested settings, with explicit partial warnings where necessary. An explicitly selected heating/hot-water section with a valid empty circuit list is also a successful empty/not-applicable snapshot, provided there is no execution failure.
- `1`: no usable settings, malformed/local/upstream failure, exceeded bounds or cancellation; retain partial results on execution failure. Discovery success alone must not mask all setting reads failing.
- `2`: invalid/missing/conflicting arguments/options.
- `3`: authentication or command-level permission rejection under the existing aggregate contract. One optional forbidden setting is not a completely unauthenticated account.

Use the current aggregate renderer where possible. If it needs interpretation-failure/limit metadata, make a small explicit extension and regression-test existing commands rather than treating raw transport success as settings usability or globally reclassifying optional failures.

## 7. Privacy and agent use

- Do not request `/system/info`, heat-source identity info, circuit names, program names or unrelated telemetry as part of this command.
- Exclude `/name` and `switchPrograms/name{programId}` targets. Program identifiers and selected schedules are not user-friendly name exports.
- Full schedules require `--include-schedules`; warn in help that JSON/details can reveal household routines. Do not claim comprehensive anonymization of arbitrary provider fields: explicit output still needs sanitization before sharing.
- Preserve owned raw JSON in requested results for inspection, not in logs, test snapshots, local history tables or agent memory by default.
- Do not automatically call `energy`/`status` or infer weather/comfort requirements. Document separately invoking these commands for a human-reviewed analysis.
- No recommendations to reduce hygiene protections, alter heater safety behavior or autonomously apply changes. Recommendations/physical control require separate scope and evidence.

## 8. Tests and verification

Use synthetic/sanitized fixtures only; no actual gateway IDs, installation values, names or household schedules from the survey.

### Core and request boundaries

- All sections and schedule-option combinations, including invalid Core options before token-provider access.
- Multiple/nonstandard circuit IDs; discovery partial failure; selected versus unselected families; valid empty collections; no circuit discovery for heat-source-only.
- Exact default paths; no info/name/restricted resources; optional schedules absent by default; no accidental changes to existing probes/status/energy.
- Preset direct-child validation, empty lists, duplicates, unknown preset IDs, traversal/URLs/encoded/cross-circuit/nested references and per-circuit bounds.
- Selected program ID is not hardcoded; only a validated advertised selected definition is read. Exclude name resources and inactive programs; preserve manual-mode context. Missing/malformed selection or collection never triggers guesses.
- Scalar numeric/enum metadata, zero versus null/malformed, incompatible units/types, missing optional constraints, unknown fields/enums and owned payload lifetimes.
- Returned DHW current target differing from presets; off preset not a measured zero; maximum flow limit not actual temperature; auxiliary mode not a running-state inference.
- Schedule structure/order, empty/unknown entries, provider limits/raster, defensive switch-point bound and explicit invalid/oversized outcomes without truncation or invented timestamps.
- 30-path splitting, 16-circuit bound, cumulative 128-target limit across phases and stopping before a prohibited stage while retaining earlier reads.
- Nested 403/404, all actual setting reads failing despite successful discovery, malformed collections, overall batch failure and cancellation between phases. No extra reads after an execution failure; no retry storms or permission workarounds.
- Injected-clock observation window; no assumption of atomic device snapshot.

### CLI, packaging and regressions

- Human/JSON success, partial, valid empty, all-failed and argument/auth/limit/cancellation exits; exactly one JSON document with retained partial results.
- `--details` changes rendering only; `--include-schedules` changes requests and JSON. Default output never contains a schedule definition or requested user-friendly name.
- Safe rendering for malicious markup/control characters; safe errors never echo arbitrary upstream bodies or secret-bearing exception details.
- README/help and synthetic JSON contract examples; standalone help/argument/offline smoke checks for the new command without credentials.
- Extend the isolated Core package consumer to call `ReadSettingsAsync` and consume new public models without CLI/storage services.
- Existing login, encrypted SQLite, two-process refresh, stateless, read-command and Python release/installer tests remain green. No auth database migration is needed.
- Run pinned CSharpier and `.agents/skills/codehealth/SKILL.md` on implemented C# changes; fix actionable findings, retest and report unsupported metric coverage honestly. Do not metric-refactor declarative catalogue/registration wiring or tests.

## 9. Delivery sequence and acceptance gates

1. **Contracts and scalar snapshot.** Add synthetic fixtures, options/models, verified fixed resource sets and `ReadSettingsAsync`; demonstrate correct target/preset/limit distinctions and actual-settings usability.
2. **Bounded preset/schedule stages.** Add collection-driven presets, optional selected heating-program definitions, cross-phase limits, omitted-definition reasons and partial-result retention.
3. **CLI and output.** Add `settings`, section/options validation, grouped human rendering, detailed constraints/switch points and stable aggregate JSON/exits/privacy behavior.
4. **Regression and documentation.** Update README/help/output contract/Core-consumer/standalone smoke coverage. Run builds/tests, formatting, CodeHealth and release/installer regressions; document remaining restrictions instead of promising complete settings access.
5. **Separately authorized read-only acceptance.** With explicit user approval, compare the new command's selected values with existing diagnostic reads/HomeCom Easy. Verify default requests exclude names/schedules/restricted probes, then separately opt into the selected heating schedule. Make no changes; do not weaken safety/hygiene settings. Implementation itself does not authorize another live survey.

After delivery the command is locally runnable with `dotnet run --project src/HomeCom.Cli -- settings ...`. Tags, NuGet/GitHub publication and physical configuration writes remain separately authorized.
