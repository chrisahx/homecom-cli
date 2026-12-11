# Resource reference

Use this when an aggregate result needs interpretation or a question calls for one specific documented resource. Paths are case-sensitive resource suffixes. Availability varies by installation and cloud permissions; historical survey success is not a live guarantee.

## Individual reads

```sh
homecom get /system/sensors/temperatures/outdoor_t1 --device '<gateway-id>' --json
homecom get /heatingCircuits/<discovered-heating-id>/maxFlowTemp --device '<gateway-id>' --json
homecom get /dhwCircuits/<discovered-dhw-id>/actualTemp --device '<gateway-id>' --json
```

Substitute actual discovered IDs, including removing angle brackets. `get` only sends GET. Its suffix must begin with `/` and contain nonempty ASCII alphanumeric/underscore/hyphen/dot segments. Do not pass full URLs, `/resource` prefixes, traversal, percent escapes, query strings, or fragments. There is no method override or CLI arbitrary bulk endpoint.

Use `energy` for dated recordings: their query-bearing paths require the dedicated read-only bulk transport, not `get`. Internal bulk POST requests read resources; they do not control the installation.

Provider payloads vary: inspect actual `type`, `value`/`values`, units and metadata. Do not assume every successful payload is a scalar or assign meaning to undocumented enum strings.

## Discovery and identifying information

| Path | Information / preferred command |
| --- | --- |
| `/heatingCircuits` | Reference collection of heating circuit paths; use `circuits`. |
| `/dhwCircuits` | Reference collection of domestic-hot-water circuit paths; use `circuits`. |
| `/system/info` | System/installation information; `info` includes this. May expose identifiers. |
| `/heatSources/info` | Heat-source information; `info` includes this. May expose identifiers. |

References advertise possibilities, not guaranteed permissions. Discover actual circuits rather than constructing conventional IDs. Do not recursively crawl all advertised references.

## Current system readings (`status`)

| Path | Interpretation |
| --- | --- |
| `/system/sensors/temperatures/outdoor_t1` | Outdoor temperature, C. |
| `/heatSources/actualSupplyTemperature` | Actual supply temperature, C. |
| `/heatSources/returnTemperature` | Return temperature, C. |
| `/heatSources/actualModulation` | Modulation, %; not instantaneous electrical power. |
| `/heatSources/actualHeatDemand` | Structured demand state (`arrayData` in survey); detailed semantics unverified. |
| `/heatSources/chStatus` | Heating status string. |
| `/heatSources/compressor/status` | Compressor status string. |
| `/heatSources/Source/eHeater/status` | Electric-heater status string; preserve capitalization. |
| `/heatSources/workingTime/totalSystem` | Total-system working time, seconds; not compressor-only runtime. |
| `/heatSources/hs1/numberOfStarts` | Structured `emonValue`; not a verified scalar compressor-start count. |

For each discovered heating circuit, `status` reads:

- `/heatingCircuits/{hc}/currentRoomSetpoint`: current room target, C; **not measured room temperature**.
- `/heatingCircuits/{hc}/operationMode`: heating mode.
- `/heatingCircuits/{hc}/currentSuWiMode`: summer/winter context; preserve raw enum if uncertain.

For each discovered DHW circuit, `status` reads:

- `/dhwCircuits/{dhw}/actualTemp`: measured hot-water temperature, C.
- `/dhwCircuits/{dhw}/operationMode`: DHW mode.
- `/dhwCircuits/{dhw}/currentTemperatureLevel`: selected temperature level.
- `/dhwCircuits/{dhw}/charge`: DHW charge state.

## Configuration (`settings`)

Prefer `settings --section ...` for normalized roles, schema checks, discovery, metadata and partial-outcome handling. Use `get` for one known query-free leaf only when appropriate.

### Heating: `/heatingCircuits/{hc}/...`

| Suffix | Role / information |
| --- | --- |
| `controlType`, `heatingType` | Configured mode/type enums; not a fully decoded control-algorithm specification. |
| `currentRoomSetpoint`, `manualRoomSetpoint` | Current/manual room targets, C. |
| `operationMode` | Configured operating mode. |
| `currentSuWiMode` | Current summer/winter operating context. |
| `suWiSwitchMode` | Summer/winter switching mode. |
| `suWiThreshold` | Summer/winter threshold, C. |
| `maxFlowTemp` | Maximum flow-temperature limit, C; not actual supply temperature. |
| `activeSwitchProgram` | Selected heating program ID. |
| `switchProgramMode` | Program mode. |
| `temperatureLevels` | Advertised preset references; `settings` follows validated children. |
| `temperatureLevels/{advertised-preset}` | Temperature presets, C; names such as `comfort2`/`eco` are installation observations, not universal IDs. |
| `switchPrograms` | Program reference collection, read only when schedules are included. |
| `switchPrograms/{selected-advertised-id}` | Selected program definition; switch points may include `setpoint`, `dayOfWeek`, `time`, plus raw raster/limits. |

