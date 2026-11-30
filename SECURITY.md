# Security Policy

## Supported versions

SinkSharp follows semantic versioning. Security fixes are made against the latest
minor release of each package — older minor versions are not separately patched.
We recommend always running the latest published version of each package you use.

## Reporting a vulnerability

**Please do not open a public GitHub issue for security vulnerabilities.**

Instead, email **support@sinksharp.com** with:

- A description of the vulnerability and its potential impact
- Steps to reproduce (a minimal repro project or code snippet helps a lot)
- The affected package(s) and version(s)

We'll acknowledge your report within 5 business days and aim to keep you updated
as we investigate and prepare a fix. Once a fix is released, we'll credit you in
the release notes and [CHANGELOG](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md)
unless you'd prefer to stay anonymous.

## Scope

This policy covers all packages published under the `SinkSharp.*` namespace on
NuGet and built from this repository. It does not cover third-party sinks,
enrichers, or integrations built on top of SinkSharp by other authors.
