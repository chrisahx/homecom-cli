# Headless authentication implementation verification

## v0.1.2 local-login correction (Linux x64)

Implemented the offline portion of `auth-login-v012-fix-plan.md`. The original `hermes-01` failure is **not yet verified or declared resolved**.

### Reproduction and correction

- Baseline `dotnet test -c Release`: **262 passed**, one opt-in live test skipped. Baseline package/installer/Core-consumer smoke and original no-.NET standalone smoke passed.
- Added a synthetic PKCE login fixture with fake unavailable native storage, lock/database creation, pending persistence, fresh service instances, completion, refresh and logout. Configuration modes `0700` and `0755` passed before the patch; explicitly setting `0775` on ordinary descendants behind a private user-owned `0700` home reproduced the private-key ancestor rejection. Explicit fixture chmod is needed because the process umask otherwise masks group write. Only disposable temporary directories were modified.
- The baseline published binary also failed the enhanced no-.NET private-home/`0775` fixture (exit 1). The corrected published binary passes it. This demonstrates a compatibility defect, not that the uninspected host has this configuration.
- Ancestors are checked root-to-leaf. Before a verified current-user-owned `0700` boundary, the original trusted-owner/non-writable policy (including root-owned sticky ancestors) remains. Behind that boundary ordinary user/root-owned descendants may have shared modes. Exposed writable ancestors and foreign ownership remain rejected; links are still rejected throughout. Dedicated app/key directories remain exactly `0700`, regular single-link keys exactly `0600`; handle validation and no-follow/nonblocking key opening remain unchanged. No existing key or ordinary parent is permission-repaired.
- Independent orphan regression: with an available fake vault, a valid unbound file key was previously bypassed and a partial orphan silently ignored. Both cases now select/check the existing file first without native probes or changing bytes. External overrides still win; recorded credentials/live pending sessions stay provider/location-bound.
- Direct opened-file metadata fixtures match known mode, current ownership, regular-file type and link count; directory metadata is also checked. No Linux x64 metadata ABI defect was reproduced, so ABI parsing was not replaced. Unsupported architectures or unavailable metadata symbols fail closed with the metadata reason rather than skipping validation.
- Narrow local storage errors retain `local_state_error`/exit 1 and existing human/JSON streams. All eight stage mappings have single-document JSON/human safety tests with synthetic secret-bearing exceptions; deterministic unsafe lock-file validation is no longer retried for 20 seconds. Only recognized sharing/EAGAIN contention is retried.

### Verification commands and results

- `dotnet test -c Release --filter 'Category!=Live'`: **275 passed**, no skips or build warnings. Includes existing provider/location bindings, migration/ciphertext, refresh marker, consume-before-exchange, concurrency and two-process refresh regressions, plus new ancestor/orphan/native-read-back/cancellation/metadata/error tests.
- `scripts/smoke-pack.sh`: passed (installer/package tests and standalone Core consumer).
- `dotnet publish src/HomeCom.Cli -c Release -p:PublishProfile=Standalone -o /tmp/homecom-fixed-publish`: passed, Linux x64.
- `scripts/smoke-no-dotnet.sh /tmp/homecom-fixed-publish/homecom "$(/tmp/homecom-fixed-publish/homecom --version)"`: passed in the network-disabled runtime-deps container without .NET. Separate invocations cover start, reopen and logout; the private-home/shared-descendant fixture passes without changing parent modes, and an exposed-ancestry negative fixture returns a safe `unsafe_key_path` error.
- Pinned CSharpier format/check on all ten changed/new C# files: passed. `git diff --check`: passed.
- CodeHealth reviewed the seven changed/new production C# files together after formatting: supported syntax/metrics, no syntax errors or duplicate groups. The installed 1.0.3 CLI requires file arguments before options (the skill's `--` syntax reported empty input). Reviewed findings are deliberately retained: cohesive exception-stage/command allowlists; existing aggregate-output logic outside this fix; adjacent security/ABI predicates and native-open flags; and lock retry/cancellation/error handling. Complexity warnings remain (6–18); aggregate/output methods also retain line-count/parameter warnings. No metric-only fragmentation was applied. Tests were formatted but excluded from CodeHealth.

### Remaining acceptance and platform limits

Linux arm64, macOS and Windows runtime coverage was unavailable locally; cross-publishing is not runtime verification. Wrong-owner fixture mutation, real native-vault testing, filesystem fault injection for every flush/metadata failure, and actual lock-timeout timing were not exercised. Existing security/compatibility tests stay in place, but this is not exhaustive platform certification.

No real credentials, live Bosch calls, host installation, releases or device operations were used. Host acceptance still requires an isolated data/config root on `hermes-01` first, followed by separate existing-store compatibility verification without deleting or relocating state. The user must handle browser authorization/redirect input themselves; live calls, real-vault testing and installation require separate approval. File keys retain the weaker permission-based security model described in README.

## macOS ARM64 CI follow-up

