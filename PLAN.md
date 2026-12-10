# HomeCom .NET SDK and CLI implementation plan

Status: proposed for review; no implementation or live heat-pump requests authorized by this plan.

## 1. Goals and defaults

- `HomeCom.Core`: a small, independently usable NuGet package containing all Bosch OAuth and cloud API protocol logic.
- `HomeCom.Cli`: a Spectre.Console / Spectre.Console.Cli application named `homecom`, designed primarily for agents, with readable human output too.
- CLI-owned authentication persistence using EF Core, SQLite, and encrypted token columns.
- Follow the **current implementation** of `../monta-cli` for project layout, standalone builds, installation, and separate CLI/Core releases. Its older `PLAN.md` describes .NET-tool distribution; that is no longer its delivery model.
- Retain the existing .NET 10 target. Use two production projects and one xUnit test project.
- Start with one account, explicit gateway selection, and read-only access. Add physical controls in a separately approved follow-up after the installation's resources and write semantics are verified.
- Favor direct code over frameworks: no mediator, repositories, unit-of-work wrapper, generated SDK, plugin system, or interface for every class.

## 2. Establish the Bosch contract first

Use `bosch-cloud-api-dotnet.md` as the research baseline, not a verified API contract. Record protocol decisions and sanitized response examples in `docs/api-contract.md` and test fixtures.

Before implementing detailed models:

1. Pin the referenced `homecom_alt` protocol sources to a commit and verify current constants/request handling.
2. Verify a fresh PKCE verifier/challenge works with the documented mobile-app client ID and custom redirect URI.
3. With the user's participation, perform browser login and inspect token fields, expiry, refresh rotation, gateway discovery, and one resource read.
4. Discover heating/DHW circuit IDs rather than assuming `hc1` or `dhw1`.
5. Capture sanitized gateway, individual resource, bulk success/partial-failure, and optional energy-history responses. Never retain tokens, authorization codes, personal details, or actual gateway identifiers in fixtures.

Important constraints:

- This is an unofficial HomeCom Easy cloud API. App credentials, scopes, endpoints, and response shapes can change.
- `K30RF_v1` identifies the connection module, not a fixed set of heating-system capabilities.
- The documented redirect is `com.bosch.tt.dashtt.pointt://app/login`, not a localhost callback. Do not invent a redirect registration or scrape SingleKey ID passwords.
- The documented app client uses no client secret. Do not ask for or persist a Bosch password.
- Begin with the researched scope set, clearly identifying its breadth; do not claim a reduced scope set works until tested.
- Missing/unsupported resources are not zero measurements. Working time and start counts are not necessarily compressor metrics. Consumption alone does not establish COP.

**Gate:** do not expand endpoint coverage before the login/discovery/read vertical slice is proven. Fixture-based work can proceed without credentials, but must be labeled unverified against the real installation.

## 3. Minimal project structure

```text
src/
  HomeCom.Core/
    HomeComClient.cs
    HomeComAuthClient.cs
    IHomeComTokenProvider.cs
    HomeComApiException.cs
    Models/                    # Only useful public records and response envelopes
  HomeCom.Cli/
    Program.cs                 # Small entry point
    CliApplication.cs          # Spectre registration and composition root
    Commands/                  # Thin commands grouped by auth/read/energy
    Auth/                      # Host token provider, encryption, key access
    Storage/                   # EF DbContext, local state lock, migrations
    Output/                    # Human/JSON results and exit codes
    Properties/PublishProfiles/Standalone.pubxml
 tests/
  HomeCom.Tests/
    Core/
    Cli/
    Fixtures/
  test_install_script.py
  test_release.py
.github/workflows/
  ci.yml
  build-standalone.yml
  release-cli.yml
  release-core.yml
scripts/
  release.py
  smoke-core.sh
  smoke-pack.sh
  smoke-no-dotnet.sh
install.sh
global.json
dotnet-tools.json
docs/api-contract.md
```

