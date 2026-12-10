# Plan: verified read commands and dated energy history

Status: proposed implementation plan. **Planning only; no implementation, new live requests, physical writes or publication authorized by this document.**

This extends the original `PLAN.md` using the installation evidence in [readable-resources.md](readable-resources.md). It does not replace the original security, authentication, package-boundary or release requirements.

## 1. Outcome and scope

Make the verified data accessible through supported CLI commands and independently reusable Core methods:

- Yesterday, today and a specific day's recorded energy consumption and produced heat.
- Daily breakdowns for a month, monthly breakdowns for a year and lifetime counters.
- Separate total/heating/hot-water domains and compressor/electric-heater/produced-heat metrics.
- Current temperatures, operating states, targets, modulation and system counters.
- Discovered heating/DHW circuits, system information and a bounded availability inventory.

Everything remains read-only. No settings changes, raw method overrides, implicit gateway selection, background polling, local telemetry storage, COP calculation or unverified instantaneous electrical-power claims.

**Do energy first:** the first usable increment must answer “what did I consume yesterday?” without a temporary research harness.

## 2. Proposed command surface

All commands require `--device <gateway-id>`, support human output and `--json`, and reuse the existing login. Existing `auth`, `devices` and strict diagnostic `get` commands remain compatible.

### Energy: one period per invocation

```sh
# Recorded consumption and produced heat, with heating/hot-water breakdowns
homecom energy --date yesterday --timezone Europe/Stockholm --device '<gateway-id>' --json
homecom energy --date today --timezone Europe/Stockholm --device '<gateway-id>' --json
homecom energy --date 2026-12-09 --device '<gateway-id>' --json

# Daily buckets for a month; monthly buckets for a year
homecom energy --month 2026-12 --device '<gateway-id>' --json
homecom energy --year 2026 --device '<gateway-id>' --json

# Existing lifetime-style counters
homecom energy --lifetime --device '<gateway-id>' --json

# Optional domain selection and human bucket detail
homecom energy --date 2026-12-09 --domain heating --details --device '<gateway-id>'
```

Rules:

- Require exactly one of `--date`, `--month`, `--year`, `--lifetime`; do not silently choose today.
- `--date` accepts `YYYY-MM-DD`, `today` or `yesterday`. Month/year accept strict `YYYY-MM`/`YYYY` only initially. Reject invalid dates and incompatible options before network access.
- `--domain total|heating|hot-water|all`, default **all**. Translate friendly names to `total`, `ch`, `dhw` in Core. Do not query cooling/pool by default: their surveyed resources failed.
- Fetch all three metrics for each selected domain. At most nine resource paths for a normal energy request.
- JSON always contains available buckets and summaries. `--details` only changes human rendering, not query semantics.
- Add `--resolution auto|hourly|daily` for `--date` only; default `auto`. Month/year have their native daily/monthly resolutions and reject this option. Lifetime rejects both resolution and timezone options.
- No date ranges, recursive history download or automatic all-years import in this increment.

### Relative dates and timezone

- Relative selectors require `--timezone <IANA-zone>` or explicitly configured `HOMECOM_TIME_ZONE`; the command option wins. Do not silently use the executing machine's calendar, especially on agents/servers.
- Use injected `TimeProvider` and the selected zone to resolve yesterday/today once per invocation. Resolve at calendar midnight, not by subtracting 24 hours from an instant.
- Absolute date/month/year selectors can be used without a timezone: send the provider's calendar interval literally. Report timezone as unknown and do not invent offset-bearing bucket timestamps or definitive period-ended assertions.
- A supplied timezone is the **user-selected calendar basis**, not verified gateway timezone. Return its source and `deviceTimezoneVerified: false` until independent evidence establishes the gateway convention.
- Preserve bucket ordinals and source interval/sample rate. Do not assign UTC instants to hourly buckets until device timezone/DST ordering is verified. Never hardcode 24 hours as the only valid day length.
- Verify IANA-zone resolution on Windows/Linux/macOS in tests and give a safe argument error for unknown/unavailable zones. No new persistent configuration table is needed.

### Current readings and discovery

```sh
homecom circuits --device '<gateway-id>' --json
homecom status --device '<gateway-id>' --json
homecom info --device '<gateway-id>' --json
homecom resources --device '<gateway-id>' --probe --json
```

| Command | Responsibility |
| --- | --- |
| `circuits` | Read `/heatingCircuits` and `/dhwCircuits`, validate/deduplicate references, return actual circuit IDs and per-family outcomes. |
| `status` | A current snapshot of verified base resources plus readings for all discovered circuits. No historical energy download or permanent capability inference. |
| `info` | Read `/system/info` and `/heatSources/info`, preserving useful structure without inventing a model DTO. Warn that explicit info output can contain installation identifiers. |
| `resources --probe` | Check a small documented, source-backed catalogue and report actual server/gateway statuses, availability and observation time. No recursive endpoint guessing or exhaustive crawler. |

