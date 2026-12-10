# Readable resources: verified installation survey

## Evidence and limits

On 10 December 2026, following the user's request to research their installation, an authenticated **read-only** survey checked 58 resource requests in three sequential PointT bulk batches (25, 18 and 15 paths). Both `serverStatus` and `gatewayResponse.status` were checked. No device settings were changed; no controls, arbitrary writes or remote account changes were sent. The existing CLI token provider supplied credentials without printing or exporting them.

This is an inventory of **tested paths**, not an exhaustive capability guarantee. Results apply to the installation surveyed, not every K30RF module. The user's gateway ID and raw identity responses are deliberately omitted. The temporary research harness was outside the repository; no production API/CLI commands were added by this research.

A separately authorized follow-up checked configuration resources, including temperature presets, schedules and maximum flow-temperature limits. See [readable-settings.md](readable-settings.md) for those results and the heating-curve/installer-setting permission limitations.

## Key finding: daily consumption IS available

The working history family is:

```text
/recordings/heatSources/emon/{domain}/{metric}?interval={period}
```

Domains verified: `total`, `ch` (central heating), `dhw` (domestic hot water).
Metrics verified: `compressor`, `eheater`, `outputProduced`.
Unit returned: `kWh`; payload type: `yRecording`; recording type: `actual`.

| Period parameter | Actual response on this installation |
| --- | --- |
| `interval=2026-12-10` | 24 hourly slots, `sampleRate: P1H`; current day partially populated |
| `interval=2026-12-09` | 24 populated hourly slots for each total metric |
| `interval=2026-12` | 31 daily slots, `sampleRate: P1D`; future days unpopulated |
| `interval=2026-11` | 30 populated daily compressor slots |
| `interval=2026` | 12 monthly compressor slots, `sampleRate: P31D` |
| `interval=2025` | 12 populated monthly compressor slots |

The full nine domain/metric combinations were verified for the current day and current month. The previous day's hourly query was verified for the three `total` metrics. Previous-month and previous-year queries were checked for `total/compressor` only; do not generalize those checks to every domain or metric without testing.

Yesterday's hourly sums agreed with the corresponding daily slots in the current month's response. This confirms usable previous-day retrieval, not merely a lifetime counter or a projection.

**Transport matters:** these tests used the read-only `POST /pointt-api/api/v1/bulk`, with dated paths in `resourcePaths`. The community integration explicitly documents ordinary single-resource GET as unreliable/unavailable for this recordings tier. A POST here performs resource reads; it is not a physical control. The endpoint catalogue labels some recording resources GET, but working client handling and the live bulk results are stronger evidence for this installation.

Example request shape (synthetic gateway placeholder):

```json
[
  {
    "gatewayId": "<explicit-gateway-id>",
    "resourcePaths": [
      "/recordings/heatSources/emon/total/compressor?interval=2026-12-09",
      "/recordings/heatSources/emon/total/eheater?interval=2026-12-09",
      "/recordings/heatSources/emon/total/outputProduced?interval=2026-12-09"
    ]
  }
]
```

The current CLI's `get` command does **not** implement this: it only sends GET and rejects query parameters. Simply relaxing its path validation would therefore be the wrong fix. A dedicated bounded recordings/energy API and CLI command should build validated period parameters and use the read-only bulk transport.

### Bucket semantics: do not count missing data

Observed payload fields:

```text
id, type, writeable, unitOfMeasure, recordedResource,
interval, sampleRate, recordingType, recording
```

`recording` is an ordered array of `{c, y}` objects. Live observations and the reference implementation agree:

- `c > 0`: populated bucket; `y` is the recorded energy quantity for the bucket.
- `c == 0`: unavailable/unpopulated bucket. Its `y` can be **1**, a placeholder, NOT a measurement.
- Populated `y == 0` is distinct from a missing bucket and must remain a legitimate zero.
- A day query gives hourly buckets; a month query gives daily buckets; a year query gives monthly buckets. Preserve the provider's sample-rate strings literally (including `P1H` and `P31D`); do not interpret a monthly bucket as a fixed 31-day duration.
- The current day/month/year are partial periods. `c` appears to describe underlying sample counts; its exact completeness/update semantics are not fully established. Positive `c` alone does not establish a finished period.
- Device timezone, daylight-saving transitions, retention limits, rounding and data accuracy have not been independently established. The community project reports approximately ten days hourly, two months daily and monthly data back to installation; that retention claim was **not** exhaustively verified here.

Keep compressor/electric-heater consumption separate from reported produced heat. No instantaneous electrical-power measurement or validated COP calculation was established by this survey.

## Lifetime energy resources: all returned HTTP/nested status 200

| Path | Observed shape |
| --- | --- |
| `/heatSources/emon/totalConsumption` | `emonValue`, `unit: kWh`, `values` with `outputProduced`, `eheater`, `compressor` |
| `/heatSources/emon/chConsumption` | Same shape, heating domain |
| `/heatSources/emon/dhwConsumption` | Same shape, domestic-hot-water domain |

Unlike recordings, these lifetime-style counter responses have no explicit recording interval. Their reset/rounding behavior still needs verification before using differences as a fallback daily meter.

## Other resources confirmed readable

