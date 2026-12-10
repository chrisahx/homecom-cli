# HomeCom

Unofficial **read-only** Bosch HomeCom Easy .NET 10 SDK and standalone CLI. Not affiliated with Bosch. A user-authorized read-only survey has verified a subset of resources, including daily energy history; see [the verified inventory](docs/readable-resources.md) and [the contract](docs/api-contract.md). OAuth rotation and broader platform behavior still need verification.

Implemented: PKCE browser login, encrypted one-account state, refresh coordination, local auth status/logout, gateway discovery/details, diagnostic resource reads. Circuit/status and dated energy CLI commands are not implemented yet; the [live survey](docs/readable-resources.md) now establishes working recordings endpoints for follow-up implementation. Physical controls are a separate milestone. [Implementation status](docs/implementation-status.md).

Proposed next commands and delivery sequence: [read commands and energy plan](docs/read-commands-plan.md). These additions are planned, not implemented.

## Build and test

```sh
dotnet tool restore
dotnet build HomeComCLI.slnx
dotnet test HomeComCLI.slnx
python3 -B -m unittest discover -s tests -p 'test_*.py' -v
bash scripts/smoke-core.sh
bash scripts/smoke-pack.sh
```

Run from source with `dotnet run --project src/HomeCom.Cli -- <arguments>`. The routine test suite uses synthetic fixtures, real temporary SQLite databases, and a loopback fake token endpoint for two-process refresh tests; no Bosch calls. After explicitly authorizing real read-only requests, opt into live smoke with `HOMECOM_LIVE_SMOKE=1`, `HOMECOM_ACCESS_TOKEN` and `HOMECOM_LIVE_GATEWAY_ID` injected through your secret manager, then run `dotnet test --filter Category=Live`. Never put their values in command arguments. This lists gateways and reads `/system/info`; it does not refresh, write or save responses.

## CLI

```text
homecom --version
homecom auth login
homecom auth login --start --json
homecom auth login --complete --json
homecom auth status --json
homecom auth logout --json
homecom devices list --json
homecom devices get <gateway-id> --json
homecom get /system/info --device <gateway-id> --json
```

Interactive login prints an authorization URL to open locally or on another machine. In browser developer tools, enable **Preserve log** under Network, sign in with SingleKey ID, and copy the failed custom-scheme redirect. Paste it into the hidden prompt. No browser automation, custom URI registration, localhost redirect or Bosch password is required by this CLI. Fresh PKCE compatibility still needs verification.

For agents/headless operation, explicitly start and complete the flow. `--start --json` returns `data.authorizationUrl` and `data.expiresAt`, and saves an encrypted pending session. Supply the returned redirect as a single **stdin line** to `--complete --json` using a secure input pipe. Never put it in arguments, shell history, logs, fixtures or agent memory. Avoid terminal-echoing tools. A new start invalidates the previous session. Any completion attempt consumes the local session before exchange; after an ambiguous error, start again, never replay the code. JSON/noninteractive mode never prompts or launches a browser.

Gateway-scoped reads require explicit IDs; there is no default gateway. Resource suffixes must begin with `/`, omit `/resource`, and contain no URL, traversal, percent escapes, query or fragment. `get` only sends GET; there is no method override.

### Agent output contract

`--json` emits exactly one document on stdout for success, help/version and failures. No ANSI, spinners or prompts. Success: `{"data":...,"meta":{"observedAt":"..."}}`. `observedAt` is a local observation time, **not** a device measurement timestamp. Raw payload fields/units/source timestamps remain unchanged. Errors: `{"error":{"code":"...","message":"...","httpStatus":429,"retryAfterSeconds":120}}` (optional fields omitted).

Exit codes: **0** success, **1** API/local/unexpected failure or cancellation, **2** invalid arguments, **3** authentication/permission failure. Exit 4 is reserved for a future ambiguous physical action; no physical actions currently exist. Cancellation during refresh leaves a durable login-required marker, because rotation may already have occurred. Error messages intentionally omit upstream bodies, secret-bearing URLs and exception stacks. No background polling.

## Authentication storage and security