`resources` without `--probe` lists the catalogue and its source/verification labels **without live requests**; it must not claim those resources are currently available on the selected gateway. A probe checks the catalogue's latest readings and circuit resources, plus a small current-period recording sample, not the entire history. Keep statuses per observation, not a persistent unsupported cache.

The catalogue is the union of explicitly documented/tested paths, not a giant capability framework. Known failed optional paths may be included in an explicit probe, but are omitted from normal status/energy defaults.

### Status contents

- Outdoor, supply and return temperatures.
- Heating, compressor and electric-heater status, plus modulation.
- Raw heat-demand structure until its detailed schema is understood.
- System working time with its returned unit and structured start counters, without claiming compressor-only semantics.
- Per discovered heating circuit: room target, operating mode and summer/winter state. Do not present the target as measured room temperature.
- Per discovered DHW circuit: actual temperature, mode, temperature level and charge state.
- Missing room-temperature/system-pressure readings are not filled with zero or inferred from another measurement.

## 3. Core implementation

### Shared read-only bulk transport

Extend `HomeComClient` with a small bulk-read method and owned result models:

- Accept explicit gateway ID plus validated resource paths; split into at most **30 paths per batch** and send batches sequentially.
- Use the verified `POST /pointt-api/api/v1/bulk` body; omit `/resource` in `resourcePaths`.
- Keep `get`'s current path validation strict. Construct recordings queries separately from validated path components and encoded period parameters. Do not expose arbitrary query strings, URLs or generic POST operations in the CLI.
- Factor the existing read request loop just enough to reuse bounded retries, cancellation and one 401 renewal/replay for GET and read-only bulk POST. Recreate request/content for every attempt. Do not introduce a general transport/resilience framework.
- Check `serverStatus` before `gatewayResponse.status`, and only use payload after both indicate success. Bulk HTTP 200 must not become blanket success.
- Match returned gateway/path against requested targets and map results back to requested order. Surface missing, duplicate, unexpected, malformed or null result entries without allowing one to overwrite another unnoticed.
- Return an explicit outcome for every requested path, including batches not completed after cancellation or an overall failure. Preserve successful earlier results where a later batch fails.
- Keep cloud failure, gateway failure, forbidden, not-found, malformed response and no-data categories distinguishable. Use safe exceptions/metadata, never arbitrary upstream error bodies.

Avoid automatic per-resource retry storms when a whole batch has nested failures. The shared bounded policy governs eligible transport/HTTP read failures; nested failures remain visible to callers.

### Small public models and methods

Use useful records such as `ResourceReadResult`, `CircuitDiscoveryResult`, `HomeComStatus`, `EnergyPeriod`, `EnergySeries`, `EnergyBucket` and `EnergyResult`. Final names may follow existing conventions; no interface per model/service.

Proposed operations on Core (or one focused Core energy helper if this keeps the client cohesive):

- Read bulk resources.
- Discover circuits and select the reusable status resource set.
- Read a current status snapshot and system/heat-source info.
- Read energy for a validated day/month/year and lifetime counters.

All operations use `HttpClient`, async/cancellation, existing `IHomeComTokenProvider` and optional `TimeProvider`. Core must remain usable without CLI, EF, SQLite, Spectre or filesystem services. CLI translates arguments, selects the explicit gateway and renders results; resource interpretation belongs in Core.

Preserve owned `JsonElement` payloads for info, unknown fields, demand and structured start counters. Add normalized measurements only where units and meanings are established. Never follow URLs supplied in circuit references or `recordedResource`.

### Circuit and request bounds

Validate circuit references against their expected resource family, extracting only a direct child circuit ID. Reject traversal/URLs, deduplicate references and do not hardcode `hc1`/`dhw1`.

Proposed initial safety limits: at most 16 discovered circuits and 128 requested resources per status/probe invocation. After discovery, calculate the complete second-phase request set before fetching it; report a limit error rather than silently dropping circuits. Fixtures must exercise limits and batch splitting. Do not expose every internal limit as a CLI option without a real use case.

## 4. Energy semantics and retrieval

### Period requests

Use the verified legacy recordings family:

```text
/recordings/heatSources/emon/{total|ch|dhw}/{compressor|eheater|outputProduced}?interval={period}
```

- Day: native hourly array for the selected date.
- Month: native daily array for the selected month.
- Year: native monthly array for the selected year.
- Lifetime: `/heatSources/emon/{totalConsumption|chConsumption|dhwConsumption}`.