Create files only when needed. A small internal HTTP helper is appropriate if it removes real duplication; do not build a generic transport framework. Adapt Monta's reusable infrastructure and tests, retaining applicable license notices, rather than importing charger-specific concepts.

## 4. Core package boundary

### Public clients

`HomeComAuthClient` owns the OAuth protocol:

- Create a pending authorization session with fresh PKCE verifier, state, nonce, and authorization URL.
- Validate the returned redirect scheme/host/path and matching state; reject OAuth error redirects, missing fields, expired sessions, and mismatched state before token exchange.
- Exchange the code using `FormUrlEncodedContent` and the original verifier.
- Refresh tokens with the documented form-encoded request.
- Return token data and actual expiry information without storing anything. Do not invent a refresh-token expiry if none is supplied.
- Treat access tokens as opaque. Do not infer identity or permissions from an unvalidated ID token; add proper OIDC validation only if the package starts exposing identity claims.

`HomeComClient` owns Bosch cloud requests:

- List gateways and get gateway details.
- Read a resource by gateway ID and validated resource path.
- Read bulk resources, splitting requests into at most 30 resource paths per batch.
- Discover circuits using the resource endpoints.
- Add bounded energy-history methods once the actual response/pagination contract is confirmed.

Use injected `HttpClient`, `System.Text.Json`, async methods, and `CancellationToken` throughout. Both clients must be constructible without a DI container. Set bearer headers on individual requests, not shared default headers.

A small `IHomeComTokenProvider` is the host boundary for obtaining a valid access token and requesting renewal after rejection. Core owns the HTTP/OAuth mechanics; the host owns storage and renewal coordination. An external application must not need CLI services to use Core.

### Models and resources

- Use small typed gateway/token/bulk-result envelopes where the contract is known.
- Preserve resource payloads as owned `JsonElement` values initially; do not create a DTO for every candidate path.
- Expose per-resource server status, gateway status, raw payload, and failure category. Bulk HTTP success must not hide individual failures.
- Preserve source timestamps and units where supplied. Any local timestamp must be labeled as observation time, not device measurement time.
- Keep status resource selection and interpretation in Core so other apps can reuse it; CLI commands only select targets and render results.
- Avoid a giant capability catalog. Read discovered circuit IDs and use a small documented status resource set. Defer persistent unsupported-resource caching until repeated use justifies it.

### HTTP behavior and safety

- Escape gateway IDs. Require resource-relative paths; reject absolute URLs, traversal, fragments, and authority changes. Energy query parameters/cursors must be encoded separately.
- Check bulk `serverStatus`, then `gatewayResponse.status`, before using payload.
- On 401, coordinate one refresh and replay an eligible read only once. Never refresh-loop on 403 or repeatedly rejected tokens.
- Use small bounded retry logic for transient **read** failures, including the read-only bulk POST. Honor `Retry-After` within an overall bounded wait; expose longer delays to callers instead of sleeping indefinitely.
- Do not automatically retry authorization-code exchange or refresh: both can consume single-use credentials.
- Return a safe exception carrying HTTP status, failure category, retry guidance, and request ID where available. Do not echo arbitrary upstream bodies or secret-bearing URLs.
- Do not add a general resilience framework or background polling in v1.

### NuGet usability

Core must have no EF Core, SQLite, Spectre, Latchkey, filesystem, or CLI configuration dependency. A Blazor Server/backend app can supply its own token provider and persistence. Blazor WebAssembly should call a backend; do not ship long-lived refresh tokens to browser code or assume Bosch permits browser CORS access.

Add package metadata, MIT license, repository URL, README, and an isolated package-consumer smoke test. Keep public API examples short and demonstrate host-owned token storage.

## 5. CLI authentication and encrypted state

Adapt Monta's `LocalAuth`, `TokenCipher`, `TokenKeys`, `LocalStore`, and private-file approach, replacing Monta token semantics with verified Bosch semantics.

### Storage

Use a per-user application data directory, with `HOMECOM_DATA_DIR` available for isolated tests/agent deployments. Store only:

