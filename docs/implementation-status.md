# Implementation status

This is a **gated partial implementation** of `PLAN.md`, not a claim that every delivery acceptance gate has passed. The plan's live-verification and physical-control gates are preserved. The initial implementation used no live Bosch calls and created no tags, releases or publication. A subsequent user-requested read-only survey used the saved login without exposing credentials and verified the resources documented in [readable-resources.md](readable-resources.md). It changed no device settings and added no production command code.

## Delivered

- .NET 10 SDK and CSharpier pins; two production projects and one xUnit project.
- Independently packable MIT `HomeCom.Core` with host-owned token-provider boundary, PKCE OAuth, redirect/state/expiry validation, form token exchange/refresh, gateway discovery/details and strict read-only resource access.
- Owned raw JSON, secret-safe errors, per-request bearer headers, one 401 renewal/replay, bounded transient-read retries, Retry-After guidance, cancellation and no token-grant retries.
- Spectre CLI with explicit device selection, one-document JSON/error/exit-code contract, interactive hidden redirect input, encrypted split login and local auth status/logout. `--complete` refuses an echoing terminal; supply a secure stdin pipe.
- AES-GCM purpose-bound token/session encryption, native OS key-store default and explicit environment alternatives, EF Core SQLite migrations, private files and bounded cross-process lock. Durable pre-refresh marker prevents reuse after uncertain rotation. Saved rejected tokens are compared under lock.
- Source-pinned contract notes and clearly synthetic fixtures.
- Read-only bulk transport (30-path sequential batches, 128-resource bound), owned per-resource outcomes, circuit discovery (16-circuit bound), status/info and offline catalogue/explicit bounded probe.
- Dated energy for day/month/year and lifetime counters, explicit relative-date timezone, populated/missing/invalid buckets, per-series bounded daily fallback and coverage-compatible recorded input subtotals. Shared existing authentication/retry policy; no auth migration, device controls, COP, polling or telemetry storage.
- Monta-adapted standalone profile, checksum/unsafe-archive installer, release scripts and four workflows with six native RIDs, separate CLI/Core tags, protected publishing environment and no NuGet.org publishing.
- Package-consumer, standalone, installer and no-.NET smoke scripts; read-only live smoke test disabled without explicit opt-in.

## Verification actually run here

- Initial scaffold build: passed.
- Final Release xUnit run: **60 passed**, live tests excluded. Includes a real temporary SQLite migration/encrypted round-trip suite, tamper/wrong-key checks, lost-refresh recovery, and **two child processes sharing one store and one loopback fake token endpoint**, causing exactly one refresh.
- Python installer/release tests: 15 passed, one real-artifact test skipped in the normal run; the standalone smoke run then exercised all 13 installer tests with the actual Linux archive, all passed.
- Isolated external NuGet consumer: passed, using only the packed Core package and an empty package cache.
- Linux x64 self-contained archive: published locally, packaged, checksummed, extracted, smoke-tested, installed/updated offline and tested outside the checkout.
- Linux no-.NET container: passed with networking disabled (`runtime-deps:10.0-noble`), exercising version/help, local SQLite auth status and safe invalid read arguments.
- CSharpier 1.4.0: all 29 changed C# files formatted and final check passed with `--include-generated`, including generated migrations and tests.
- Shell syntax and tracked diff whitespace checks: passed.

These checks do **not** prove Bosch interoperability, native key-store operation, or successful execution on the other five target platforms. Native-RID workflows are provided, not claimed executed here.

## CodeHealth review

CodeHealth 1.0.3 analyzed eligible production files together, including behavioral argument/output handling in `CliApplication.cs`. Tests, generated migrations/model snapshot, the DbContext's declarative mappings and entry-point composition were excluded from metric-driven review (but formatted/built/tested). Registration wiring was inspected, not metric-refactored.

Two behavior-preserving refactoring passes separated token expiry/string validation, redirect target validation, stdin versus interactive completion, local-token reuse decisions and local status descriptions. Relevant tests and formatting were rerun.

Remaining warnings were deliberately retained rather than hiding dependencies or fragmenting security policy:

