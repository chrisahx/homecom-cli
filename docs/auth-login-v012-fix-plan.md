# Plan: fix v0.1.2 local authentication failures

Status: proposed; planning only. No implementation, credential changes, live Bosch requests or release performed or authorized by this document.

## Goal and evidence

Make first login work on headless Linux hosts where Monta CLI already works, without requiring an encryption-key environment variable, manual key deletion or blanket permission changes. Preserve existing HomeCom native, external and file-backed credentials.

Reported on `hermes-01`: v0.1.2 prints `local_state_error` for `homecom auth login`. The state directory is owned by the user with mode `0700`; `homecom.db` and `state.lock` are `0600`. The configuration app/key directories exist with mode `0700`, and no HomeCom process was listed. The data-path ancestors include user-owned `0775` `.local` and `share` directories. This alone does not establish a cause: HomeCom's key ancestor validation operates on the configuration path, not those data ancestors. Configuration-root permissions, platform architecture, native-store behavior and the failing syscall/validation stage are not established.

The database and key directories existing are consistent with a failure after database initialization, but do not prove which login attempt created them. Do not prescribe chmod or credential reset as the fix.

## Comparison with ../monta-cli

| Concern | Monta | HomeCom | Consequence |
| --- | --- | --- | --- |
| Native key store | Latchkey 0.1.0; read/write/read verification; fallback for a new login | Same package and general pattern, separate service name | No evidence that upgrading or replacing Latchkey is needed |
| File-key permissions | Strict owner/type/mode checks on dedicated app/key directories and key; reject linked ancestors | Same dedicated checks, plus owner/write-mode checks on every ancestor | A layout accepted by Monta can be rejected by HomeCom |
| Unix metadata | Linux `statx`, explicit fixed layout; Darwin `lstat` | Handle-based `fstat`, architecture-specific offsets | Validate actual target behavior; do not assume either is the cause |
| State files | No corresponding regular-file metadata check in `PrivateFiles.Open` | Checks opened database/lock files through Unix metadata helper | Include lock/database opening in reproduction, not only file-key creation |
| Existing orphan key | Selects an existing file key before trying native storage | Tries native first; reuses orphan only if file fallback is selected | A valid orphan can be bypassed when native storage becomes available |
| File-key errors | Several targeted messages, with load errors converted to auth recovery guidance | Some validation/create failures propagate as generic `local_state_error` | Current output cannot distinguish permissions, metadata or filesystem failures |
| Existing identity/security | Canonicalizes database aliases; different app paths | Rejects linked state paths; records a key-location binding | Do not copy Monta's paths/canonicalization or change HomeCom's store IDs |

References:
- Monta: `src/Monta.Cli/Auth/TokenKeys.cs`, `Auth/FileTokenKey.cs`, `Storage/UnixKeySecurity.cs`, `Storage/PrivateFiles.cs`, `tests/Monta.Tests/Cli/HeadlessAuthTests.cs`.
- HomeCom: `src/HomeCom.Cli/Auth/TokenKeys.cs`, `Auth/FileTokenKeys.cs`, `Storage/PrivateKeyFile.cs`, `Storage/UnixFileMetadata.cs`, `Storage/PrivateFiles.cs`, `Output/CommandOutput.cs`.

## 1. Establish an offline regression before choosing the patch

- Run the existing non-live test suite and standalone smoke tests as a baseline. Preserve unrelated work and record pre-existing failures.
- Build a focused temporary-directory reproduction of first login with a fake unavailable native vault and synthetic HTTP responses. Exercise lock creation, database initialization, file-key selection, pending-login persistence and a second process/service instance.
- Vary configuration ancestors (`0700`, `0755`, `0775`), dedicated directories, missing versus existing configuration roots, and native read/write/read-back failures. Distinguish an enclosing private home from a genuinely exposed writable ancestor; do not chmod the developer's actual home/config paths.
- Run both the managed build and the published standalone binary. Exercise Linux x64 and arm64 on actual runners where available; report missing runtime coverage rather than inferring it from cross-publishing.
- Add direct metadata tests comparing handle-derived ownership, mode and link count with known filesystem fixtures. Inspect safe operation-stage/error-category information, never keys, tokens, redirects or raw exception dumps.
- Record which difference reproduces the reported symptom. If the host case still cannot be reproduced, retain that uncertainty and add safe diagnostics instead of claiming the login bug is fixed.

## 2. Make local failures actionable without exposing secrets

- Introduce narrowly scoped, typed storage failures for known stages: state preparation, lock acquisition/timeout, metadata inspection, unsafe key path, key creation/read and directory flush.
- Map these in `CommandOutput` to concise allowlisted reasons and recovery guidance, keeping `local_state_error` and exit code 1 for local I/O/security failures. Do not turn every I/O error into `authentication_required` or recommend logout for a first-login storage failure.
- Keep raw exceptions, absolute paths, key IDs, secret values, OAuth URLs and exception stacks out of human/JSON errors. Existing intentional login authorization output is unchanged.
- Separate lock contention from other failures where the lock API can reliably distinguish them; do not repeatedly retry a deterministic unsafe-file validation for 20 seconds.
- Test exactly one JSON document, unchanged stdout/stderr conventions and no secret-bearing strings in errors.

