# Readable settings: installation-specific research

## Evidence and bounds

On 10 December 2026, following the user's explicit request to research settings exposed on their device, a bounded authenticated **read-only** check used the existing CLI login and Core bulk-read transport. Circuit collections were discovered and validated before selecting their resources. Initial candidates came from pinned public integration sources; a small follow-up set came from direct references returned by this gateway.

The check made 72 resource observations in seven sequential bulk batches: three two-resource circuit-discovery batches, then settings groups of 42 (split 30 + 12), 17 and 7. Both `serverStatus` and `gatewayResponse.status` were checked. Bulk POST performed reads only. No PUT, settings changes, physical controls, exhaustive crawler, history download or publication was performed. Existing token renewal/storage protections were reused.

The temporary research helper was outside the repository. Credentials, gateway identity, user-defined circuit/program names, raw schedules and installation setting values are not stored in this document or fixtures. This is availability/schema evidence, not a telemetry export. Observation time is local receipt time, not a device measurement timestamp.

**Conclusion:** many useful configuration settings are readable on this installation, including the maximum flow-temperature limit. However, the advertised heating-curve resource was rejected by the cloud with 403. Do not promise complete installer configuration, or infer that an advertised reference is readable.

## Confirmed readable

Every entry below returned cloud 200 and gateway 200. `{hc}` and `{dhw}` denote actually discovered circuit IDs, not assumed universal IDs.

### Heating

| Resource suffix under `/heatingCircuits/{hc}` | Interpretation / observed structure |
| --- | --- |
| Collection itself | `refEnum`; advertises direct children, including `heatCurve` and `maxFlowTemp` |
| `/controlType` | Current control type, allowed-value metadata; raw observed enum `wdcsimplified`, not a fully decoded control-algorithm specification |
| `/heatingType` | Configured heating type with allowed-value metadata |
| `/currentRoomSetpoint` | Current room **target**, not measured room temperature |
| `/manualRoomSetpoint` | Manual room target, C, returned minimum/maximum |
| `/operationMode` | Current mode and allowed values |
| `/currentSuWiMode` | Raw current summer/winter state; do not over-interpret enums |
| `/suWiSwitchMode` | Summer/winter switching mode and allowed values |
| `/suWiThreshold` | Summer/winter threshold, C, minimum/maximum/step |
| `/maxFlowTemp` | Maximum flow-temperature **limit**, C, minimum/maximum/step; not actual supply temperature |
| `/activeSwitchProgram` | Selected schedule identifier and allowed values |
| `/switchProgramMode` | Schedule mode and allowed values |
| `/switchPrograms` | `refEnum`; advertises program A and its name resource |
| `/switchPrograms/A` | `switchProgram` with 14 switch points in this observation; item fields `setpoint`, `dayOfWeek`, `time`, plus scheduling/raster limits. Actual schedule values were not persisted |
| `/temperatureLevels` | References to `comfort2` and `eco` |
| `/temperatureLevels/comfort2` | Comfort temperature preset, C, returned bounds |
| `/temperatureLevels/eco` | Eco temperature preset, C, returned bounds/state metadata |

A readable schedule does not mean it is currently controlling heating: interpret it alongside `/operationMode`. Returned temperature bounds are observations and may depend on other settings; they are not independent tuning recommendations.

### Domestic hot water

| Resource suffix under `/dhwCircuits/{dhw}` | Interpretation / observed structure |
| --- | --- |
| Collection itself | `refEnum`; advertises settings and additional restricted resources |
| `/operationMode` | Current operating mode and allowed values |
| `/currentTemperatureLevel` | Current level selector and allowed values |
| `/temperatureLevels` | References to `eco`, `high`, `low`, `off` |
| `/temperatureLevels/eco` | Temperature preset, C, returned bounds |
| `/temperatureLevels/high` | Temperature preset, C, returned bounds |
| `/temperatureLevels/low` | Temperature preset, C, returned bounds |
| `/temperatureLevels/off` | Numeric off-level representation; do not interpret zero as an actual measured water temperature |
| `/singleChargeSetpoint` | Single-charge target, C, returned bounds; not necessarily the normal operating target |
| `/chargeDuration` | Configured charge duration, returned unit `mins` and bounds |
| `/dhwType` | Raw DHW type enum and allowed values |
| `/currentSetpoint` | Current reported target, C; distinct from the temperature-level presets and measured water temperature. Detailed relationship to the active level remains unverified |
| `/tdMode` | Raw thermal-disinfection mode; not a full hygiene configuration/assessment |
| `/reduceTempOnAlarm` | Configuration enum and allowed values; detailed behavior not independently verified |

### Heat source

| Resource | Interpretation / observed structure |
| --- | --- |
| `/heatSources` | `refEnum`; advertises additional resource families, some rejected individually |
| `/heatSources/additionalHeater/operationMode` | Auxiliary-heater operating-mode enum and allowed values. A mode value is **not** evidence that the heater is running or consuming electricity |
| `/heatSources/standbyMode` | Raw standby enum and allowed values |

