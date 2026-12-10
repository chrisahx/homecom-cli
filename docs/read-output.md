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