### DHW: `/dhwCircuits/{dhw}/...`

| Suffix | Role / information |
| --- | --- |
| `operationMode`, `dhwType` | Configured mode/type enums. |
| `currentTemperatureLevel` | Level selector, distinct from preset values. |
| `currentSetpoint` | Current reported target, C; detailed relationship to active level unverified. |
| `singleChargeSetpoint` | Single-charge target, C; not necessarily the normal operating target. |
| `chargeDuration` | Configured duration, `mins`. |
| `temperatureLevels` | Advertised preset references. |
| `temperatureLevels/{advertised-preset}` | Presets, C. Survey examples: `eco`, `high`, `low`, `off`. Numeric off-level zero is not measured water temperature. |
| `tdMode` | Thermal-disinfection mode only; not a full hygiene configuration/assessment. |
| `reduceTempOnAlarm` | Configuration enum; detailed behavior unverified. |

### Heat source

- `/heatSources/additionalHeater/operationMode`: auxiliary-heater mode; not proof of running or energy use.
- `/heatSources/standbyMode`: standby context enum.

`settings` discovers presets instead of assuming preset IDs. It does not fetch personal circuit/program names, identity resources, restricted installer endpoints, or DHW schedule definitions. Its configuration plan is separate from the `resources`/`status` catalogue.

Bounds: at most 16 circuits, 128 distinct settings paths across phases, 8 deduplicated preset children per circuit, one selected heating definition per circuit and 256 switch points per program. Requests use sequential batches of up to 30. Limits can produce retained partial output; do not work around them by crawling.

## Energy resource families (`energy`)

| Family | Data |
| --- | --- |
| `/heatSources/emon/totalConsumption` | Lifetime-style total-domain kWh counters for `compressor`, `eheater`, `outputProduced`. |
| `/heatSources/emon/chConsumption` | Same counters, central heating. |
| `/heatSources/emon/dhwConsumption` | Same counters, domestic hot water. |
| `/recordings/heatSources/emon/{domain}/{metric}?interval={period}` | Dated history through dedicated bulk reads; use `energy`, never query-bearing `get`. |

CLI domains map to provider domains: `total` → `total`, `heating` → `ch`, `hot-water` → `dhw`. Metrics: `compressor`, `eheater`, `outputProduced`.

Provider interval `YYYY-MM-DD` selects hourly buckets (`P1H`); `YYYY-MM` selects daily buckets (`P1D`); `YYYY` selects monthly buckets (`P31D`). Preserve sample-rate strings literally; `P31D` does not imply each monthly bucket lasts exactly 31 days. Raw buckets are ordered `{c,y}` records. Use normalized `value`/`availability`, not unconditional sums of `y`.

Lifetime payloads are `emonValue` with `unit: kWh` and `values`. Dated payloads are `yRecording` with `unitOfMeasure`, `interval`, `sampleRate`, `recordingType`, and `recording`. Neither establishes whole-house metering, guaranteed retention, verified device timezone, or counter reset history.

## Availability caveats

`resources` supplies provenance/verification labels, not current success. `resources --probe` reads a bounded catalogue plus discovered status paths and a literal current **UTC-month** history sample. Its interval is not a statement of gateway timezone. Settings require separate reads.

Historical optional catalogue failures include `/heatSources/systemPressure`, `/system/appliance/model`, `/heatSources/emon/coolingConsumption`, and `/heatSources/emon/poolConsumption`. These are probe candidates, not values to assume available.

Additional historical restrictions (not requested by the normal settings snapshot):

- Heating `heatCurve` and `roomTempOffset` were cloud-forbidden. No verified individual heating-curve parameter paths were established; do not guess them.
- Heating `actualTemp` was forbidden; `roomtemperature` was not found. The readable room setpoint does not establish a measured room temperature.
- DHW schedules and several thermal-disinfection details were forbidden/not found. Readable heating programs and `tdMode` do not establish full DHW schedule/hygiene visibility.
- `/heatSources/additionalHeater` was forbidden while its `/operationMode` child was readable. Parent and child permissions differ.

A 403 is an access outcome, not proof the hardware lacks a feature; a 404 is not a zero measurement or a permanent capability guarantee. Report current per-resource evidence and do not bypass restrictions.
