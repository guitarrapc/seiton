# Seiton - Project Instructions

## Design Principles

Before you change product behavior (rules, default severities, diagnostics, auto-fix, configuration, CLI), architecture, performance, or dependencies, read [`.github/docs/DESIGN.md`](.github/docs/DESIGN.md).

In plans, implementation, and reviews:

- Identify the related `DP-*` IDs.
- Check how the change applies those principles.
- If principles conflict, or the change needs an exception, state the trade-off and the reason before you implement.
- If a principle itself must change, change DESIGN.md. Do not work around it in a spec or in the implementation.
- Do not list unrelated principles mechanically.

DESIGN.md is the source of truth for the principles. Do not copy their text into other documents. Refer to them by `DP-*` ID.

## Working Principles

### Think Before Coding

Don't assume. Don't hide confusion. Surface tradeoffs.

- State assumptions explicitly. If uncertain, ask.
- If multiple interpretations exist, present them — don't pick silently.
- If a simpler approach exists, say so. Push back when warranted.
- If something is unclear, stop. Name what's confusing. Ask.

### Minimal & Surgical Changes

Minimum code that solves the problem. Touch only what you must.

- No features, abstractions, or error handling beyond what was asked.
- Don't "improve" adjacent code, comments, or formatting. Match existing style.
- Remove only imports/variables/functions that YOUR changes made unused.
- Every changed line should trace directly to the user's request.

### Data-Oriented Design

Prefer data-oriented design with explicit types and explicit side-effect boundaries.

- Model domain state with simple typed data structures first; keep transformations deterministic.
- Make type intent obvious at API boundaries (input/output, ownership, nullability, lifetimes).
- Isolate side effects (I/O, network, time, environment access) to clear boundary layers so core parsing/linting logic remains pure where practical.
- Avoid over-OOP abstractions: do not add inheritance, service layers, or interface indirection unless there is a measured and recurring need.
- Prefer value/data modeling (`struct`, `record struct`, plain data classes) and explicit control flow over deep class hierarchies or behavior-heavy objects.
- Keep polymorphism at narrow extension points only (for example, rule/plugin boundaries). Do not spread dynamic dispatch across core hot paths.

## What is this project?

Seiton is a C# tool that parses and lints GitHub Actions documents (workflow files and action metadata files).
Target documents: `.github/workflows/*.yml` / `.github/workflows/*.yaml`, `action.yml` / `action.yaml`.

## Project Structure

```
.github/docs/DESIGN.md      — Design principles (DP-*)
.github/docs/specs/         — Specifications (source of truth)
.github/docs/plans/         — Plans for work that is not finished
src/Seiton/                 — CLI entry point
src/Seiton.Core/            — Core library (Parsing/, Linting/, Flow/, Generated/)
src/Seiton.Update/          — Generated data update tool
src/Seiton.Playground/      — Playground (browser, WebAssembly)
src/Seiton.Playground.Core/ — Playground logic that tests can call
src/Seiton.Benchmark/       — Performance benchmarks
tests/                      — Test projects
sandbox/DotnetFiles/        — Prototyping and verification scripts
data/                       — Generated data sources (manifest, availability, etc.)
docs/                       — User-facing documentation
```

## How to Work on This Project

Building the Project.

```shell
dotnet build
```

Running Tests. Test-first is mandatory for every change under `src/`. See the [test-first-development skill](.claude/skills/test-first-development/SKILL.md) for the workflow, filtering examples, fixture conventions, and line-ending notes.

```shell
dotnet test
dotnet test --project tests/Seiton.Core.Tests --treenode-filter /*/*/YourTestClass/YourTestMethod*
```

Running Benchmarks.

```shell
cd src/Seiton.Benchmark
dotnet run -c Release
```

Run Some Script.

```shell
dotnet run sandbox/DotnetFiles/YourCsFile.cs
```
