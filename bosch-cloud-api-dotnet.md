# Bosch K30RF cloud API: .NET integration research

Researched: 10 December 2026. Target: K30RF_v1 already registered in HomeCom Easy.

## Recommended approach

Use HTTPS from .NET directly against the HomeCom Easy PointT cloud backend. The community Python project `homecom_alt` supports `k30` and `k40` through its `HomeComK40` implementation; use its source as a protocol reference rather than a runtime dependency [1].

This is an unofficial app API, without a public stability guarantee. This research inspected documentation and client source; it did not authenticate to, or test, your heat pump. Available resources depend on the heat pump model, controller, firmware, and installed circuits. `K30RF_v1` identifies the connection module, not all capabilities of the heating system.

Bosch's published open local API does not cover K30. Its official Partner Web API does list K30, but requires partner onboarding and HomeCom Pro access and has fees. Bosch currently announces an end-user Open Web API for early 2027 with K40 RF as a requirement [5,6].

## 1. Authentication

The existing client uses SingleKey ID OAuth2 authorization-code flow with PKCE [2,3].

| Setting | Value |
| --- | --- |
| Authorization endpoint | `https://singlekey-id.com/auth/connect/authorize` |
| Token endpoint | `https://singlekey-id.com/auth/connect/token` |
| App client ID | `762162C0-FA2D-4540-AE66-6489F189FADC` |
| Redirect URI | `com.bosch.tt.dashtt.pointt://app/login` |
| Response type | `code` |
| PKCE method | `S256` |
| Bosch branding | `style_id=tt_bsch` |

These are the existing mobile app's parameters, not a separately registered developer application. The inspected client sends no client secret. Bosch may change or restrict this flow.

The scope string currently used by the community client is:

```text
openid email profile offline_access pointt.gateway.claiming pointt.gateway.removal pointt.gateway.list pointt.gateway.users pointt.gateway.resource.dashapp pointt.castt.flow.token-exchange bacon hcc.tariff.read
```

This reproduces the app's broad scope set; it is not evidence that every scope is necessary for reading K30 data. A smaller read-only scope set has not been verified here.

### Login sequence

1. Generate a PKCE verifier and its SHA-256 base64url challenge, plus random `state` and `nonce`.
2. Open the authorization endpoint in the user's browser with the settings above, the scope string, `code_challenge`, `state`, `nonce`, and `prompt=login`. URL-encode parameters.
3. Sign in using the same SingleKey ID as HomeCom Easy.
4. Capture the redirect URI containing `?code=...&state=...`; verify its state matches the pending login.
5. Exchange the code using the original verifier. Codes are short-lived and single-use.
6. Persist the returned access and refresh tokens securely.

For a first CLI prototype, have the user copy the redirect URL from browser developer tools and paste it into a local prompt. The community guide describes this workaround [3]. The redirect is a mobile custom scheme; an ordinary localhost HTTP callback is not the documented redirect for this client.

**PKCE compatibility:** the community wiki provides a fixed challenge, and the Python implementation contains its matching fixed verifier. Do not mix that authorization URL with a newly generated verifier. A new .NET client should generate its own matching pair; acceptance of a fresh pair with this app client must be verified during the first login. If reproducing the wiki flow for diagnosis, use the matching verifier from the source [2].

Example verifier generation using built-in .NET APIs:

```csharp
using System.Security.Cryptography;
using System.Text;

static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes)
    .TrimEnd('=').Replace('+', '-').Replace('/', '_');

string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
string state = Base64Url(RandomNumberGenerator.GetBytes(32));
string nonce = Base64Url(RandomNumberGenerator.GetBytes(32));
```

### Exchange and refresh requests

Send `application/x-www-form-urlencoded`, not JSON:

```http
POST https://singlekey-id.com/auth/connect/token
Content-Type: application/x-www-form-urlencoded

grant_type=authorization_code&client_id=762162C0-FA2D-4540-AE66-6489F189FADC&redirect_uri=<URL-encoded redirect URI>&code=<code>&code_verifier=<original verifier>
```

For renewal:

```http
POST https://singlekey-id.com/auth/connect/token
Content-Type: application/x-www-form-urlencoded

grant_type=refresh_token&client_id=762162C0-FA2D-4540-AE66-6489F189FADC&refresh_token=<refresh token>
```

Use the returned `access_token` for API calls. Save a newly returned `refresh_token` atomically: the client source explicitly treats refresh tokens as single-use and serializes refreshes [4]. Multiple CLI processes therefore need a shared token-store lock, not just an in-process semaphore. Refresh before expiry; after a rejected token, refresh once and retry the read once. If refresh fails permanently, require browser login again.

In C#, construct both bodies with `FormUrlEncodedContent`. Keep tokens out of command arguments, logs, source control, and agent skill files. Use an OS credential store or another encrypted secret store.