## 3. Apply the smallest reproduction-backed storage correction

### Directory validation

- Use Monta's separation between dedicated private key storage and ordinary user configuration ancestors as the compatibility reference.
- Keep exact current-user ownership and `0700` app/key directories, `0600` regular single-link key files, link rejection and exclusive creation. Never repair existing key permissions or chmod unrelated parents.
- If ancestor policy is the reproducer, explicitly define a safe reachability/trust policy: ordinary group-writable descendants behind a verified private user-owned home must not be rejected merely for their mode; genuinely attacker-writable reachable ancestry must remain rejected. Add positive and negative tests before changing `ValidateAncestors`/`IsTrustedAncestor`.
- Do not simply remove all ancestor checks or blindly copy Monta's path-based implementation. Retain HomeCom's handle-based key opening and no-follow/nonblocking protection.

### Unix metadata and filesystem operations

- If metadata parsing is implicated, adopt a documented, tested ABI. Monta's fixed-layout Linux `statx` is a reference; an fd-based `statx` approach should preserve validation of the opened object rather than introduce a path check/open race.
- Define behavior for unavailable libc symbols/kernel support and unsupported architectures. Fail with an actionable storage error rather than guessing layouts or skipping security validation.
- Preserve macOS and Windows behavior; do not change unrelated platform handling without evidence and tests.
- Investigate native-open flags and directory flush support only if the reproduction implicates them. Do not silently drop durability or validation to make login pass.

### Orphan selection parity

- Independently cover Monta's existing-file-first behavior: for a new unbound login, external override retains precedence, then a valid existing file key is reused before probing native storage; otherwise prefer native and fall back to a newly created file key.
- An invalid, linked, inaccessible or partial orphan is an explicit failure, never permission-repaired, overwritten or silently bypassed with another provider.
- Recorded credentials/live pending sessions remain pinned to their original provider and location. Cancellation must not trigger fallback. Preserve HomeCom's expired-pending-session behavior.
- Treat this as a separately tested parity correction, not proof of the reported failure's root cause.

## 4. Regression and compatibility coverage

Extend `tests/HomeCom.Tests/Cli/HeadlessAuthTests.cs`, `PrivateKeyFileTests.cs`, `StorageTests.cs` and command-output tests as appropriate:

- First file-backed login with a missing configuration root and with ordinary existing user-directory layouts; complete using synthetic PKCE responses, reopen status, refresh and logout.
- Native read failure, write failure, failed read-back, cancellation and existing recorded-native failure.
- Valid orphan reuse when native storage has become available; assert no native probe and unchanged bytes. Invalid orphan rejection under the same conditions.
- Trusted versus exposed writable ancestors, unsafe dedicated permissions, wrong ownership where the runner permits it, symlink/hard-link/FIFO/directory substitution and corrupt key length; no blocking or permission repair.
- Metadata fixtures on supported Unix architectures, including state-file validation, plus Windows ACL/macOS checks on their respective runners.
- Missing/wrong recorded key never creates a replacement; configuration-location binding, concurrent starts, independent stores and retryable logout cleanup still hold.
- Existing external/native/file-backed databases open without migration, key relocation, store-ID change or re-encryption. Preserve refresh-pending markers and consume-before-exchange ordering.
- Human/JSON errors identify the allowlisted failing stage without disclosing paths or secrets.

Do not change the Bosch OAuth flow, browser/hidden-input behavior, Core library, database schema, key filenames/location hashes, native service name or default storage locations. `homecom auth` remaining a command group is unrelated.

## 5. Verification and delivery gates

- Format changed C# with repository-pinned CSharpier; review eligible behavioral production files with CodeHealth per `.agents/skills/codehealth/SKILL.md`, and run the final formatting check. Tests still require formatting but are excluded from CodeHealth.
- Run the full non-live Release test suite, relevant installer/package tests and published standalone/no-.NET smoke tests. Include a realistic private-home/shared-mode-descendant fixture, not only pristine temporary directories.
- Update README recovery guidance and `docs/headless-auth-key-verification.md` with the actual reproduction, corrected behavior, commands/results and platform limitations. Explain the weaker file-key security model as before.
- For host acceptance, use an isolated data/config root on `hermes-01` first; this does not prove existing-store compatibility, which needs separate verification. Never print secrets or delete the user's actual state. The user should perform browser sign-in and any redirect handling themselves.
- Live Bosch requests, real-vault testing, installation over the user's binary, tags and publication require separate approval. No device writes are part of this fix.

Acceptance: a demonstrated failing offline fixture passes through file-backed login and reopen; the published binary passes equivalent storage smoke coverage; existing-provider/security regressions remain green; errors explain any remaining failure safely. Do not declare the original host issue resolved until the corrected binary is verified there.