- Refresh helper: five explicit transactional/token/key/cancellation inputs; no artificial options bag.
- Output exception mapping: cohesive switch over exit categories; line-count/branch warnings remain.
- Login mode, redirect, expiry and resource-path guards: cohesive compound validation predicates; branch warnings remain.
- Authorization creation: 32 formatted lines, primarily declarative query/session construction.
- Read loop: 43 formatted lines coordinating a shared retry budget and exactly one renewal; keeping that policy visible together is preferable to a generic transport framework.
- Composition-root injection and execution wrapper retain explicit dependencies and argument/output handling; parameter/branch warnings remain. Registration is declarative.

**Review coverage is incomplete:** CodeHealth reports syntax recovery for `LocalLogin.cs` despite a successful .NET compilation, and incomplete duplication/metric coverage in modern-C# constructs. No duplicate groups were reported in measured regions, but that is not a clean duplication pass. This is not a claim of zero findings or a correctness guarantee.

## Read-command implementation verification

The follow-up implementation was authorized separately from the design document. It made **no new live Bosch requests**, physical writes, tags or external publications.

- Release build/xUnit: **157 passed, 1 live test skipped**. Includes prior login/encrypted SQLite/two-process refresh regressions plus bulk ordering/bounds/status anomalies/replay/cancellation, circuit parsing/limits, energy domain/period/resolution combinations, placeholders/invalid samples, 23/24/25-hour robustness, leap indexing, fallback and CLI JSON/human/exits.
- Isolated packed Core consumer: passed, now consumes bulk/circuit/status/info/energy APIs without CLI services.
- Linux standalone publish/package/extract/smoke and all 13 installer tests with the actual local archive: passed. Smoke checks new help and invalid arguments without credentials and the offline catalogue. No external publication occurred.
- Python release/installer regression suite: **15 passed, 1 artifact-dependent test skipped** in the ordinary run.
- CSharpier 1.4.0: changed production/test C# files formatted and checked.
- Native no-.NET container script updated but not rerun for this increment. Windows/macOS timezone mappings are covered by portable tests, **not executions on those operating systems here**.

CodeHealth reviewed the eligible changed production files together (including the local-login-to-Core read-failure adapter). One behavior-preserving refactoring pass extracted calendar validation, recording-header/bucket interpretation, bounded batch handling, daily fallback and human table rendering; formatting and Release tests were rerun. Declarative CLI registrations/catalogue composition were not metric-refactored; tests and generated mappings were excluded. Existing transport/exception switches and compact safety/coverage predicates retain complexity warnings. Explicit selector/API/cancellation parameters and cohesive JSON construction retain parameter/line-count warnings; no artificial options container was introduced to hide inputs. **Metrics/duplication remain incomplete** due to syntax recovery for modern C#; reported measured regions have no duplicate groups, but this is not a clean duplication or zero-finding claim.

See [read-output.md](read-output.md) for JSON shapes and [readable-resources.md](readable-resources.md) for evidence limits. The new implementation has not yet been compared against the installation/HomeCom Easy. Timezone/DST ordering, retention, counter reset history and accuracy remain unverified.

## Remaining gates / work

1. User-authorized browser login with a fresh PKCE pair, token-field/expiry/refresh-rotation inspection, gateway discovery and one resource read. Replace synthetic contract hypotheses with sanitized evidence. See `api-contract.md`.
2. Separately authorize read-only acceptance of the implemented energy/circuit/status/info/probe commands. Compare yesterday/today/month with HomeCom Easy and verify unsurveyed domain/period combinations. Detailed gateway model DTOs remain deliberately deferred; raw owned structure is preserved. Full OAuth rotation and timezone/retention behavior still require verification.
3. Native-platform smoke runs on the other five RIDs and native key-store round trips. Cross-platform CI results still need inspection. Configure the GitHub `github-release` environment with required reviewers before enabling publication.
4. Review sanitized fixtures and secret boundaries with actual contract evidence; obtain explicit release version/publication approval. No stable release is available merely because installer infrastructure exists.
5. Any physical controls require a separately agreed milestone and verified operation semantics. NuGet.org publishing also remains separately authorized.