## 2. Cloud request format

Source: constants and request construction in the working community client [2,4].

```text
Origin:      https://pointt-api.bosch-thermotechnology.com
API base:    /pointt-api/api/v1
Discovery:   GET {origin}{base}/gateways/
Gateway:     GET {origin}{base}/gateways/{gatewayId}
Data:        GET {origin}{base}/gateways/{gatewayId}/resource{path}
```

Add `Authorization: Bearer <access_token>`. Discover the gateway ID from the account listing; the example client uses the returned `deviceId` and `deviceType` fields [1]. Do not assume a label serial number is the required ID.

Example complete data URL:

```text
https://pointt-api.bosch-thermotechnology.com/pointt-api/api/v1/gateways/{gatewayId}/resource/system/sensors/temperatures/outdoor_t1
```

Minimal C# read example, assuming a valid access token and discovered gateway ID:

```csharp
using System.Net.Http.Headers;
using System.Text.Json;

using var http = new HttpClient
{
    BaseAddress = new Uri(
        "https://pointt-api.bosch-thermotechnology.com/pointt-api/api/v1/"),
    Timeout = TimeSpan.FromSeconds(60)
};
http.DefaultRequestHeaders.Authorization =
    new AuthenticationHeaderValue("Bearer", accessToken);

async Task<JsonElement> GetJsonAsync(string relativePath)
{
    using var response = await http.GetAsync(relativePath);
    response.EnsureSuccessStatusCode();
    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    return doc.RootElement.Clone();
}

var gateways = await GetJsonAsync("gateways/");
var outdoor = await GetJsonAsync(
    $"gateways/{Uri.EscapeDataString(gatewayId)}/resource" +
    "/system/sensors/temperatures/outdoor_t1");
Console.WriteLine(outdoor.GetRawText());
```

This is an integration sketch, not a tested complete CLI. Start with `JsonElement`: resource payloads vary. Preserve raw payloads during discovery and inspect fields such as `value`, `unitOfMeasure`, and any range/allowed-value metadata rather than assuming a single universal DTO.

## 3. Data endpoints to probe

All paths below are **resource suffixes**: prepend the full gateway URL ending in `/resource`. Use `GET`. Replace `{hc}` and `{dhw}` with discovered circuit IDs such as `hc1` and `dhw1`; IDs and supported fields can differ. These are candidates, not promises that your installation exposes every resource [2,7,8].

### Discovery and identity

| Data | Resource suffix |
| --- | --- |
| Heating circuits | `/heatingCircuits` |
| Hot water circuits | `/dhwCircuits` |
| Heat sources | `/heatSources/info` |
| System information | `/system/info` |
| Appliance model | `/system/appliance/model` |
| Appliance firmware | `/system/appliance/versionFirmware` |
| Gateway firmware | `/gateway/versionFirmware` |
| Gateway hardware | `/gateway/versionHardware` |
| Gateway serial | `/gateway/serialId` |

### Temperatures and heating settings

| Data | Resource suffix |
| --- | --- |
| Outdoor temperature | `/system/sensors/temperatures/outdoor_t1` |
| Supply temperature | `/heatSources/actualSupplyTemperature` |
| Return temperature | `/heatSources/returnTemperature` |
| Room temperature | `/heatingCircuits/{hc}/roomtemperature` |
| Alternative actual temperature | `/heatingCircuits/{hc}/actualTemp` |
| Current room target | `/heatingCircuits/{hc}/currentRoomSetpoint` |
| Manual room target | `/heatingCircuits/{hc}/manualRoomSetpoint` |
| Operating mode | `/heatingCircuits/{hc}/operationMode` |
| Summer/winter state | `/heatingCircuits/{hc}/currentSuWiMode` |
| Active schedule | `/heatingCircuits/{hc}/activeSwitchProgram` |
| Temperature presets | `/heatingCircuits/{hc}/temperatureLevels` |

A room sensor may be absent. A room target is also distinct from the water supply target, especially with weather-compensated heating.

### Domestic hot water

| Data | Resource suffix |
| --- | --- |
| Measured temperature | `/dhwCircuits/{dhw}/actualTemp` |
| Mode | `/dhwCircuits/{dhw}/operationMode` |
| Current level | `/dhwCircuits/{dhw}/currentTemperatureLevel` |
| Presets | `/dhwCircuits/{dhw}/temperatureLevels` |
| Charge state | `/dhwCircuits/{dhw}/charge` |
| Charge time remaining | `/dhwCircuits/{dhw}/chargeRemainingTime` |
| Single-charge target | `/dhwCircuits/{dhw}/singleChargeSetpoint` |

### Operating state and faults