Many payloads advertise `writeable: 1`. This neither authorizes a write nor establishes safe control semantics. The tool and this research remain read-only.

## Explicit failures / restrictions

These are per-observation outcomes, not permanently cached hardware capabilities.

### Cloud 403; no usable gateway payload

- Heating: `/heatCurve`, `/roomTempOffset`, `/currentSetpoint`, `/operationSetpoints`.
- DHW: `/switchProgram/A`, `/switchPrograms`, `/thermalDisinfect/weekday`, `/ecoStop`, `/highStop`, `/lowStop`, `/tdsetPoint`, `/tdmaxDuration`, `/tdwarmKeepingTime`, `/circulationPump`.
- Heat source: `/heatSources/additionalHeater` (the parent collection), `/heatSources/currentSupplySetpoint`, `/heatSources/circulationHeatingSetpointDelta`, `/heatSources/alternatingMode`, `/heatSources/eHeater`, `/heatSources/pumpCirculationSpeed`, `/heatSources/smartGridMode`, `/heatSources/dhw`.

**Collection and child permissions differ:** `/heatSources/additionalHeater` was forbidden while its documented `/operationMode` child was readable. Therefore the forbidden `/heatCurve` parent does not establish that every hypothetical child is forbidden. No source-backed individual curve-parameter paths were established in this research; none were guessed or probed. Do not conclude that the curve is universally unavailable or attempt to circumvent the rejection.

### Cloud 200; gateway 404

- Heating: `/switchPrograms/B`, `/temperatureLevels/high`, `/setpointOptimization`, `/actualSupplyTemperature`.
- DHW: `/manualsetpoint`, `/safetyTemperature`, `/thermalDisinfect/state`, `/thermalDisinfect/time`.
- `/heatSources/currentEmergencyMode` and `/system/sensors/temperatures/supply_t1_setpoint`.

Note the source catalogue's singular DHW `switchProgram/A` failed; the gateway's advertised plural `switchPrograms` collection also failed. Do not claim a readable DHW schedule from the heating schedule result.

Proposed implementation: [read-only settings command plan](settings-command-plan.md). It is planning only and does not authorize implementation or further live reads.

## Practical use today

These verified, query-free paths can already be read with strict diagnostic `get` and Core `ReadBulkAsync`:

```sh
homecom circuits --device '<gateway-id>' --json
# Substitute the actual circuit IDs returned above.
homecom get /heatingCircuits/hc1/maxFlowTemp --device '<gateway-id>' --json
homecom get /heatingCircuits/hc1/manualRoomSetpoint --device '<gateway-id>' --json
homecom get /heatingCircuits/hc1/temperatureLevels/comfort2 --device '<gateway-id>' --json
homecom get /heatingCircuits/hc1/switchPrograms/A --device '<gateway-id>' --json
homecom get /dhwCircuits/dhw1/temperatureLevels/eco --device '<gateway-id>' --json
homecom get /heatSources/additionalHeater/operationMode --device '<gateway-id>' --json
```

This research did **not** add a `settings` command or expand the built-in `status`/`resources --probe` catalogue. A future configuration snapshot should explicitly enumerate supported settings, discover circuit IDs, keep per-resource outcomes and raw metadata, avoid personal program names by default, and distinguish presets/limits from live targets and measured temperatures.

An agent can use these readable settings alongside dated energy, outdoor/supply/return temperatures and the user's comfort observations. It still cannot fully audit heating-curve parameters, backup-heater thresholds/power limits or DHW schedules from the evidence collected. Efficiency recommendations require longer comparisons under comparable weather/comfort conditions; no safety/hygiene changes are recommended by this research.

## Pinned sources

- [`homecom_alt/const.py@f52129ff593c389db176b85fb3bafe5edc097aca`](https://github.com/serbanb11/homecom_alt/blob/f52129ff593c389db176b85fb3bafe5edc097aca/homecom_alt/const.py): heating/DHW targets, temperature levels, control/heating type, auxiliary-heater mode and thermal-disinfection candidate paths.
- [`homecom_alt/k40.py` at the same revision](https://github.com/serbanb11/homecom_alt/blob/f52129ff593c389db176b85fb3bafe5edc097aca/homecom_alt/k40.py): ConnectKey circuit handling; not a guarantee of availability on every installation.
- [`bosch-homecom-hass/homecom-api-endpoints.md@fd07192d08141169b2b12a9bd179a41f51233092`](https://github.com/serbanb11/bosch-homecom-hass/blob/fd07192d08141169b2b12a9bd179a41f51233092/homecom-api-endpoints.md#k30k40-connectkey-heat-pump--devicetype-k30--k40): documented candidate paths, including schedules/summer-winter settings; corroborated or rejected by the installation observations above.
- Direct circuit/heat-source `refEnum.references` from this read-only session: source for `heatCurve`, `maxFlowTemp`, `roomTempOffset`, current targets and the final bounded heat-source checks. Raw installation responses were not committed.
