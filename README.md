# HomeCom

Unofficial **read-only** Bosch HomeCom Easy .NET 10 SDK and standalone CLI. Not affiliated with Bosch. A user-authorized read-only survey has verified a subset of resources, including daily energy history; see [the verified inventory](docs/readable-resources.md) and [the contract](docs/api-contract.md). OAuth rotation and broader platform behavior still need verification.

Implemented: PKCE browser login, encrypted one-account state, refresh coordination, gateway discovery/details, diagnostic reads, circuit discovery, current status/info, bounded resource probes, dated energy history and partial read-only configuration snapshots. Physical controls are out of scope. [Implementation status](docs/implementation-status.md) and [read-command design](docs/read-commands-plan.md). New command acceptance against the installation remains separately authorized.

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

Use `homecom --help` to discover commands, `homecom auth --help` or `homecom devices --help` to explore a group, and `homecom <command> --help` for arguments, options, examples and safety notes. Start with `homecom devices list`, then use a returned gateway ID in place of `<gateway-id>` below; gateway-scoped reads never select a default device. All cloud operations are read-only; authentication commands manage local credentials.

`--json` is available on every command, including help and version, before or after command options (but before `--`). For example, `homecom energy --help --json` returns help text in `data.text` within the normal JSON envelope, without prompting or contacting Bosch.

```text
homecom --help
homecom energy --help
homecom --version
homecom auth login
homecom auth login --start --json
homecom auth login --complete --json
homecom auth status --json
homecom auth logout --json
homecom devices list --json
homecom devices get <gateway-id> --json
homecom get /system/info --device <gateway-id> --json
homecom energy --date yesterday --timezone Europe/Stockholm --device <gateway-id> --json
homecom energy --date 2026-12-09 --resolution auto --device <gateway-id> --json
homecom energy --month 2026-12 --device <gateway-id> --json
homecom energy --year 2026 --device <gateway-id> --json
homecom energy --lifetime --device <gateway-id> --json
homecom circuits --device <gateway-id> --json
homecom status --device <gateway-id> --json
homecom info --device <gateway-id> --json
homecom settings --device <gateway-id> --json
homecom settings --section heating --device <gateway-id>
homecom settings --include-schedules --details --device <gateway-id>
homecom resources --device <gateway-id> --json
homecom resources --probe --device <gateway-id> --json
```

Energy requires exactly one period selector. Relative dates require an IANA `--timezone` or `HOMECOM_TIME_ZONE` (option wins); absolute calendars need neither. The zone is your selected calendar basis, **not verified gateway timezone**. Default domain is `all`; use `--domain total|heating|hot-water|all`. For dates only, `--resolution auto|hourly|daily` selects native hourly readings or a whole-day bucket from the containing month. Auto tries a bounded daily fallback for missing older hourly data, never permission/rate failures. `--details` adds human bucket tables without changing requests or JSON.

Missing `c=0` buckets are not zero, even when raw `y=1`. Values are observed subtotals, not guaranteed complete totals. Recorded input includes compressor + electric heater only when usable coverage matches; it is not an independently metered whole-installation total. Produced heat stays separate. Lifetime values are counters with unknown reset history. No COP, UTC bucket instants, retention guarantee or telemetry storage is inferred.

`resources` is an offline source-labelled catalogue, **not current availability**; `--probe` explicitly reads a bounded catalogue, discovered circuits and a literal current UTC-month recording sample. `info` can contain installation identifiers; handle its output accordingly. Current room setpoints are targets, not measured room temperatures.