| Data | Resource suffix |
| --- | --- |
| Heat demand | `/heatSources/actualHeatDemand` |
| Modulation | `/heatSources/actualModulation` |
| Heating status | `/heatSources/chStatus` |
| Emergency mode | `/heatSources/currentEmergencyMode` |
| System pressure | `/heatSources/systemPressure` |
| Working time | `/heatSources/workingTime/totalSystem` |
| Start count | `/heatSources/hs1/numberOfStarts` |
| Active fault | `/heatSources/hs1/activefailure` |
| Fault list | `/heatSources/hs1/failurelist` |
| Notifications | `/notifications` |

Do not label working time or start counts as compressor-specific until the returned metadata and pump behavior establish that interpretation.

### Energy and history

| Data | Resource suffix |
| --- | --- |
| Total energy consumption | `/heatSources/emon/totalConsumption` |
| Heating consumption | `/heatSources/emon/chConsumption` |
| Hot water consumption | `/heatSources/emon/dhwConsumption` |
| Cooling consumption | `/heatSources/emon/coolingConsumption` |
| History entry count | `/energy/historyEntries` |
| Indexed history | `/energy/history?entry={index}` |
| Hourly history | `/energy/historyHourly` |

The K30/K40 client implements these history requests, but treats them as optional [8]. It uses the entry count minus one for the latest indexed entry. For hourly history it follows `value[0].next` using `?next={cursor}` and gathers `entries` from items under `value`. Preserve timestamps, units, and category fields as returned. Consumption is not necessarily delivered heat; COP requires compatible electrical-input and thermal-output measurements over the same period.

## 4. Bulk reads

The client batches resource reads with [2,4]:

```http
POST https://pointt-api.bosch-thermotechnology.com/pointt-api/api/v1/bulk
Authorization: Bearer <access_token>
Content-Type: application/json

[
  {
    "gatewayId": "<discovered gateway ID>",
    "resourcePaths": [
      "/system/sensors/temperatures/outdoor_t1",
      "/heatSources/actualSupplyTemperature",
      "/dhwCircuits/dhw1/actualTemp"
    ]
  }
]
```

**Omit `/resource` inside bulk `resourcePaths`.** The current client caps a batch at 30 resources; treat that as a conservative implementation limit, not a documented Bosch quota.

Inspect each returned resource's `serverStatus`, then `gatewayResponse.status`, and only then consume `gatewayResponse.payload`. HTTP success for the batch does not mean all resources succeeded. Keep unsupported, forbidden, and temporarily unavailable resources distinct from a legitimate zero reading.

## 5. Suggested .NET CLI implementation

- `auth login`: browser sign-in, state verification, token exchange and secure persistence.
- `devices --json`: account gateway discovery.
- `get <resource-path> --json`: a diagnostic read command.
- `status --json`: a small bulk read of supported resources.
- `energy --json`: optional history retrieval with bounded pagination.

Separate authentication/token storage from `BoschCloudClient` and from CLI formatting. Make timestamps, units, missing values, and per-resource errors explicit in JSON consumed by an agent.

Start with a small discovery/read set. Cache confirmed unsupported paths for a bounded time. On 401, attempt one synchronized refresh; on 403/404, report resource/account restrictions; on 429, honor `Retry-After`; on timeouts and transient gateway/server errors, use bounded retries with backoff. No public polling quota was established by this research: a starting interval such as 60 seconds is an implementation choice, not a Bosch guarantee. Avoid overlapping polls and retain the last successful observation with its timestamp.

Keep the initial implementation read-only. Add writes later after discovering supported modes and ranges; the existing client generally sends `PUT` with a JSON `value` field, but each operation needs validation [4].

## Sources

Sources below were inspected on the research date. GitHub `main` links can change; pin a commit when implementing.

1. [homecom_alt README and example](https://github.com/serbanb11/homecom_alt) — device support and discovery usage.
2. [Protocol constants](https://github.com/serbanb11/homecom_alt/blob/main/homecom_alt/const.py) — OAuth parameters, URLs, resource paths, and batch size.
3. [Authentication walkthrough](https://github.com/serbanb11/bosch-homecom-hass/wiki/Authentication) — browser redirect workaround.
4. [Base client](https://github.com/serbanb11/homecom_alt/blob/main/homecom_alt/base.py) — request headers, token refresh, resource URLs, and bulk parsing.
5. [Bosch official interface overview](https://www.bosch-homecomfort.com/global/en/interfaces/) — partner and open API requirements.
6. [HomeCom Home Assistant integration](https://github.com/serbanb11/bosch-homecom-hass) — K30 cloud support and local API limitations.
7. [Community endpoint reference, K30/K40 section](https://github.com/serbanb11/bosch-homecom-hass/blob/main/homecom-api-endpoints.md) — additional resource candidates.
8. [K30/K40 client implementation](https://github.com/serbanb11/homecom_alt/blob/main/homecom_alt/k40.py) — actual resource usage and energy pagination.