The circuits below were **discovered from `refEnum.references`**, not assumed from the module model. Circuit IDs are resource-local, not gateway identifiers.

| Resource | Returned information |
| --- | --- |
| `/heatingCircuits` | Discovered `/heatingCircuits/hc1` |
| `/dhwCircuits` | Discovered `/dhwCircuits/dhw1` |
| `/system/info` | System information (`systeminfo`); contains gateway identity, do not export raw into fixtures |
| `/heatSources/info` | Heat-source information (`systeminfo`) |
| `/system/sensors/temperatures/outdoor_t1` | Outdoor temperature, C |
| `/heatSources/actualSupplyTemperature` | Supply temperature, C |
| `/heatSources/returnTemperature` | Return temperature, C |
| `/heatSources/actualModulation` | Modulation, %; not an electrical-power reading |
| `/heatSources/actualHeatDemand` | `arrayData` demand state; detailed interpretation not verified |
| `/heatSources/chStatus` | Heating status string |
| `/heatSources/compressor/status` | Compressor status string |
| `/heatSources/Source/eHeater/status` | Electric-heater status string (capitalization matters) |
| `/heatSources/workingTime/totalSystem` | Working time, seconds; do not relabel as compressor-only time |
| `/heatSources/hs1/numberOfStarts` | Structured `emonValue`; not a verified scalar compressor-start count |
| `/heatingCircuits/hc1/currentRoomSetpoint` | Current room target, C; not a measured room temperature |
| `/heatingCircuits/hc1/operationMode` | Heating operating mode |
| `/heatingCircuits/hc1/currentSuWiMode` | Summer/winter state string; detailed enum semantics not verified |
| `/dhwCircuits/dhw1/actualTemp` | Measured DHW temperature, C |
| `/dhwCircuits/dhw1/operationMode` | DHW operating mode |
| `/dhwCircuits/dhw1/currentTemperatureLevel` | DHW temperature level |
| `/dhwCircuits/dhw1/charge` | DHW charge state |

Readability does not authorize or verify writes, even when payloads advertise `writeable: 1`.

## Failed/unsupported paths observed

| Resource | Observation |
| --- | --- |
| `/heatSources/systemPressure` | Cloud server 200, gateway 404 |
| `/system/appliance/model` | Cloud server 200, gateway 404 |
| `/heatingCircuits/hc1/roomtemperature` | Cloud server 200, gateway 404; room target still readable |
| `/heatingCircuits/hc1/actualTemp` | Cloud server 403, no gateway payload |
| `/heatSources/emon/coolingConsumption` | Cloud server 200, gateway 404 |
| `/heatSources/emon/poolConsumption` | Cloud server 200, gateway 404 |
| `/recordings/heatSources/emon/cooling/compressor?interval=2026-12-10` | Cloud server 200, gateway 404 |
| `/recordings/heatSources/emon/cooling/outputProduced?interval=2026-12-10` | Cloud server 200, gateway 404 |
| `/recordings/heatSources/emon/cooling/eheater?interval=2026-12-10` | Cloud server 403 |
| `/energy/historyEntries`, `/energy/historyHourly` | User-observed GET HTTP 404 before this survey; not re-requested |

These are failed reads, never zero measurements. A 403 does not by itself prove the hardware lacks a capability; it can reflect cloud resource permissions. Do not blanket-cache all these outcomes as permanently unsupported.

## Sources pinned for reproducibility

- [`homecom_alt@f52129ff593c389db176b85fb3bafe5edc097aca/homecom_alt/k40.py`](https://github.com/serbanb11/homecom_alt/blob/f52129ff593c389db176b85fb3bafe5edc097aca/homecom_alt/k40.py#L552-L578): dated EMON recording through bulk, not the unrelated `/energy/history` path.
- [`homecom_alt/.../base.py`](https://github.com/serbanb11/homecom_alt/blob/f52129ff593c389db176b85fb3bafe5edc097aca/homecom_alt/base.py#L220-L276): batch shape and nested status handling.
- [`bosch-homecom-hass@fd07192d08141169b2b12a9bd179a41f51233092/.../__init__.py`](https://github.com/serbanb11/bosch-homecom-hass/blob/fd07192d08141169b2b12a9bd179a41f51233092/custom_components/bosch_homecom/__init__.py#L847-L874): recordings service explicitly uses bulk because single-resource GET does not expose that tier.
- [`.../const.py`](https://github.com/serbanb11/bosch-homecom-hass/blob/fd07192d08141169b2b12a9bd179a41f51233092/custom_components/bosch_homecom/const.py#L280-L325): recording metrics/domains and aggregation.
- [`.../statistics.py`](https://github.com/serbanb11/bosch-homecom-hass/blob/fd07192d08141169b2b12a9bd179a41f51233092/custom_components/bosch_homecom/statistics.py#L1-L81): multi-resolution history and empty-bucket handling.
- [`.../homecom-api-endpoints.md`](https://github.com/serbanb11/bosch-homecom-hass/blob/fd07192d08141169b2b12a9bd179a41f51233092/homecom-api-endpoints.md#L526-L556): broader candidate catalogue, not proof that every listed path works. Its newer EMON3 query family remains untested on this installation; it was unnecessary to establish working daily history.