Preserve source interval, `recordingType`, sample-rate strings (`P1H`, `P1D`, `P31D`), units, bucket order and raw sample counts. Validate the returned interval/unit and bucket schema before summarizing; a mismatched period or incompatible unit is not usable energy data.

### Missing buckets, totals and coverage

- `c == 0` means missing/unpopulated, even if `y == 1`. Normalized value is null; preserve the raw bucket separately.
- Positive `c` with numeric finite `y` is a populated reading; populated zero stays zero. Missing/invalid/non-numeric/negative sample counts or malformed values are explicit unavailable/invalid outcomes, never zeros.
- Sum only valid populated values. Call this an **observed subtotal** when slots or the period are incomplete; never present it as a guaranteed full-day total.
- Keep numeric precision from the returned JSON; avoid premature rounding. Render rounded human values only at the output boundary.
- Report requested/populated/missing/invalid slot counts and temporal state separately from request success. Positive `c` alone does not establish a completed period or a precise coverage percentage.
- Compute a recorded input subtotal from compressor + electric-heater values only when both are available, use compatible units and describe the same selected period with matching usable bucket coverage (or both provide the corresponding daily bucket). If coverage differs, leave the combined subtotal unavailable and retain the component readings. Label its included components; it is **not an independently metered whole-installation electricity total**.
- Keep produced heat separate. Never add produced heat to consumption, add `total` to its heating/DHW breakdowns, or silently substitute a missing component with zero. No COP calculation.
- Lifetime values remain labeled counters with unknown reset history, not dated consumption.

### Bounded fallback for older days

For `--date ... --resolution auto`:

1. Request hourly series for the day.
2. If a series is unavailable, has no populated data, or has missing buckets for an ended day, request the containing month's daily series once for the selected domains.
3. Where the requested day's daily bucket is usable, use that whole bucket as the daily summary and report `sourceResolution: daily`. Do not add it to hourly readings or fill individual hours from it.
4. Keep hourly results available for inspection, clearly separated from the selected summary source. Report source resolution per series when availability differs.
5. If neither source has data, return no-data for that series. Do not manufacture a date from monthly/yearly/lifetime totals.

`--resolution hourly` requests hourly data only and reports gaps. `--resolution daily` requests the containing month and selects the requested day directly. Fallback is triggered by availability/coverage evidence, not 403 permission failures or rate limits. Current-day partial hourly readings do not trigger repeated fallback just because the day is still in progress.

A normal energy query needs at most nine paths; day auto-fallback needs at most another nine, in one additional batch. Month/year arrays are bounded by their period; there is no invented pagination contract, hidden unlimited backfill or automatic retention probing. If timezone/period-end state is unknown, only unavailable/all-missing hourly data triggers automatic fallback; otherwise preserve the uncertainty.

## 5. JSON, human output and exits

Retain the existing envelope and exit codes. New success results use `data` plus `meta`; failures use `error`. When an aggregate command fails after some reads, permit **one** document containing `error` plus retained `data`/`meta` so successful results are not lost.

Energy output should identify:

- Explicit target and resolved calendar interval, selector, timezone/source and timezone-verification state.
- Domain and metric, unit, source resource/period/resolution and original sample rate.
- Ordered buckets with index/calendar label, value/null, raw sample count and availability.
- Observed subtotal, missing/invalid counts, selected summary source and current/ended/unknown temporal state.
- Per-resource server/gateway status and safe failure category.

Use a resource-completeness indicator (for example `resourcesComplete`) **separate from measurement coverage and period state**. A successful response for every resource does not imply a full day's measurements.

Exit behavior:

- `0`: at least some usable requested data returned; partial availability is explicit in the document and human warning.
- `1`: no usable data, malformed/local/upstream failure or cancellation. Preserve available results if execution failed partway through.
- `2`: invalid/missing/conflicting arguments, including missing explicit gateway or required relative-date timezone.
- `3`: authentication failure or command-level permission rejection. Do not classify one optional forbidden resource as a completely unauthenticated account.

Treat an empty but valid circuit list as a successful discovery result, not “all resources failed.” Distinguish that from malformed discovery or unreadable circuit collections. For energy, all requested series having no populated readings is an explicit no-data failure, even if every HTTP request succeeded.

Human output: summary tables grouped by total/heating/hot water; show recorded input components and produced heat in separate columns, period/coverage warnings and timezone basis. `--details` renders buckets. Status tables group system/heating/DHW, retain units and display unavailable values as unavailable. Escape all untrusted Spectre markup. JSON remains exactly one document with no prompts/ANSI/spinners.

Use injected `TimeProvider` for relative-date resolution and observation metadata; local observation time must never be labeled a device measurement timestamp.