`settings` requires `--device`; `--section all|heating|hot-water|heat-source` defaults to `all`. It discovers circuits and advertised presets, reports targets/presets/limits/modes separately, and does not request names, identity info or restricted installer endpoints. **Partial readable configuration; heating curve/installer settings may be unavailable.** Historical survey notices are not current HTTP failures or proof of permanent incapability. Settings are non-atomic observations, not a complete installer export, advice or control permission. Provider bounds may depend on other settings; `writeable` is metadata only.\n\nSchedules are excluded by default. `--include-schedules` reads only the advertised selected heating program (also possible in manual mode), never every inactive program or program names. It is rejected for hot-water/heat-source sections. `--details` only adds human constraints and already-requested switch points; it never fetches a schedule. JSON always contains the full requested result, including owned raw payloads: schedule output can reveal household routines, and arbitrary provider fields are **not comprehensively anonymized**. Sanitize before sharing; do not save raw output to logs or agent memory by default. Invoke `energy` and `status` separately for human-reviewed analysis; no tuning, hygiene/safety assessment or physical changes are performed. [Settings output and limits](docs/read-output.md#settings).\n\nInteractive login prints an authorization URL to open locally or on another machine. In browser developer tools, enable **Preserve log** under Network, sign in with SingleKey ID, and copy the failed custom-scheme redirect. Paste it into the hidden prompt. No browser automation, custom URI registration, localhost redirect or Bosch password is required by this CLI. Fresh PKCE compatibility still needs verification.

For agents/headless operation, explicitly start and complete the flow. `--start --json` returns `data.authorizationUrl` and `data.expiresAt`, and saves an encrypted pending session. Supply the returned redirect as a single **stdin line** to `--complete --json` using a secure input pipe. Never put it in arguments, shell history, logs, fixtures or agent memory. Avoid terminal-echoing tools. A new start invalidates the previous session. Any completion attempt consumes the local session before exchange; after an ambiguous error, start again, never replay the code. JSON/noninteractive mode never prompts or launches a browser.

Gateway-scoped reads require explicit IDs; there is no default gateway. Resource suffixes must begin with `/`, omit `/resource`, and contain no URL, traversal, percent escapes, query or fragment. `get` only sends GET; there is no method override.

### Agent output contract

`--json` emits exactly one document on stdout for success, help/version and failures. No ANSI, spinners or prompts. Success: `{"data":...,"meta":{"observedAt":"..."}}`. `observedAt` is a local observation time, **not** a device measurement timestamp. Raw payload fields/units/source timestamps remain unchanged. Errors: `{"error":{"code":"...","message":"...","httpStatus":429,"retryAfterSeconds":120}}` (optional fields omitted).

Aggregate reads retain per-resource outcomes in `data` and resource completeness in `meta`, separately from measurement coverage. A failed aggregate may include **both** `error` and retained `data`/`meta` in one document. **0** means some usable requested data (or a valid empty circuit list), not full measurement coverage; partial availability is explicit. All-empty energy is a failure.

Exit codes: **0** success, **1** API/local/unexpected failure or cancellation, **2** invalid arguments, **3** authentication/permission failure. Exit 4 is reserved for a future ambiguous physical action; no physical actions currently exist. Cancellation during refresh leaves a durable login-required marker, because rotation may already have occurred. Error messages intentionally omit upstream bodies, secret-bearing URLs and exception stacks. No background polling.

## Authentication storage and security

- Default data directory: platform `LocalApplicationData/homecom`. Override with `HOMECOM_DATA_DIR` for deployment/test isolation. Use a private, non-linked directory.
- EF Core migrations run under a bounded cross-process lock. SQLite itself is **not encrypted**. Sensitive token and pending-login payloads use AES-256-GCM, fresh nonces and versioned, separate purpose binding. No measurement/history database. The provider migration preserves ciphertext and refresh markers; **do not open a migrated database with older CLI binaries**.
- New logins prefer the native OS store (Latchkey 0.1.0, service `com.github.chrisahx.homecom-cli`, key `token-encryption-v1`). Windows Credential Manager, macOS Keychain and Linux Secret Service (`libsecret-1`, unlocked keyring, D-Bus session) are supported by the package. Native stores have not been round-trip tested on all platforms here.
- Headless hosts without a usable native store automatically use a random private file key: Linux `${XDG_CONFIG_HOME:-$HOME/.config}/homecom/keys/<store-id>.key` (only absolute `XDG_CONFIG_HOME` is honored); macOS `~/Library/Application Support/homecom-keys`; Windows Local AppData `homecom-keys`. The store ID is SHA-256 of the normalized absolute database path (case-normalized on Windows). There is no key-directory override; the database directory must not contain the key directory. Linked state/key paths, hard-linked files and unsafe key permissions are rejected. Keys are created with owner-only Unix modes (`0700` directories, `0600` files) or current-user-only Windows ACLs; existing keys are never permission-repaired or replaced.
- For a new unbound login, an external override wins, then an existing valid file key is reused **before** probing the native vault. Invalid or inaccessible orphan keys fail explicitly rather than being overwritten or bypassed. Saved credentials and live pending logins remain bound to their original provider/location.
- On Unix, ordinary user/root-owned configuration ancestors may be group-writable when enclosed by a verified user-owned `0700` directory with trusted ancestry (for example a private home). Exposed writable ancestry is rejected; dedicated key directories and key files still require exact private permissions. HomeCom never chmods ordinary configuration parents or repairs existing keys.
- If first login reports `local_state_error`, its allowlisted reason identifies state preparation, lock acquisition/timeout, metadata inspection, unsafe key path, key read/creation or directory flush. Check the indicated storage/access issue; do not delete credentials, run blanket chmod commands or log out merely to diagnose a first-login error. `lock_timeout` means another command held the state lock; other deterministic validation failures are not retried as contention. Errors omit paths, key IDs and raw exceptions.
- **File keys have a weaker security model:** user permissions, not an OS vault, protect the key. Obtaining both the SQLite database and key permits decryption. Login warns before browser handoff; `--start --json` includes `data.warnings` with code `file_key_storage`. Status optionally reports `keyProvider` (`native`, `external`, `file`), including pending-only state; completion and reads do not repeat the warning.
- Advanced override: explicitly provision **`HOMECOM_ENCRYPTION_KEY`**, base64 encoding exactly 32 random bytes, through a secret manager. It takes precedence only for new logins without saved credentials or a live pending session; empty/invalid overrides fail. Keep the original value across invocations; never put it beside the DB or in source control. Existing native/external/file logins keep their recorded provider, even if another key becomes available. **Log out and log in again to change providers.** Missing, locked or wrong recorded keys never trigger fallback or replacement.
- Back up and restore **both artifacts**: database and its original key (or native/external secret). A backup containing both loses protection against database-only disclosure. Moving the DB or changing the config root is not automatic migration: restore the original locations, or log out there and log in again at the new location. A lost key requires logout/login; unlock a locked vault or restore the original key first if recovery is possible. File-location bindings are non-secret hashes, not database-supplied paths.
- Stateless: **`HOMECOM_ACCESS_TOKEN`** bypasses stored credentials, is never saved and never refreshed. Replace it yourself when rejected/expired. `auth login` refuses while it is set. `auth logout` still clears local state, not the environment variable.
- Refresh shortly before expiry, compare rejected access tokens under lock, persist refresh-pending **before sending**, then atomically save the rotated set. Any uncertain outcome requires login, not replaying a potentially single-use refresh token.
- Logout transactionally removes credentials/pending login and records cleanup intent before deleting associated CLI-managed keys. If cleanup fails, local credentials are already removed; restore the original configuration/unlock the vault and retry logout. New saved logins are blocked until cleanup succeeds. Missing keys count as cleaned up. External keys are never deleted; file keys belong only to their own store. **The native key is shared across this user's data directories:** deleting an associated native key can sign other native-backed stores out. Logout does not probe unrelated native keys, promise secure erasure or revoke remote tokens.
- An interrupted first login may leave an unbound orphan file: a valid 32-byte private file is reused on the file-selection branch; partial/invalid files cause an error, never truncation. Logout only deletes recorded keys, not unbound orphans. Before manually removing an orphan, stop CLI processes, confirm that no credential, pending login or cleanup intent references it, and identify only the `<store-id>.key` for the original normalized DB path in the original config root. Do not remove another store's key. Keep a protected backup if uncertain.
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
var period = EnergyPeriod.Create(date: "yesterday", timezone: "Europe/Stockholm");
EnergyResult energy = await client.ReadEnergyAsync(gatewayId, period, cancellationToken: cancellationToken);
CircuitDiscoveryResult circuits = await client.DiscoverCircuitsAsync(gatewayId, cancellationToken);
HomeComStatus status = await client.ReadStatusAsync(gatewayId, cancellationToken);
HomeComSettings settings = await client.ReadSettingsAsync(gatewayId, new SettingsReadOptions("all"), cancellationToken);
ResourceSnapshot bulk = await client.ReadBulkAsync(gatewayId, ["/system/info"], cancellationToken);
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