- One encrypted token record, encryption-provider metadata, and refresh-pending state.
- One short-lived encrypted pending login session only when using split login.

No local measurement/history database, stored Bosch password, default device inference, or plaintext secret columns. Access the EF Core DbContext directly. Commit migrations and apply them under the state lock; do not mix `EnsureCreated` with migrations.

SQLite is **not** itself encrypted by EF Core. Encrypt sensitive payloads using AES-GCM with fresh nonces and versioned purpose binding. Keep the 256-bit encryption key outside the database:

- Default: OS credential store using Monta's Latchkey approach, subject to verifying platform/package support.
- Headless option: explicitly provision `HOMECOM_ENCRYPTION_KEY` through the deployment's secret manager/environment.
- Stateless option: `HOMECOM_ACCESS_TOKEN`, never persisted or refreshed by the CLI.

Never silently fall back to plaintext or store an unprotected key beside the database. Restrict state-directory/database/lock permissions. Explain that encryption at rest does not protect against a compromised process running as the same user.

### Browser login

- Interactive `auth login`: open/print the authorization URL, then accept the redirect using hidden input. Explain the developer-tools workaround from the research.
- For a headless machine, allow opening the URL in another machine's browser; no browser automation or custom URI registration is required initially.
- Split mode: `auth login --start --json` returns an authorization URL and expiry, storing the pending session encrypted. `auth login --complete --json` reads the redirect from stdin without a prompt or echo.
- A new start invalidates the previous pending session. Expire sessions and remove them after successful completion or definitive exchange failure; ambiguous exchange outcomes require starting again, not replaying the code.
- Redirect URLs and authorization codes must never be command-line arguments, logs, fixtures, or agent memory files. The authorization URL contains public flow parameters but should still be treated as transient login information.
- JSON/noninteractive mode must not unexpectedly launch a browser or prompt. Require explicit start/complete mode there.

### Refresh lifecycle

- Refresh shortly before access expiry using an injected `TimeProvider` for tests.
- Serialize login completion, refresh, logout, and migrations with a bounded cross-process state lock. Reload credentials after acquiring the lock.
- Compare a rejected access token with the currently saved token before renewing: another process may already have rotated it.
- Persist refresh-pending state **before** sending a refresh request. Save the complete rotated token set atomically before releasing the lock.
- After a crash, timeout, lost response, or failed persistence that leaves rotation uncertain, require login rather than replaying a potentially consumed refresh token. Only relax this for provider rejection cases proven not to consume it.
- `auth status` is local and never prints tokens. `auth logout` clears local credentials/pending login and the app-owned native key; it does not claim remote revocation or remove an externally managed key.

## 6. Commands and agent contract

Proposed read-only v1 surface:

```text
homecom --version
homecom auth login
homecom auth login --start --json
homecom auth login --complete --json          # Redirect supplied through stdin
homecom auth status --json
homecom auth logout --json
homecom devices list --json
homecom devices get <gateway-id> --json
homecom circuits --device <gateway-id> --json
homecom get <resource-path> --device <gateway-id> --json
homecom status --device <gateway-id> --json
homecom energy --device <gateway-id> --json   # Once verified; bounded history options
```

- Require `--device` on gateway-scoped commands, even when only one gateway exists. Do not silently select a target.
- `get` is diagnostic but strictly read-only; no generic request-method override or raw write command.
- Status uses bulk reads for a small resource set and discovers circuits rather than hardcoding circuit IDs. It reports partial availability explicitly.
- Energy preserves returned categories, units, timestamps, cursors, and API order. Bound page count, expose continuation/truncation, and detect repeated cursors. Do not aggregate unrelated energy quantities or compute COP.

Use one documented JSON envelope: `data` plus useful metadata on success; `error` on failure. Resource collections include explicit per-resource outcomes and a completeness indicator. A partial bulk read remains inspectable; command success must not falsely imply complete readings. If every requested resource fails, return a command failure while retaining the per-resource details.

