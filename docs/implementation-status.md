# Implementation status

This is a **gated partial implementation** of `PLAN.md`, not a claim that every delivery acceptance gate has passed. The plan's live-verification and physical-control gates are preserved. The initial implementation used no live Bosch calls and created no tags, releases or publication. A subsequent user-requested read-only survey used the saved login without exposing credentials and verified the resources documented in [readable-resources.md](readable-resources.md). It changed no device settings and added no production command code.

## Delivered

- .NET 10 SDK and CSharpier pins; two production projects and one xUnit project.
- Independently packable MIT `HomeCom.Core` with host-owned token-provider boundary, PKCE OAuth, redirect/state/expiry validation, form token exchange/refresh, gateway discovery/details and strict read-only resource access.
- Owned raw JSON, secret-safe errors, per-request bearer headers, one 401 renewal/replay, bounded transient-read retries, Retry-After guidance, cancellation and no token-grant retries.
- Spectre CLI with explicit device selection, one-document JSON/error/exit-code contract, interactive hidden redirect input, encrypted split login and local auth status/logout. `--complete` refuses an echoing terminal; supply a secure stdin pipe.
- AES-GCM purpose-bound token/session encryption, native OS key-store default and explicit environment alternatives, EF Core SQLite migrations, private files and bounded cross-process lock. Durable pre-refresh marker prevents reuse after uncertain rotation. Saved rejected tokens are compared under lock.
- Source-pinned contract notes and clearly synthetic fixtures.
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

## Remaining gates / work

1. User-authorized browser login with a fresh PKCE pair, token-field/expiry/refresh-rotation inspection, gateway discovery and one resource read. Replace synthetic contract hypotheses with sanitized evidence. See `api-contract.md`.
2. Follow-up implementation: typed verified gateway envelopes, circuit/status commands, bulk splitting/status interpretation/partial failure results and bounded energy recordings. The later user-authorized survey has now discovered circuits and established the dated EMON recordings contract; full OAuth rotation, timezone/retention and production command implementation remain outstanding. See the verified inventory for what was actually checked.
3. Native-platform smoke runs on the other five RIDs and native key-store round trips. Cross-platform CI results still need inspection. Configure the GitHub `github-release` environment with required reviewers before enabling publication.
4. Review sanitized fixtures and secret boundaries with actual contract evidence; obtain explicit release version/publication approval. No stable release is available merely because installer infrastructure exists.
5. Any physical controls require a separately agreed milestone and verified operation semantics. NuGet.org publishing also remains separately authorized.