- Default data directory: platform `LocalApplicationData/homecom`. Override with `HOMECOM_DATA_DIR` for deployment/test isolation. Use a private, non-linked directory.
- EF Core migrations run under a bounded cross-process lock. SQLite itself is **not encrypted**. Sensitive token and pending-login payloads use AES-256-GCM, fresh nonces and versioned, separate purpose binding. No measurement/history database.
- Default key: Latchkey 0.1.0 native OS store, service `com.github.chrisahx.homecom-cli`, key `token-encryption-v1`. Windows Credential Manager, macOS Keychain, Linux Secret Service (`libsecret-1`, unlocked keyring, D-Bus session) are supported by the package. Native stores have not been round-trip tested on all platforms here. No plaintext/file-key fallback.
- Headless: explicitly provision **`HOMECOM_ENCRYPTION_KEY`**, base64 encoding exactly 32 random bytes, through a secret manager. Keep the same key across invocations; never place it beside the DB or in source control. Losing the key requires login again. Log out before switching providers.
- Stateless: **`HOMECOM_ACCESS_TOKEN`** bypasses stored credentials, is never saved and never refreshed. Replace it yourself when rejected/expired. `auth login` refuses while it is set. `auth logout` still clears local state, not the environment variable.
- Refresh shortly before expiry, compare rejected access tokens under lock, persist refresh-pending **before sending**, then atomically save the rotated set. Any uncertain outcome requires login, not replaying a potentially single-use refresh token.
- Logout removes local credentials/pending login and the app-owned native key; it does not claim remote revocation or remove an externally managed key. The native key is shared by this user's data directories: logging out of one native-key directory invalidates other such directories. Use external isolated keys for independent deployments.
- Unix directory/file modes are restricted to owner access; Windows ACLs are restricted to the current user. Avoid linked ancestors and untrusted state paths. Encryption at rest cannot protect against malware/processes running as the same user. Use full-disk encryption too.

## Independently usable SDK

`HomeCom.Core` has no CLI, filesystem, EF, SQLite, Spectre or key-store dependency. Construct it without DI:

```csharp
using HomeCom.Core;

using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromSeconds(60)
};
IHomeComTokenProvider provider = /* your host's encrypted store and renewal coordinator */;
var client = new HomeComClient(http, provider);
var gateways = await client.ListGatewaysAsync(cancellationToken);
var resource = await client.ReadResourceAsync(gatewayId, "/system/info", cancellationToken);
```

`HomeComAuthClient` creates secret-bearing `PendingAuthorization` sessions and exchanges/refreshes tokens without persisting them. Your host implements `GetAccessTokenAsync` and `RenewAccessTokenAsync(rejectedAccessToken, ...)`, owns secure storage, locks and crash-safe rotation, and must not log token/session properties. Their `ToString()` methods are redacted; JSON serialization is **not** a safe logging mechanism. Token grants do not retry. Use a backend for Blazor WebAssembly: never send long-lived refresh tokens to browser code or assume Bosch supports browser CORS. [Contract and broad scope warning](docs/api-contract.md).

## Standalone installation and releases

The CLI is **not** a .NET global tool. Six native-RID CI jobs build self-contained, single-file archives (SQLite native libraries extract into .NET's private bundle cache; no trimming/AOT): Linux glibc x64/arm64, macOS x64/arm64, Windows x64/arm64. No .NET installation is needed; ordinary OS native prerequisites still apply. Alpine/musl is not supported. Artifacts are unsigned/not notarized; review trust and OS warnings before running.

After the first approved stable release, install on Linux/macOS:

```sh
curl -fsSL https://raw.githubusercontent.com/chrisahx/homecom-cli/main/install.sh -o install-homecom.sh
# Inspect install-homecom.sh before executing it.
bash install-homecom.sh
# Or: bash install-homecom.sh --version vX.Y.Z --install-dir "$HOME/.local/bin"
```

Latest stable CLI is the default; prereleases require a pinned version. The installer verifies `SHA256SUMS`, rejects unsafe archive members, stages/smoke-tests the executable, then atomically switches `~/.local/bin/homecom` to a private `.homecom-bundles` directory. Failed updates preserve the previous executable and never alter authentication. No sudo/profile modification. Old bundles remain for running processes; remove unused ones manually. Windows users initially download, verify and extract the ZIP. Checksums detect corruption, **not a compromised publisher**. You can manually download and inspect archives, notices and checksum manifests before installing.

Release tracks: `vX.Y.Z` for CLI archives; `core-vX.Y.Z` for the independent NuGet package, never GitHub latest. Publishing jobs require the protected `github-release` environment (configure required reviewers in repository settings). Branch/PR CI only builds/tests. No tags, releases or publication were created during implementation; NuGet.org publishing is intentionally absent pending ownership/trusted-publishing authorization.

Infrastructure adapted from Monta; MIT notices retained in `THIRD-PARTY-NOTICES` and release bundles.