JSON mode emits exactly one JSON document on stdout, including argument/auth/API errors. No ANSI, banners, spinners, or prompts. Any diagnostics go to stderr and remain secret-safe. Spectre tables are for human output only; escape untrusted markup.

Keep stable exit codes close to Monta: `0` success, `1` API/local/unexpected failure, `2` invalid arguments, `3` authentication/permission failure. Document cancellation behavior. Reserve `4` for ambiguous physical-action outcomes if controls are introduced later.

Document the contract and concise agent usage in README/docs. Never put credentials in an agent instruction file.

## 7. Physical control is a separate milestone

Do not infer safe writes from the existence of candidate GET paths. A later control milestone can add explicit commands for verified heating modes, room targets, or DHW operations, but only after agreeing the required operations with the user.

Each operation must:

- Live in Core with verified method/body semantics, supported values, range, units, and target circuit.
- Require explicit gateway/circuit selection and confirmation; agents/noninteractive mode must pass `--yes`.
- Never automatically retry a write, including after 401 or transport failure.
- Distinguish accepted request from confirmed device state; perform a bounded follow-up read where meaningful.
- Report `outcome_unknown` when a request may have been applied but its response was lost, without encouraging blind replay.
- Avoid emergency mode, installer parameters, anti-legionella settings, schedules, and other safety-sensitive controls unless separately investigated and explicitly requested.

No live writes during automated tests or routine release verification.

## 8. Small, effective tests

One xUnit project, a fake `HttpMessageHandler`, representative sanitized fixtures, and temporary real SQLite databases. No mocking framework or EF InMemory substitute.

Focus tests on boundaries:

- **OAuth:** fresh PKCE/state, encoded authorization URL, redirect validation, state mismatch, OAuth errors, form bodies, expiry handling, and no secret leakage.
- **API:** gateway/resource URL construction, bearer headers, path rejection, raw payload lifetime, batch splitting, nested status handling, unknown/missing fields, bounded history pagination.
- **Recovery:** one 401 refresh/read replay, bounded read retries, cancellation, and no automatic code-exchange/refresh replay.
- **Storage:** migrations, encrypted round-trip, absence of token plaintext in stored data, wrong-key/tamper rejection, atomic rotation, pending-refresh recovery, and pending-login expiry/cleanup.
- **Concurrency:** two CLI processes sharing a temporary state directory must cause only one refresh for the same expired token; test through a controlled fake token endpoint.
- **CLI:** representative argument parsing, explicit device requirements, JSON success/partial/failure output, exit codes, noninteractive login behavior, stateless mode, and redaction.
- **Packaging:** external consumer restores only `HomeCom.Core`; standalone executable works outside the checkout without a .NET installation.

Keep installer/release tests adapted from Monta's Python tests. Add one opt-in read-only live smoke test using an injected token and gateway ID. Routine CI uses no live credentials.

After C# implementation, follow `.agents/skills/codehealth/SKILL.md`: format changed C# with pinned CSharpier, review eligible behavioral production code with CodeHealth, fix actionable findings, and rerun tests. Do not metric-refactor wiring, generated migrations, or test cases.

## 9. Match Monta's release and installation workflows

### Standalone CLI

