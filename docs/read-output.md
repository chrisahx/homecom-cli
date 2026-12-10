# Read output contract

All examples are synthetic projections; full energy documents also include `series`, `recordedInput` and per-resource outcomes. Each invocation emits exactly one document. Use `data.summaries` for selected summaries and `data.series` to inspect native buckets, source metadata, missing slots and any separate fallback series.

## Energy

```json
{
  "data": {
    "gatewayId": "synthetic",
    "period": {
      "selector": "yesterday",
      "interval": "2026-12-09",
      "kind": "day",
      "resolution": "auto",
      "timezone": "Europe/Stockholm",
      "timezoneSource": "option",
      "deviceTimezoneVerified": false,
      "temporalState": "ended"
    },
    "summaries": [
      {"domain":"total","metric":"compressor","observedSubtotal":3.125,"unit":"kWh","sourceResolution":"daily","outcome":"available"}
    ],
    "resourcesComplete": true,
    "hasUsableData": true
  },
  "meta": {"observedAt":"2026-12-10T12:00:00+00:00","resourcesComplete":true}
}
```

A bucket has an ordinal `index`, `calendarLabel`, normalized `value` (null when missing/invalid), owned `raw` JSON, `rawSampleCount`, and `availability` (`populated`, `missing`, `invalid`). Values are decimal kWh without human-display rounding. Normalized bucket `value` and `rawSampleCount` are explicitly null when unavailable; other optional null fields may be omitted by the CLI JSON serializer. A populated zero is emitted as numeric zero. `requestedSlots`, `populatedSlots`, `missingSlots` and `invalidSlots` describe each source series, not a coverage percentage. Daily fallback series retain the entire month for inspection; only the selected day's bucket contributes to `summaries`.

`sourceResolution` can differ by series. Hourly buckets retain provider order and have no inferred UTC instant. The provider interval, sample rate, recording type and raw payload are retained in each series/resource. Temporal state is `unknown` without a selected timezone (or for lifetime), otherwise `ended`, `current` or `future`. Even `ended` does not prove complete device measurements.

## Settings

`settings --device synthetic --section heating --json` returns the same single-document envelope. This synthetic **projection** omits raw resources, notices and constraints for brevity:

```json
{
  "data": {
    "gatewayId": "synthetic",
    "options": {"section":"heating","includeSchedules":false},
    "observationStartedAt":"2026-01-02T03:04:05+00:00",
    "observedAt":"2026-01-02T03:04:06+00:00",
    "groups":[
      {"family":"heating","circuitId":"zone7","readings":[
        {"key":"maxFlowTemp","family":"heating","circuitId":"zone7","role":"limit","resourcePath":"/heatingCircuits/zone7/maxFlowTemp","interpretation":"usable","value":35.125,"unit":"C"}
      ]}
    ],
    "selectedPrograms":[
      {"circuitId":"zone7","programId":"custom","operationMode":"manual","switchProgramMode":"weekly","outcome":"not_requested","switchPoints":[]}
    ],
    "resourcesComplete":true,
    "interpretationComplete":true,
    "usableSettings":1,
    "unavailableSettings":0,
    "invalidSettings":0,
    "hasUsableSettings":true,
    "schedulesIncluded":false,
    "executionFailed":false,
    "emptySelectedSection":false,
    "warning":"Partial readable configuration; heating curve/installer settings may be unavailable."
  },
  "meta":{"observedAt":"2026-01-02T03:04:06+00:00","resourcesComplete":true}
}
```

Actual results include `groups` of readings by family/circuit, discovery family/circuit outcomes, `resources`, and each reading's `resource` with owned raw `payload`, server/gateway statuses and safe outcome. `constraints` retains present `minValue`, `maxValue`, `stepSize`, `allowedValues`, `state` and `writeable`; absent metadata is not invented. Unknown provider fields remain in the payload. Unavailable/invalid normalized `value` is omitted, never substituted with zero; numeric zero is preserved, including off presets. Units/types are checked before normalization. Targets, presets, limits, mode/type and operating context are distinct roles, not universal adjustable settings.

`resourcesComplete` tracks requested-read success and safe execution completion; `interpretationComplete` also requires usable schemas/values and no current omission warnings. Neither means the full installer configuration is known. Collections alone do not set `hasUsableSettings`. A valid empty explicitly selected heating/hot-water section exits 0; successful discovery with all settings failing exits 1. Optional forbidden leaves may coexist with usable settings and exit 0. Execution/bound/cancellation failures exit 1 with retained data, unless authentication/command permission requires exit 3. Invalid options exit 2 before authentication.

Selected-program context is returned even without definitions. `--include-schedules` adds only advertised selected heating definitions and ordered `switchPoints`; `resource.payload` retains provider raster/limits and raw entries. Outcome is `valid`, `invalid_definition`, `limit_exceeded`, a resource failure or an explicit selection/collection/omission reason. No timezone conversion or effective execution timeline is inferred, including in manual mode. Details affect only human rendering.

Defensive limits: 16 discovered circuits, sequential batches of 30, **128 distinct paths across all phases**, 8 deduplicated preset children per circuit, one selected heating definition per circuit, and 256 switch points per program. An oversized stage is not fetched; earlier reads survive. Oversized programs retain raw payloads but no truncated interpreted list. Invalid URL/encoded/traversal/cross-circuit/nested references are rejected, not followed or silently discarded. Validated program-name references are excluded, never fetched.

Limitation notices identify `evidenceSource` as prior survey evidence and `observedNow:false`, explicitly saying **not requested in this invocation**. They have no fabricated current status. Current omission/validation notices have `observedNow:true`. A forbidden parent does not establish that its children are forbidden.

The window is local receipt time for a **non-atomic** snapshot, not device timestamps. Schedule definitions can expose household routines. No names/identity resources are requested, but arbitrary provider fields are not comprehensively anonymized: sanitize explicit output before sharing. Do not retain raw JSON in logs/history/agent memory by default.

## Retained partial failure

```json
{
  "data": {
    "observedAt":"2026-12-10T12:00:00+00:00",
    "resources":[
      {"gatewayId":"synthetic","resourcePath":"/system/info","outcome":"success","serverStatus":200,"gatewayStatus":200,"payload":{"type":"systeminfo"},"batchFailure":false},
      {"gatewayId":"synthetic","resourcePath":"/heatSources/info","outcome":"cancelled","batchFailure":true}
    ],
    "resourcesComplete":false
  },
  "meta":{"observedAt":"2026-12-10T12:00:00+00:00","resourcesComplete":false},
  "error":{"code":"read_incomplete","message":"No usable data or the read could not complete; inspect retained resource outcomes."}
}
```

This cancellation exits 1 despite the retained successful read. Optional per-resource forbidden/not-found results can coexist with usable data and exit 0. Command-level permission/auth rejection exits 3. Empty but valid circuit lists exit 0; all-empty energy exits 1. `observedAt` is the injected local observation clock, not a gateway measurement timestamp.

Installation info may include identifiers; never paste unsanitized output into fixtures or public logs. The catalogue without `--probe` is offline and reports source/verification labels only. Probe results are observations, not permanent capabilities.
