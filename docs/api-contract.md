# Unofficial Bosch HomeCom Easy contract

## Verification level

**Initial implementation was source-verified and installation-unverified.** A subsequent user-authorized read-only survey on 10 December 2026 confirmed a subset of live resources, including circuit discovery and daily/monthly/yearly EMON recordings through bulk. See [the verified inventory](readable-resources.md) for precise evidence and limitations. No physical writes were performed. Existing test fixtures remain synthetic; they are not captured installation responses. Fresh-login protocol details and refresh-rotation behavior still require separate verification.

Protocol reference pinned to [`serbanb11/homecom_alt@f52129ff593c389db176b85fb3bafe5edc097aca`](https://github.com/serbanb11/homecom_alt/tree/f52129ff593c389db176b85fb3bafe5edc097aca):

- `homecom_alt/const.py`: OAuth endpoints, app client ID, custom redirect, branding, scope string, gateway URL and 30-path bulk cap.
- `homecom_alt/base.py`: form token grants, bearer requests, GET resource construction, refresh serialization and single-use refresh-token comments, nested bulk status parsing.
- Research baseline: [`../bosch-cloud-api-dotnet.md`](../bosch-cloud-api-dotnet.md).

Only protocol facts were consulted; Python implementation code is not vendored.

## Implemented vertical slice

| Operation | Method/endpoint |
| --- | --- |
| Authorization | Browser `https://singlekey-id.com/auth/connect/authorize` |
| Code exchange / refresh | Form POST `https://singlekey-id.com/auth/connect/token` |
| Gateways | GET `https://pointt-api.bosch-thermotechnology.com/pointt-api/api/v1/gateways/` |
| Gateway details | GET same base + `gateways/{escapedId}` |
| Diagnostic read | GET same base + `gateways/{escapedId}/resource{validatedSuffix}` |
| Bulk read / energy / snapshots | Read-only POST same base + `bulk`, explicit gateway and at most 30 resource paths per sequential batch |

OAuth uses app client `762162C0-FA2D-4540-AE66-6489F189FADC`, redirect `com.bosch.tt.dashtt.pointt://app/login`, `S256`, `style_id=tt_bsch`, `prompt=login`, no secret. Each session has a random matching verifier/challenge, state and nonce; sessions expire locally after 10 minutes (a conservative local policy, not provider expiry). Redirects must match the configured scheme/host/path with no credentials, port or fragment; repeated query fields, missing code/state, wrong state and OAuth errors are rejected before exchange.

The full researched mobile scope set is used:

```
openid email profile offline_access pointt.gateway.claiming pointt.gateway.removal pointt.gateway.list pointt.gateway.users pointt.gateway.resource.dashapp pointt.castt.flow.token-exchange bacon hcc.tariff.read
```

This scope set is broad and includes claiming/removal permissions even though this application implements no writes. A reduced scope set and fresh PKCE acceptance have **not** been verified. No passwords are collected. No ID-token claims are exposed; access tokens remain opaque.

A usable token response requires a nonempty `access_token`, positive numeric `expires_in`, and Bearer `token_type`. Access expiry is calculated from local receipt time plus `expires_in`; no refresh expiry is invented. Optional refresh token/scope are preserved. A refresh response without a new refresh token loses refresh capability rather than reusing a potentially consumed old one. This conservative policy needs confirmation during the live slice.

Discovery and resource responses remain owned `JsonElement` values, including unknown fields, timestamps and units. We intentionally defer detailed DTOs until actual envelopes are captured. HTTP 403/404 are errors, never zero readings. Read retries share a two-retry budget; eligible 401 reads renew/replay once, 403 never renews. Retry-After delays over the remaining 3-second wait budget are returned to callers. Token requests never retry. HttpClient's finite timeout bounds each network attempt; CLI uses 60 seconds and disables redirects. Other hosts should also disable automatic redirects and configure a finite timeout. Upstream bodies, request URLs and transport exception details are never propagated in API exceptions. Request IDs are currently omitted rather than echoing arbitrary response headers.

## Read commands and energy

Core exposes `ReadBulkAsync`, `DiscoverCircuitsAsync`, `ReadStatusAsync`, `ReadInfoAsync`, `ProbeResourcesAsync` and `ReadEnergyAsync` independently of CLI/storage. `EnergyPeriod.Create` validates selectors/calendar options before requests. Bulk results preserve requested order, nested statuses and owned payloads. Missing, duplicate, unexpected, malformed and null entries do not become success. Outer batch failures stop later requests and retain earlier results with explicit uncompleted outcomes. Nested failures do not cause per-resource retry storms. Circuit references must be direct children of the requested family, never URLs; discovery is bounded to 16 circuits, invocation reads to 128 resources.

`get` and public `ReadBulkAsync` retain strict query-free resource validation. Only energy/probe internals construct validated, encoded recordings intervals. Energy JSON includes all source series, including hourly readings retained after daily fallback, and separately selected summaries. Sum only populated numeric buckets. `resourcesComplete` describes transport/resource results, not coverage. `raw` preserves each bucket, `rawSampleCount` its original count; ordinal labels are deliberately not offset-bearing timestamps. Month/year use native daily/monthly buckets, not fabricated daily data. See [the design](read-commands-plan.md) for the read-only semantics and [JSON examples](read-output.md).

## Separately authorized live acceptance gate

Before claiming installation acceptance of the new commands:

1. Explicitly authorize a read-only live session and use the user's browser participation.
2. Verify a fresh PKCE pair with the mobile client/custom redirect (never use the wiki's fixed challenge with a fresh verifier).
3. Inspect token fields, access expiry and refresh rotation without recording credential values.
4. Discover a gateway and perform one explicit resource read.
5. Compare new yesterday/today/month commands with HomeCom Easy, and verify broader domain/period combinations not covered by the original survey. Investigate timezone, rollover and retention without claiming DST ordering from robustness fixtures. Capture only sanitized evidence. Circuit IDs are discovered, never assumed.

Never commit codes, redirects, tokens, personal details, real gateway IDs or public-flow session values. Do not copy secret-bearing information into agent memory. The login URL is transient too. No physical controls, generic HTTP methods, inferred COP or compressor statistics are exposed.
