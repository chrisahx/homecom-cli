---
name: codehealth
description: Format changed C# code with CSharpier and review it with CodeHealth after implementing or refactoring it. Iterate on actionable findings while preserving behavior and avoiding metric-driven changes to declarative configuration and application wiring.
---

# CodeHealth review loop

You should use the codehealth tool as review / refactor when building new code. The idea is to improve maintainability and decrease cognitive complexity for the code you write. This will help the reviewer and maintainer in the future to faster and easier getting an understanding of the code you are building.

You should always strive to not have any findings on the code you produce.

## Scope

- Format C# files changed for the current task, including new files and tests. Respect repository instructions, formatter ignore rules, and unrelated user changes. Do not format the whole repository by default.
- Review eligible changed C# files with CodeHealth. The exclusions below apply to CodeHealth review, not automatically to formatting.
- Exclude generated code, migrations and model snapshots from this refactoring loop.
- Do not metric-refactor declarative configuration or composition-root code: EF Core `IEntityTypeConfiguration<T>` mappings, DI registrations, startup/middleware wiring (often `Program.cs`), route declarations, and similar setup code. Preserve cohesive fluent mappings and their readable formatting, even above the line-count target.
- Classify by contents, not filename alone. Behavioral logic inside a setup file still deserves review; an ordinary service named `Configuration` is not automatically exempt.
- If all changes are excluded, skip CodeHealth and explain why, but still perform applicable formatting and verification. Exclusion from CodeHealth review does not exempt changes from builds, tests, or correctness review.
- Do not run CodeHealth on test cases; still format changed tests with CSharpier.

## Formatting and metrics

- CSharpier owns formatting; CodeHealth reviews structure and complexity. Use the repository-pinned CSharpier tool and existing configuration rather than overriding formatting settings.
- Analyze formatted code. Wrapping expressions can increase physical line counts without increasing complexity, so treat line-count findings as review signals, not mandatory fixes.
- Never undo CSharpier formatting to satisfy CodeHealth thresholds. Refactor only when there is a meaningful responsibility to extract; otherwise retain cohesive code and report a justified exception.
- If CSharpier is unavailable, report the blocker; do not silently install it or treat formatting as verified.

## Loop

1. Run the repository's relevant build and tests to establish a baseline. Distinguish pre-existing failures from regressions.
2. Format the task's changed C# files, including tests, using actual paths:

   ```sh
   dotnet csharpier format src/Foo.cs src/Bar.cs tests/FooTests.cs
   ```

3. Analyze eligible changed files together so duplication across them is checked:

   ```sh
   codehealth analyze --language csharp --format json -- src/Foo.cs src/Bar.cs
   ```

   Substitute actual paths. If `codehealth` is unavailable, report the blocker; do not silently install it. Add `--compare-against <relevant-source-directory>` before `--` only when comparison with existing code is useful; do not scan the whole repository by default.
4. Read the JSON, not just the exit code: warnings and syntax findings still return **0**. Inspect `results[].analysis.findings`, `results[].analysis.functions[].findings`, syntax diagnostics, metric availability, and the top-level `duplication` report. Unsupported/incomplete measurements are not a clean pass. If execution fails, resolve or report the error rather than treating missing results as success.
5. Triage findings against the source. Fix actionable issues in the task's scope using meaningful responsibilities, cohesive abstractions, and existing conventions. Suggestions are conditional, not commands. Keep justified exceptions with a short reason in the final report; do not add suppression/configuration files just to silence warnings.
6. Make a small behavior-preserving refactor, then run CSharpier again before rebuilding, running affected tests, and analyzing the same scope again (including newly extracted files). Revert your refactor if it introduces regressions or worsens clarity.
7. Repeat until no actionable findings remain. Limit to **three refactoring passes**; stop earlier if findings stop improving, a safe change is unclear, or further changes would expand scope. Report remaining findings or blockers honestly.
8. Finish by checking formatting on the task's changed C# files, including tests and newly extracted files:

   ```sh
   dotnet csharpier check src/Foo.cs src/Bar.cs tests/FooTests.cs
   ```

   Substitute actual paths. If the check fails, format the affected files and repeat relevant verification; do not leave CodeHealth results based on an unformatted version.

Never compress formatting, split cohesive mappings arbitrarily, bundle unrelated parameters, or introduce abstractions solely to satisfy a threshold. Repeated declarations are not automatically a useful shared abstraction. Do not change setup ordering or behavior to improve metrics.

## Finish

Summarize improvements, formatting checks and builds/tests actually run, and remaining findings, justified exceptions, excluded files, or incomplete coverage. Say “no actionable findings in the reviewed scope” only when supported; never claim that CodeHealth proves correctness or that excluded code was checked.