- CLI is non-packable, executable name `homecom`; it is **not** distributed as a NuGet global tool.
- Adapt Monta's `Standalone.pubxml`: self-contained, single-file, bundled native-library extraction for SQLite, no trimming, no Native AOT.
- Build six RIDs on matching runners: `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, `win-x64`, `win-arm64`.
- Archive as `homecom-v<version>-<rid>.tar.gz` on Linux/macOS and `.zip` on Windows, with license/notices and `SHA256SUMS`.
- Linux initially means glibc, not Alpine/musl. Document ordinary OS/native key-store requirements, extraction behavior, and unsigned/not-notarized trust warnings.

### Separate release tracks

- `vX.Y.Z`: build/test and publish standalone CLI assets. Only stable CLI releases become GitHub `latest`; prereleases require a pinned installer version.
- `core-vX.Y.Z`: pack only `HomeCom.Core`, test an isolated consumer, attach `.nupkg` and checksums to a Core GitHub Release with `latest=false`.
- Match Monta's protected `github-release` environment and narrowly scoped release permissions. Branch/PR CI must never publish.
- Like Monta, generating/attaching the NuGet package is distinct from publishing to NuGet.org. Add a separately authorized/protected NuGet publishing step only after ownership and trusted publishing are configured.
- Derive component versions from their respective tags; CLI and Core versions can advance independently.

### Installer

Adapt Monta's Bash installer and tests with **all** names, repository URLs, bundle paths, and environment variables changed to HomeCom. The inspected Monta installer has a default repository URL inconsistent with its README; use this repository's actual remote (`chrisahx/homecom-cli`), not a blind string copy.

- Latest stable CLI by default; `--version vX.Y.Z` and `--install-dir PATH` supported.
- Install to `~/.local/bin/homecom`, backed by private `.homecom-bundles` version directories.
- Validate checksums and safe archive members, smoke-test the staged executable, and atomically switch the command.
- Failed installs/updates preserve the previous executable and never alter authentication. No sudo or shell-profile modification.
- Windows users download/extract a ZIP initially.

Planned README command, usable after the first stable CLI release:

```sh
curl -fsSL https://raw.githubusercontent.com/chrisahx/homecom-cli/main/install.sh -o install-homecom.sh && bash install-homecom.sh
```

Explain that checksums detect corruption, not a compromised publisher. Provide download-and-inspect instructions too.

### CI and release smoke checks

Adapt Monta's four workflows and release scripts rather than creating a different release system:

- Cross-platform tests, pinned SDK/tool restore, CSharpier checks, release/installer tests, isolated Core package consumption.
- Six native-RID standalone builds and extracted-archive checks: version, help, local `auth status --json` exercising SQLite, and safe invalid/read-only command handling.
- Installer tests with actual artifacts on Linux/macOS, including checksum failure, unsafe members, version pins, and failed-update preservation.
- No-.NET Linux container smoke test. Tests use isolated data directories and make no Bosch calls.

No release tags, GitHub releases, or NuGet publication occur without explicit authorization.

## 10. Delivery sequence and acceptance gates

1. **Foundation and contract:** configure SDK/tools, test project, Core package metadata, CLI dependencies, fixtures, and contract notes. Both projects build; uncertainty is documented.
2. **Login + first read:** implement Core OAuth/gateway/resource reads and CLI encrypted persistence, auth commands, devices, and `get`. Prove fresh PKCE and first read with the user's account. Verify a separate app consumes Core without CLI dependencies.
3. **Useful read-only operation:** add circuit discovery, bulk status, partial-resource reporting, JSON/exit-code contract, and verified bounded energy history. Fake-server tests cover retries and refresh races.
4. **Distribution:** adapt standalone profiles, release/installer scripts, workflows, package-consumer tests, and README/security/agent docs. All six archives pass their native smoke checks; Linux no-runtime check passes.
5. **Release readiness:** run tests/formatting/CodeHealth, review sanitized fixtures and secret boundaries, perform an opt-in real read-only smoke check, and obtain explicit version/publication approval.
6. **Optional control follow-up:** agree supported physical operations, validate their real contracts, implement safety/unknown-outcome handling, and perform only explicitly authorized manual checks.

## Deferred intentionally

Multiple accounts, implicit/default gateway selection, local telemetry storage, continuous polling, dashboards, scheduling, Home Assistant integration, browser callback registration, password scraping, arbitrary API writes, exhaustive resource DTOs, generic caching/resilience frameworks, Native AOT, and extra target frameworks.

## Proposed decisions for approval

- Command/package names: `homecom` and `HomeCom.Core`.
- Read-only v1; controls require a separate agreed milestone.
- One account and explicit gateway selection.
- Encrypted SQLite state with OS key-store default and explicit headless alternatives.
- Same standalone CLI/Core release split and installer behavior as Monta; NuGet.org publication remains separately gated.
