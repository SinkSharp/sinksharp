# Contributing to SinkSharp

Thanks for your interest in contributing! This document covers everything you
need to build, test, and submit a change.

## Getting started

### Prerequisites

- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) and
  [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) — all projects
  multi-target `net9.0;net10.0`, and CI builds/tests against both side by side
- Git

### Clone and build

```bash
git clone https://github.com/SinkSharp/sinksharp.git
cd sinksharp
dotnet restore SinkSharp.sln
dotnet build SinkSharp.sln -c Release
```

### Run the tests

Tests use xunit.v3 on the native Microsoft.Testing.Platform runner (set in
`global.json`):

```bash
dotnet test SinkSharp.sln -c Release
```

### Run a sample

Sample projects are executable and multi-targeted, so pick a target framework
with `-f`:

```bash
cd samples/SinkSharp.WebApiSample
dotnet run -f net10.0
```

## Making a change

1. **Fork the repo** and create a branch off `develop` (not `main` —
   `develop` is where active work lands; `main` only receives it via PR).
2. **Make your change**, with tests. A bug fix should include a test that fails
   without the fix and passes with it; a new feature should include tests
   covering its normal behavior and edge cases.
3. **Run the full test suite locally** before opening a PR — `dotnet test
   SinkSharp.sln -c Release` should be green for both target frameworks.
4. **Open a pull request against `develop`**, with:
   - A clear description of what changed and why
   - Which package(s) are affected
   - Whether it's a breaking change (see versioning below)

CI (GitHub Actions) builds, tests, and pack-verifies every PR automatically —
check that it's green before asking for review.

## Versioning

SinkSharp follows [semantic versioning](https://semver.org/) per package:

- **Patch** (`1.2.0` → `1.2.1`) — bug fixes, internal changes, no public API changes
- **Minor** (`1.2.0` → `1.3.0`) — new, backward-compatible public API
- **Major** (`1.x.x` → `2.0.0`) — breaking changes

Each package in this repo versions and ships independently — a fix to
`SinkSharp.Sinks.Console` doesn't bump `SinkSharp.Core`'s version.

## Code style

- Match the existing style in the file you're editing — this repo doesn't
  enforce a formatter via CI, but consistency is appreciated
- Public APIs should have XML doc comments
- Avoid adding new third-party dependencies to `SinkSharp.Core` — it's
  designed to have zero third-party dependencies

## Reporting bugs and requesting features

Open a [GitHub issue](https://github.com/SinkSharp/sinksharp/issues) with:

- **Bugs**: repro steps, expected vs. actual behavior, SinkSharp package
  version(s), and target framework
- **Feature requests**: the use case you're trying to solve, not just the API
  you'd like — there may be an existing way to do it, or a better shape for
  the feature once the underlying need is clear

## Security vulnerabilities

Please don't open a public issue for security vulnerabilities — see
[SECURITY.md](SECURITY.md) for how to report them privately.

## Questions

For anything not covered here, email support@sinksharp.com or open a
[discussion](https://github.com/SinkSharp/sinksharp/discussions) if enabled.
