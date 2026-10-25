SinkSharp v1.0.8 — Correctness release
Drop into repo root. Replaces 7 files.

Files changed vs 1.0.7:
  src/SinkSharp.Core/Channel/AsyncLogQueue.cs       C1 C3 fixes + capacity doc
  src/SinkSharp.Core/Pipeline/LogPipeline.cs        C2 C4 H7 fixes + SinkFailureCount
  src/SinkSharp.Core/SinkSharpLogger.cs             ClearCallerCaptures() added
  src/SinkSharp.Core/SinkSharpLoggerFactory.cs      StartsWith boundary fix
  src/SinkSharp.Core/SinkSharpBuilder.cs            StartsWith boundary fix
  src/SinkSharp.Core/SinkSharp.Core.csproj          Version 1.0.7 → 1.0.8
  benchmarks/SinkSharp.Benchmarks/QueueDepthBenchmark.cs  Label renames + doc
  benchmarks/SinkSharp.Benchmarks/HotPathBenchmark.cs     Cleanup fix
  CHANGELOG.md                                       1.0.8 entry added

Dashboard package (SinkSharp.Sinks.Dashboard) unchanged at 1.0.4.