## 6. Tests and verification

Use the existing xUnit project, fake HTTP handler and synthetic/sanitized fixtures. Do not put credentials, real gateway IDs, raw identity responses or user telemetry into tests.

### Required boundary tests

- Bulk body/path encoding, no `/resource` prefix, 30-path splitting, stable requested ordering and cancellation.
- Outer/nested statuses, partial results, null payloads, duplicate/missing/unexpected resources, malformed JSON and retained earlier batches on later failure.
- One synchronized 401 renewal/replay for bulk reads, no renewal on 403, bounded transient retries/Retry-After and fresh content per replay. Existing OAuth single-use protections must remain unchanged.
- Circuit reference parsing, multiple/nonstandard IDs, empty collections, malicious references, duplicate IDs and request limits.
- Every energy selector/domain/resolution combination, mutual exclusion, invalid dates/leap years, timezone validation and midnight boundaries with `TimeProvider`.
- Hourly/daily/monthly fixture shapes; c=0/y=1 placeholders, real zero, malformed counts/values, partial periods, mismatched intervals/units and preserved raw metadata.
- Synthetic 23/24/25-bucket days without invented UTC timestamps or a hardcoded 24-bucket rejection. These tests are robustness checks, not proof of actual Bosch DST behavior.
- Older-day fallback, no hourly/daily double counting, selected-day indexing in leap/non-leap months, and no-data/permission/rate-limit behavior. No fallback from a year's monthly totals to a fabricated daily result.
- Compressor/eheater input subtotal rules and prevention of thermal-input/domain double counting.
- Human/JSON success, partial, all-failed and argument/auth errors; exactly one JSON document and stable exits.
- Existing login, encrypted SQLite, two-process refresh and stateless tests remain green.

Update the isolated Core package-consumer smoke test to consume new models/methods without CLI services, and standalone smoke help/argument checks to cover the new commands without live credentials. Retain the Python release/installer tests and separate publication gates.

After C# implementation, follow `.agents/skills/codehealth/SKILL.md`: pinned formatting, eligible production-code review, actionable fixes, retesting and honest reporting of unsupported metric coverage. Do not metric-refactor wiring, generated migrations or tests. No auth database migration should be needed for these read commands.

## 7. Delivery sequence and acceptance gates

1. **Contracts and bulk foundation.** Add sanitized recording/circuit/partial-response fixtures, shared read-only bulk handling and result models. Existing tests pass; new tests prove nested failures and batch bounds.
2. **Yesterday first.** Add `energy --date`, three domains, populated-bucket summaries and selected timezone handling. A fixture-backed invocation returns heating/hot-water/total with no placeholders counted. Native hourly and daily fallback paths are tested.
3. **Month/year/lifetime.** Add period selectors, bounded history behavior, coverage metadata and human bucket details. Tests prove monthly data is never misrepresented as daily data.
4. **Other verified readings.** Add `circuits`, `status`, `info` and bounded `resources --probe`, using discovered circuit IDs and explicit per-resource results. Every successful resource in the survey has a supported route through these commands, energy commands or existing strict `get`.
5. **Usability and regression checks.** Update README/help, JSON contract examples and Core consumer/standalone smoke checks. Run full tests, formatter and CodeHealth review. Document remaining timezone/retention/accuracy limitations rather than promising unsupported guarantees.
6. **Separately authorized read-only acceptance.** With explicit user approval, run the new commands against the installation and compare yesterday/today/month figures to HomeCom Easy. Verify broader domain/period combinations not covered by the original survey; investigate timezone and rollover behavior. Do not make writes or assume this plan authorizes another live survey.

The implementation is locally usable after step 2; no release/publication is required to run it with `dotnet run --project src/HomeCom.Cli -- ...`. Release tagging and NuGet/GitHub publication remain separately approved.

## 8. Deferred deliberately

Arbitrary HTTP/query commands; physical controls; instantaneous electrical-power claims; COP; exhaustive endpoint discovery; persistent availability caching; telemetry databases; polling/scheduling; CSV exports; date ranges and multi-year backfills; replacing missing history with counter estimates; newer EMON3 query endpoints until needed and verified.

## Proposed defaults for review

- Keep the promised `homecom energy --date ...` shape rather than introduce unnecessary subcommands.
- Show total + heating + hot water by default, with all three reported metrics kept distinct.
- Require an explicit calendar basis for relative dates; never silently infer device timezone from the machine.
- Use bounded daily fallback when older hourly data is missing, always exposing source resolution.
- Treat the inventory as installation-specific observations, not universal hardware capabilities.
- Read-only scope, explicit gateway selection, existing encrypted authentication and independent Core usability remain unchanged.