The first post-fix `macos-15` run supplied runtime evidence missing from local Linux verification: two concurrency tests failed while acquiring the state lock, and the private-key lifecycle test rejected the newly created file. Windows was cancelled by matrix fail-fast, not demonstrated to fail.

Two platform-specific corrections address these paths:

- Darwin's `EAGAIN`/`EWOULDBLOCK` is **35**, versus **11** on Linux (`xnu/bsd/sys/errno.h`). Lock retry classification now recognizes the platform-specific value in addition to Win32 sharing violations. Synthetic classification tests cover both platforms, non-contention errors and typed validation failures; a portable real contention/release test exercises the retry loop on each runner.
- On Apple ARM64, variadic arguments are passed on the stack. `openat` takes its creation mode as a variadic argument, so the former fixed four-argument P/Invoke incorrectly supplied `0600` in a register. A Darwin ARM64-only import now occupies the remaining argument registers so the mode reaches the first stack slot, following Apple's documented ARM64 ABI. Linux and Intel macOS retain the existing declaration. Exclusive/no-follow/nonblocking/close-on-exec flags and post-open metadata validation remain unchanged; permissions are not repaired after creation.
- The metadata fixture now runs on macOS too and creates its file through managed APIs, independently of native key creation. The portable key lifecycle test also verifies that an intentionally unsafe mode is rejected without repair. CI matrix fail-fast is disabled so Windows can finish independently of macOS.

Local Linux x64 baseline: **275 passed**. After this follow-up: `dotnet test -c Release --filter 'Category!=Live'` **287 passed**, no skips or build warnings; standalone publish and enhanced no-.NET smoke passed. Pinned CSharpier format/check on the four changed C# files and `git diff --check` passed. CodeHealth reviewed the two changed production files together: supported metrics, no syntax errors or duplication; the existing cohesive lock/security validation complexity warnings (6–9) are retained rather than metric-refactored. Tests and declarative workflow YAML are excluded from CodeHealth.

**The corrected macOS paths still require a new CI run.** This Linux environment cannot execute Apple ARM64 code; the supplied failing CI run is not evidence that the correction passes there. Windows likewise needs its uncancelled result. No live authentication or installed binaries were used.

## Original headless implementation verification (historical, Linux x64)

- Baseline: 228 non-live tests passed before implementation.
- Final: `dotnet test HomeComCLI.slnx -c Release --filter 'Category!=Live'`: **262 passed**, no skipped tests or build warnings.
- Repository-pinned CSharpier format/check on task-changed C# passed (respecting generated-file exclusions).
- `scripts/smoke-pack.sh` passed, including installer tests and standalone Core consumer verification.
- Published with the Standalone profile; `scripts/smoke-no-dotnet.sh` passed against that binary in the network-disabled runtime-deps container. The smoke now checks automatic file-backed start, pending-only provider status and logout/key removal without a .NET installation or native vault.
- `git diff --check` passed.

Coverage includes the old-schema ciphertext/provider migration and refresh marker, fake native read/write/deletion failures, override validation/precedence, recorded-provider reads, wrong/missing/corrupt state, provider mismatch, expired pending sessions, orphan reuse/rejection, concurrent starts, independent stores, two-process file-backed refresh without native access, retryable cleanup, config-root binding, Unix permissions, symlink/hard-link/FIFO/directory rejection, stateless bypass, and single-document JSON warnings/status without key paths. XDG-dependent tests are explicitly Linux-only; a separate private-file lifecycle test checks Windows ACLs when run there. Temporary test and packaging locations are canonicalized so macOS's linked `/var` alias is not used as a state path.

## CodeHealth review

Reviewed the nine behavioral auth/storage/command files together after formatting. Final syntax and all metric/duplication measurements are supported; no syntax diagnostics or duplicate groups remain. Extracted platform metadata parsing, file-key read/create/config-root responsibilities, pending-session expiry/verification/protection, and cleanup retry handling.

Retained these review warnings deliberately after the bounded refactoring loop:

- `LocalLogin.CompleteAsync`: 39 physical body lines, retaining the explicit consume-before-exchange and atomic-save ordering in one method.
- Existing `LocalAuth.RefreshAsync`: five parameters; its durable refresh protocol was intentionally preserved.
- Existing command mode validation: complexity 6, a short cohesive argument guard.
- Private path/file validation and native-open helpers: complexity 6–8, retaining adjacent platform flags and fail-closed ownership/type/access/alias checks rather than fragmenting security predicates to meet metrics.

Generated migrations/snapshot, EF mappings, composition wiring and test cases were excluded from CodeHealth, not from applicable builds/tests/format checks. These retained metric findings are not a claim of a clean CodeHealth score or proof of correctness.

## Still requires explicit execution/approval

- Windows/macOS runtime and real native-vault round trips were not run locally; platform tests remain for CI. Linux native behavior was tested with the narrow fake adapter, not a real unlocked vault.
- No live Bosch calls, Debian 13 browser login, device reads/writes, token/redirect logging, remote revocation or release were performed. The live acceptance sequence in `headless-auth-key-plan.md` still requires explicit approval.
