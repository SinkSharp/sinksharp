## [SinkSharp.Sinks.Dashboard 1.2.0] — 2026-12-26 — Insights, saved views, browser alerts, custom time range

### Added
- **Insights panel** — a collapsible panel (`📊 Insights` toolbar button) with an events-by-level donut and an events-by-service breakdown bar list, both computed client-side from the in-memory buffer and click-to-filter (clicking a slice/legend row or a service bar applies the same filter as the sidebar).
- **Saved views** (`👁 Views` toolbar button) — three built-in presets (Errors only, Critical only, Last 5 minutes) plus user-saved filter combinations (level/service/search/time), persisted to `localStorage`.
- **Browser alert rule** (`🔔 Alerts` toolbar button) — a client-side threshold rule (e.g. "5 errors in 5 minutes") evaluated against the live event stream; fires a browser `Notification` while the tab is open. Deliberately independent of the `SinkSharp.Alerting` package: has no reference to it and does nothing if it isn't installed. The panel's own copy points users at `SinkSharp.Alerting`'s `AlertRule`/`AlertingSink` for real Slack/Teams delivery rather than attempting to reach into a separately-wired `AlertingSink`'s rule state, which isn't exposed for a different process (the dashboard) to read.
- **Custom time range** (`Range…` button next to the existing quick 5m/30m/1h buttons) — explicit From/To datetime pickers, applied alongside the existing filters.
- **"Show context"** button in the event detail panel's Details tab — lists the chronological neighbors (5 before/5 after) of the selected event from the in-memory buffer, ignoring all active filters.

### Changed
- Bookmark/pin now uses a single star convention (☆ unpinned, gold ★ pinned) everywhere — the row button, the `Only` toolbar button, the pinned section header, and the full pinned view — replacing the previous two-emoji scheme (🔖 to pin, 📌 once pinned), which used different icons for the same concept depending on state.
- No new package dependencies, no new server endpoints, no changes to `DashboardOptions` or wire format — this is all additive markup/CSS/JS inside the existing single-file dashboard page (`DashboardHtml.cs`).

## [SinkSharp.Sinks.AzureMonitor 1.0.0] — 2026-12-26 — Initial release

### Added
- **`AzureMonitorSink`** — pushes log events directly to a Log Analytics workspace via a Data Collection Rule (DCR), using the official `Azure.Monitor.Ingestion` client. No Log Analytics agent, no Event Hub or storage account in between, and no dependency on the legacy HTTP Data Collector API.
- Authenticates via any `Azure.Identity` `TokenCredential` — `DefaultAzureCredential` by default, so managed identity works with zero extra config in Azure, and developer credentials (Azure CLI, Visual Studio, etc.) work locally.
- Batches locally (`BatchSize` / `FlushInterval`, same convention as `SinkSharp.Sinks.OpenTelemetry`'s OTLP sink); Error and Critical events flush immediately. `LogsIngestionClient` itself still splits an oversized batch into multiple requests and gzip-compresses the body — this sink's batching only controls how many events accumulate locally before one client call, not the wire-size limit.
- Flat JSON row per event: `TimeGenerated`, `Level`, `Message`, `Category`, `CorrelationId`, `TraceId`, `SpanId`, `Exception`, `Properties` (the full structured property bag) — documented table schema assumed when the DCR has no transform configured; add a KQL transform on the DCR instead to remap column names or types.
- `OnUploadError` hook for partial-batch failures (a malformed field in a few records) without failing the whole upload.
- Bring your own `LogsIngestionClient` via `IngestionClient` for a custom retry policy, a sovereign-cloud audience, or a client you already manage elsewhere.
- A failed upload propagates out of `EmitAsync` like every other SinkSharp network sink — caught and counted by `LogPipeline`'s own per-sink failure isolation, not swallowed here. Declares `ISink.SupportsSafeShutdownRetry = true` (the interface default) — the upload is a plain HTTP client call awaited directly by this sink, the same category as the Slack/Teams/OTel sinks, not handed off to an independent transport the way `SinkSharp.Sinks.Kafka`'s produce call is.

## [SinkSharp.Alerting 1.0.0] — 2026-12-18 — Initial release: threshold-based alert rules

### Added
- **`AlertRule`** — a predicate (defaults to `Error`/`Critical`), a `Threshold` count, a trailing `Window`, and a `Cooldown`.
- **`AlertingSink`** — wraps any existing `ISink` as the delivery transport (typically `SinkSharp.Sinks.Slack`'s `SlackWebhookSink` or `SinkSharp.Sinks.MicrosoftTeams`'s `TeamsWebhookSink`). Evaluates every configured rule against every event it receives; once a rule's predicate has matched `Threshold` times within `Window`, fires one alert through the delivery sink and suppresses re-firing for `Cooldown`. Firing also clears the rule's window, so a single subsequent event can't immediately re-trip it once cooldown elapses.
- This answers a different question than a per-sink minimum level: `WriteTo(slackSink, LogLevel.Error)` notifies on every error; `WriteTo(new AlertingSink(slackSink, rules))` notifies once when errors start spiking — a count-over-time condition a single `EmitAsync` call has no state to evaluate on its own.
- Each rule keeps its own in-process, lock-protected sliding window — O(1) amortized per event, no external state store, no extra network calls beyond the delivery sink's own.
- The alert event is delivered via the wrapped sink's own `EmitAsync`, with a fully-formed message in `LogEvent.MessageTemplate` summarizing the rule name, matched count, actual elapsed span, configured threshold/window, and the triggering event's own message. Relies on the existing `RenderedMessage`-empty fallback both `SlackWebhookSink` and `TeamsWebhookSink` already implement for exactly this case (a direct `EmitAsync` call bypassing the pipeline's formatter stage).
- `AlertingSink.SupportsSafeShutdownRetry` forwards the delivery sink's own value. Delivery failures are not swallowed — they surface through the pipeline's own sink-failure logging (stderr + `LogPipeline.SinkFailureCount`), same as any other sink.
- New tests in `AlertingSinkTests.cs` covering below/at/above threshold, cooldown suppression, non-matching events, custom predicates, independent multi-rule windows, post-fire window reset, the no-rules constructor guard, and `SupportsSafeShutdownRetry` forwarding.
- No breaking changes to any other package — this is a new, standalone package depending only on `SinkSharp.Core`.

---

## [SinkSharp.Core 1.2.2] — 2026-12-10 — Fixed a PII-masking bug that could corrupt GUIDs and trace/span IDs

### Fixed
- **`WithPiiMasking()` could partially overwrite GUIDs and hex trace/span IDs.** The phone/SSN/credit-card patterns in `PiiMaskingEnricher` only guarded against adjacent *digits* (`\b`/`(?!\d)`), not adjacent hex letters, and their digit-group separators are optional — so a GUID or a raw hex identifier (trace ID, span ID, correlation ID) containing a run of roughly 10+ consecutive decimal digits could be partially matched by the phone pattern, for example a GUID ending in `...9c22-1234567890b9` coming out as `...9c22-***-***-****b9`, or a hex span ID like `1234567890ab` coming out as `***-***-****ab`.
- **Fix: GUIDs and hex identifiers are now protected before the decimal-only rules run.** A new `HexIdToken` guard matches full GUIDs (8-4-4-4-12 hex) and any standalone run of 8+ hex characters containing at least one `A`-`F` letter (covers 32-char and 16-char hex trace/span IDs in `Activity.TraceId.ToString()`/`SpanId.ToString()` format, among others), temporarily replaces them with a sentinel placeholder, runs the existing email/credit-card/SSN/phone rules, then restores the original token. Real phone numbers, SSNs, credit cards, and emails are masked exactly as before — this only changes what counts as "not PII."
- A purely-numeric hex identifier (no `A`-`F` letters at all — a rare coincidence) is not specifically protected by this guard, since there's no way to distinguish it from a genuine number; not considered worth the added complexity given how rare it is in practice.
- New tests in `PiiMaskingTests.cs`: `Mask_Guid_NotMasked`, `Mask_HexTraceOrSpanId_NotMasked`, `Mask_GuidAndRealPii_OnlyPiiMasked`, `Enrich_TraceIdProperty_NotMasked` — the last one mirrors exactly how `SinkSharpLogger` populates `logEvent.Properties["trace.id"]` from `Activity.TraceId.ToString()`.
- No breaking API changes — `PiiMaskingEnricher.Mask(string)`'s signature and behavior for genuine PII are unchanged.

## [SinkSharp.Core 1.2.1] — 2026-12-03 — Shutdown delivery guarantees, scope-property correctness, and distributed-trace correlation reaching every sink

### Fixed
- **`LogPipeline.ProcessAsync` now avoids delivering the same event twice to a slow sink during shutdown.** `DrainAndStopAsync()` cancels every in-flight `ProcessAsync` call, and the pipeline now distinguishes a sink whose operation has already been handed off to a transport that keeps running regardless of local .NET cancellation (a Kafka produce already queued with `librdkafka`, for example) from one that can safely bail out and be retried. Confirmed via a `SinkSharp.Sinks.Kafka` sample scenario, where the fix eliminated a duplicate delivery that previously reproduced reliably across multiple runs.
- **New `ISink.SupportsSafeShutdownRetry` (default `true`) lets each sink declare which side of this it's on, instead of the pipeline using one answer for everyone.** Neither "always retry" nor "never retry" is correct for every sink — it's sink-specific, and only the sink author knows which applies. Defaults preserve today's behavior for every existing sink, including this project's own in-memory test sink (`DelayThenRecordSink`), whose write only commits *after* its cancellable await, so retrying it remains correct. `SinkSharp.Sinks.Kafka.KafkaLogSink` is the one sink in this repo that overrides it to `false`, since its produce calls may already have committed before cancellation is observed. A sink that opts out and is cancelled mid-flight is now recorded with an honest "unconfirmed, not necessarily lost or duplicated" outcome instead of being retried. Affects both the single-sink and multi-sink fan-out paths in `LogPipeline.ProcessAsync`. New regression tests: `ProcessAsync_SinkOptedOutAndGenuinelyInFlightWhenCancelled_IsNotRetried` and `ProcessAsync_SinkDefaultOptInAndGenuinelyInFlightWhenCancelled_IsRetried`, covering both sides of the distinction with the same sink shape differing only in the declared flag.
- If you maintain a custom `ISink` whose `EmitAsync` hands work off to something that keeps running regardless of local cancellation (a network call, a queued write to another process), consider overriding `SupportsSafeShutdownRetry` to `false` as well — the default (`true`) is right when your write genuinely cannot have committed before your own cancellable await observes cancellation.
- **`ISinkSharpLogger.BeginScope(...)` now correctly removes its pushed scope properties when the scope's `using` block disposes**, matching `PushProperty`'s existing behavior exactly — scoped properties now apply only for the lifetime of their scope. New tests (`BeginScope_PropertyIsVisibleWhileScopeIsOpen_AndGoneAfterDispose`, `BeginScope_NestedScopes_PopInLifoOrderAndLeaveNothingBehind`) cover both the single-scope and nested-scope cases.
- **Distributed-trace correlation (`trace.id`/`span.id`) now reaches every sink.** `SinkSharpLogger.BuildEvent` captures `Activity.Current`'s `TraceId`/`SpanId` on the caller thread — the same place and reason `CorrelationId` already is — exposed as the new `LogEvent.TraceId`/`LogEvent.SpanId` properties (backed by `Properties["trace.id"]`/`["span.id"]` exactly like `CorrelationId` is backed by `Properties["CorrelationId"]`). Runs on every `Log()` call for every logger, no configuration needed.
- **`KafkaLogSink.Serialize()`, `KafkaLogSinkOptions.DefaultPartitionKey`, and `SinkSharp.Sinks.OpenTelemetry`'s `OtlpLogRecordBuilder` now read `LogEvent.TraceId`/`SpanId` directly**, so trace correlation reaches Kafka messages and OTLP log records consistently. Requires `SinkSharp.Sinks.Kafka` 1.0.0+ / `SinkSharp.Sinks.OpenTelemetry` 1.0.4+ to take effect in those packages.
- New test: `Logger_CapturesActivityTraceId_OnCallerThread_EvenAfterActivityEnds` (`CorrelationContextTests.cs`) — confirms the capture survives even when the `Activity` has already disposed on the caller thread before the drainer thread ever picks the event up, mirroring the existing `Logger_CapturesCorrelationId_OnCallerThread` integration test. Two existing `KafkaLogSinkTests` (`EmitAsync_FallsBackToActiveTraceId_WhenNoCorrelationId`, `EmitAsync_IncludesTraceAndSpanId_WhenActivityIsActive`) were updated to match how a real async-queued sink observes `Activity` lifetime — both now end the `Activity` before building the event.
- New `HotPathBenchmark.Log_WithActiveActivity` benchmark case — measures the new unconditional per-event capture cost (one `Activity.Current` read, and when an `Activity` is active, two string allocations and two dictionary writes) in isolation, the same way `Log_WithCorrelationId` already does for the `CorrelationId` capture.

### Notes
- No API changes beyond the fixes above, plus the new, additive `LogEvent.TraceId`/`SpanId` properties.
- Benefits every consumer of the standard `ILogger.BeginScope(...)` pattern — ASP.NET Core request-scoped logging, background-job correlation IDs, anything that opens more than one scope over the lifetime of a thread or async flow. `PushProperty` callers are unaffected either way.
- The trace-correlation capture happens entirely in `BuildEvent`, before an event is ever enqueued, and adds no allocation on the cancellation/shutdown-retry path the `SupportsSafeShutdownRetry` change above touches — `neverStarted`/`safeToRetryInFlight` are still only allocated when a sink is actually cancelled, not on every event.

---

## [SinkSharp.Sinks.NATS 1.0.0] — 2026-12-07 — Initial release

### Added
- **`NatsLogSink`** — publishes log events as JSON (same CLEF-like shape as `SinkSharp.Sinks.File`/`SinkSharp.Sinks.Kafka`) to a NATS subject via the official `NATS.Net` client. Alongside `SinkSharp.Sinks.Kafka`, the second SinkSharp package with an external dependency.
- Typed `DeliveryMode`: `Core` (fire-and-forget, fastest, no persistence) or `JetStream` (persisted to an existing stream, acknowledged, deduplicated via the standard `Nats-Msg-Id` header).
- Fixed subject via `SubjectName` by default, or a per-event `Subject` selector for dynamic routing (by category, tenant, etc.) — `Subject` takes precedence over `SubjectName` when both are set.
- Native NATS message headers (`level`/`category`/`eventId`) alongside the JSON body, on by default — toggle with `IncludeHeaders`.
- Trace-context correlation (`trace.id`/`span.id`), the same convention `SinkSharp.Sinks.Kafka` and `SinkSharp.Sinks.OpenTelemetry` use.
- First-class auth properties (`Token`, `Username`/`Password`, `NKeySeed`, `CredentialsFile`) and TLS properties (`TlsMode`, `TlsCertFile`/`TlsKeyFile`/`TlsCaFile`) for secured servers — no need to reach for `AdditionalConfig`.
- JetStream deduplication via a configurable `MessageId` selector (defaults to `EventId`), sent as the `Nats-Msg-Id` header.
- **`TestConnectionAsync()`** to verify connectivity up front instead of discovering a bad config on the first failed publish.
- **`MaxPayloadBytes`** to truncate or drop oversized fields instead of failing the publish outright when a message would exceed the server's `max_payload`, same truncate/drop/shrink behavior as the Kafka sink.
- Bring your own `NatsConnection`, or an `AdditionalConfig` (`NatsOpts`) for any client setting not otherwise exposed.
- `OnDisconnected`/`OnReconnected`/`OnError` connection-lifecycle hooks.
- `ISink.SupportsSafeShutdownRetry` is `true` for `Core` mode (no persistence to duplicate) and `false` for `JetStream` mode (a publish already handed to the client may already be durably stored before local cancellation is observed).
- A broker-rejected publish or a failed JetStream ack throws, so the pipeline's own sink-failure handling logs it — same as every other sink.
- `DisposeAsync` is safe to call more than once — only the first call flushes/disposes an owned connection.

---

## [SinkSharp.Sinks.Kafka 1.0.1] — 2026-12-07 — Third-party notices and documentation fixes

### Added
- Third-party license notices for `Confluent.Kafka` (Apache-2.0) and its native `librdkafka` dependency (2-clause BSD, which itself bundles a few further small permissively-licensed components) — added to the package README's new "Third-party notices" section and to a new `NOTICE.txt` packed into the nupkg.

### Fixed
- The package README's Dependencies table listed `SinkSharp.Core | ≥ 1.2.0` — corrected to `≥ 1.2.1`, the actual minimum required for trace correlation (`trace.id`/`span.id`).

### Notes
- Docs-only release — no code changes.

---

## [SinkSharp.Sinks.Kafka 1.0.0] — 2026-12-03 — Initial release

### Added
- **`KafkaLogSink`** — publishes log events as JSON (same CLEF-like shape as `SinkSharp.Sinks.File`) to a Kafka topic via the official `Confluent.Kafka` client. The only SinkSharp package with an external dependency — the Kafka wire protocol is too large a surface to hand-roll safely.
- `Acks` and `EnableIdempotence` default to the strongest setting (`All` / on) — the only combination Kafka's idempotent producer supports. Constructing the sink with an incompatible combination (idempotence on, `Acks` not `All`) throws a clear `ArgumentException` instead of failing inside librdkafka. Configurable `CompressionType`; per-event partition key defaults through a fallback chain — `CorrelationId`, then the active `Activity`'s trace ID, then `EventId` (always present, so it never falls through to `null`) — so related events land on one partition whenever there's any correlation data at all, rather than only when `CorrelationId` happens to be set.
- First-class SASL/SSL properties (`SecurityProtocol`, `SaslMechanism`, `SaslUsername`, `SaslPassword`, `SslCaLocation`) for secured clusters (Confluent Cloud, Azure Event Hubs, Amazon MSK) — no need to reach for `AdditionalConfig`.
- Native Kafka message headers (`level`/`category`/`eventId`) alongside the JSON body, on by default — toggle with `IncludeHeaders`.
- Configurable `MessageTimeout` bounding how long a produce attempt retries before failing.
- Documented throughput characteristic: per-stripe produce calls are awaited to completion (not pipelined), so throughput under `Acks.All` is bounded by broker round-trip latency — guidance given for trading durability for throughput when needed.
- Trace-context correlation (`trace.id`/`span.id` from the active `Activity`), the same convention `SinkSharp.Sinks.OpenTelemetry` uses.
- `ClientId`, `LingerMs`, and mTLS client-auth properties (`SslCertificateLocation`/`SslKeyLocation`/`SslKeyPassword`) for broker-side diagnostics, batching control, and clusters requiring mutual TLS.
- **`TestConnectionAsync()`** to verify cluster connectivity up front instead of discovering a bad config on the first failed produce.
- **`MaxMessageBytes`** to truncate or drop oversized fields instead of failing the produce outright when a message would exceed the broker's `message.max.bytes`.
- Bring your own `IProducer`, or an `AdditionalConfig` for any `librdkafka` setting not otherwise exposed.
- A broker-rejected or undeliverable message throws `ProduceException<TKey,TValue>` from `EmitAsync`, so the pipeline's own sink-failure handling logs it — same as every other sink.
- New sample project `SinkSharp.KafkaSample`, demonstrating every option above against a local Docker broker.
- `DisposeAsync` is now safe to call more than once — only the first call flushes/disposes an owned producer, so a double-dispose no longer throws `ObjectDisposedException` from the underlying Confluent producer.
- New `KafkaSinkAllocationBenchmark` in `SinkSharp.Benchmarks` (`--filter *KafkaSink*`) measuring `EmitAsync` allocation/throughput in isolation (0 properties, 3 properties, with exception, headers off) against a no-op producer — establishing the measured baseline behind the `ArrayPool` evaluation below. Uses its own benchmark-local `[Config]` (262,144 invocations/iteration, 6 warmup iterations) rather than the shared `BenchmarkConfig`, since this benchmark's much lower per-op cost needs both a higher invocation count to clear BenchmarkDotNet's recommended 100ms-per-iteration floor and enough warmup for tiered-JIT/OSR promotion to finish before measurement starts.
- Additional test coverage: `AdditionalConfig`'s own conflicting `Acks` value is correctly overridden by `options.Acks`; a throwing `PartitionKey` delegate propagates cleanly through `EmitAsync` before anything reaches the producer; `DisposeAsync` double-dispose idempotency on an owned producer.
- **Measured and documented: `ArrayPool` evaluated for the serialization path, deliberately not adopted.** Benchmarked allocation (1.28–1.64 KB/event) doesn't justify the complexity at realistic volumes, and pooling has a real lifetime hazard here specifically — the produced `byte[]` is held by `librdkafka` until broker acknowledgement, not until `EmitAsync` returns, so a buffer returned at the wrong point could be reused by a concurrent call while Kafka still holds it. A measured decision for current numbers, not a claim that pooling could never help here — see the Kafka package README's "Allocation: why there's no ArrayPool here" section.
- **Kafka allocation benchmark verified across both target frameworks.** Allocation was identical on net9.0 and net10.0, confirming the measurements in the Kafka package README's allocation table. The benchmark stays in the suite as a regression baseline for this sink's serialization path going forward.
- **`MaxMessageBytes` now accounts for the partition key and headers, not just the JSON value.** Previously only the serialized value was measured against the budget, even though the broker's own `message.max.bytes` counts the whole on-wire message — a non-trivial key or headers-on could push the real message over a budget that looked respected. The key/header sizes are now measured and subtracted from the budget before it's handed to the truncation/property-dropping logic, so the combined message stays under the configured limit. You no longer need to manually reserve headroom for the key/headers — set this to your cluster's actual `message.max.bytes` directly.
- **Fixed a pre-existing `ShrinkToFit` gap, caught by the test for the change above:** the exception text and rendered message were truncated to a fixed 500/200-character floor and never shrunk further, even when still over budget with no structured properties left to drop. That floor was never actually exercised by a budget this tight before — the key/header accounting above is what first produces a value budget small enough to expose it. Both fields now keep shrinking past that floor, down to empty if necessary, so the "truncate/drop rather than fail the produce outright" guarantee holds even for a small `MaxMessageBytes` combined with a sizeable key/headers.
- Seven more first-class `librdkafka` batching/timeout properties, instead of reaching for `AdditionalConfig`: `BatchSize`, `BatchNumMessages`, `QueueBufferingMaxMessages`, `QueueBufferingMaxKbytes`, `SocketTimeout`, `RequestTimeout`, `CompressionLevel`.
- **`OnError` and `OnLog`** — optional hooks into `librdkafka`'s own `SetErrorHandler`/`SetLogHandler`, surfacing asynchronous producer-level errors and internal diagnostics that happen outside any single `EmitAsync` call (a connection dropping, all brokers unreachable, a fatal client-level error) and would otherwise stay invisible until the next failed produce. Both run on a `librdkafka`-managed thread; a throwing callback is caught and discarded rather than crossing into `librdkafka`'s native callback boundary. Not forwarded back through this (or any other) SinkSharp sink automatically, to avoid a recursive logging loop. Ignored when `Producer` is supplied — they're builder callbacks that can only be registered before a producer is built. Deliberately scoped to just these two hooks; custom partitioners, transactions, and Schema Registry-backed serialization remain out of scope for this sink.
- **Declares `ISink.SupportsSafeShutdownRetry = false`** (new in `SinkSharp.Core` 1.2.1). A produce call already handed to `librdkafka` keeps sending to the broker regardless of whether the awaiting .NET code gives up on it — so if `DrainAndStopAsync()` cancels an in-flight `EmitAsync` call during shutdown, that message may already have been sent. Retrying it, which the pipeline's default behavior would otherwise do, risked producing the same event twice; this sink opts out of that retry instead. A shutdown that cancels this sink mid-produce now records an "unconfirmed" sink failure rather than a confirmed duplicate.

### Fixed
- **`trace.id`/`span.id` now populate correctly in the JSON body, and the `PartitionKey` fallback's active-`Activity` trace ID step is fully functional** (requires `SinkSharp.Core` 1.2.1+). Both `Serialize()` and `DefaultPartitionKey` now read the new `LogEvent.TraceId`/`SpanId` — captured correctly on the caller thread by `SinkSharp.Core` — instead of reading `Activity.Current` directly from code that runs on the background drainer thread, where it's no longer valid.

### Notes
- Confluent.Kafka ≥ 2.16.0 required.

---

## [SinkSharp.Core 1.2.0] — 2026-11-29 — Static properties, ambient-property docs, and request-logging middleware

### Added
- **`SinkSharpBuilder.WithProperty(key, value)`** — stamps a fixed key/value pair on every log event (an app name, a region, a deployment slot), without writing a custom `IEnricher`. The value is captured once at registration and never re-evaluated — zero per-event cost beyond the one dictionary write every enricher already performs.
- **`app.UseSinkSharpRequestLogging(opts => ...)`** — logs one structured summary line per HTTP request (method, path, status code, elapsed time). Logged in a `finally` block, so the summary is emitted even when the pipeline throws — the exception is attached to the log event and also rethrown, so existing exception handling still runs. Configurable via `SinkSharpRequestLoggingOptions`: `MessageTemplate`, `GetLevel` (default: `Error` on exception or 5xx, else `Information`), `IncludeQueryInRequestPath` (default `false`), and `EnrichDiagnosticContext` for attaching extra one-off properties (TraceId, UserAgent, etc.) to just the summary event via the existing `BeginScope` mechanism.
- New unit tests for both features (`StaticPropertyEnricherTests`, `RequestLoggingMiddlewareTests`).

### Documentation
- **Documented and tested `ISinkSharpLogger.PushProperty(key, value)` and the standard `ILogger.BeginScope(...)` pattern for ambient properties — no code change.** Both were already implemented (an `AsyncLocal`-backed scope stack, read on the caller thread per log call) but had zero README coverage and zero test coverage prior to this release. See "Ambient properties with PushProperty / BeginScope" in `src/SinkSharp.Core/README.md`.

### Notes
- No breaking changes — safe to upgrade from 1.1.0.

---

## [SinkSharp.Core 1.1.0] — 2026-11-25 — appsettings.json MinimumLevel configuration

### Added
- **`SinkSharpBuilder.ReadFrom(IConfiguration, sectionName = "SinkSharp")`** — binds `MinimumLevel:Default` and `MinimumLevel:Override:<category>` from `appsettings.json` (or any other `IConfiguration` source), so the minimum level most teams actually need to change — turning down framework noise, or bumping one category to `Debug` while debugging an issue — can be adjusted without a redeploy.
- Mixes freely with the existing code-based `MinimumLevel()`/`MinimumLevelFor()` calls — both write into the same category-level dictionary `SinkSharpBuilder` already used, so for any given category, whichever call runs later in the fluent chain wins.
- An unrecognized level name throws `InvalidOperationException` at startup, naming the offending section path and the invalid value, together with the list of valid `LogLevel` names (`Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`, `None`) — a config typo fails fast rather than being silently ignored.
- 11 new unit tests covering `Default` and `Override` individually and combined, a custom section name, an absent section being a safe no-op, both mixing orders (code-after-config and config-after-code), invalid level names for both `Default` and `Override`, and null-argument guards.

### Notes
- **Deliberately scoped to minimum levels only.** This is not a full external-configuration system — sinks, enrichers and sampling remain code-only via the fluent builder, by design. It also does not read the standard ASP.NET Core `Logging:LogLevel` section; SinkSharp's level configuration is entirely separate from that.
- No hot-path or benchmark impact — `ReadFrom()` runs once at startup, before `BuildLogger()`, writing into the same dictionary any other builder call already uses.
- 576 tests passing (288 per TFM, across net9.0 and net10.0).

---

## [SinkSharp.Sinks.OpenTelemetry 1.0.4] — 2026-12-04 — Distributed-trace correlation now reaches every exported log record

### Fixed
- **`OtlpLogRecordBuilder.Build()` now reads `LogEvent.TraceId`/`SpanId` instead of `Activity.Current` directly.** `Activity.Current` is only valid on the thread that started the span, and `Build()` runs on the background drainer thread after that scope has already disposed. `trace.id`/`span.id` are now reliably populated on every exported log record when the caller has an active distributed-trace span. Requires `SinkSharp.Core` 1.2.1+ to take effect.
- `SinkSharp.Sinks.Kafka`'s `KafkaLogSink` received the matching fix in the same release cycle, captured on the caller thread in `SinkSharpLogger.BuildEvent` (`SinkSharp.Core` 1.2.1) as `LogEvent.TraceId`/`SpanId`.

### Notes
- No wire-format or public API change on this package's side — same attribute keys (`trace.id`/`span.id`), now populated consistently.

---

## [SinkSharp.Sinks.OpenTelemetry 1.0.3] — 2026-11-26 — Fewer allocations in the OTLP Protobuf writer

### Changed
- The internal Protobuf writer (`ProtoWriter`) now builds each message — `ResourceLogs`, `ScopeLogs`, `LogRecord`, `KeyValue`, `AnyValue` — in a buffer rented from `ArrayPool<byte>`, replacing a `List<byte>` that was materialized to a throwaway `byte[]` at every level of the nested-message tree. A nested message is now embedded by copying the child writer's bytes directly into the parent once (instead of a `ToArray()` copy followed by an `AddRange()` copy), and strings are UTF-8-encoded directly into the buffer instead of through an intermediate per-string `byte[]`.
- No wire-format or public API change — `OtlpLogSink` and `OtlpLogSinkOptions` are unaffected, and the bytes placed on the wire are identical to before.

### Verified
- Against Grafana Loki, with the real `SinkSharp.OpenTelemetrySample`: both an Info-level record (`severity_number: 9` / `severity_text: INFO`) and an Error-level record (`severity_number: 17` / `severity_text: ERROR`) round-tripped correctly, with body text and all attributes (`AppName`, `Environment`, `MachineName`, `code.namespace`, `service.name`, `service.version`, etc.) intact.
- 576 tests passing (288 per TFM, across net9.0 and net10.0).

---

## [SinkSharp.Core 1.0.11] — 2026-11-23 — Shutdown-drain correctness, queue concurrency fixes, and hardening

### Fixed
- **Capacity is now a single global budget shared across all stripes**, gating every write against the FULL configured capacity instead of splitting an even slice (`capacity / stripeCount`) to each stripe. Whichever stripe(s) actually receive traffic — which under the .NET ThreadPool's gradual thread growth can be far fewer than `stripeCount` during a burst — can now draw on the whole configured budget rather than hitting an individual 1/N-sized limit while other stripes sit on unused capacity. Verified via `EndToEndDurabilityBenchmark`: a 16-stripe queue under 32 producers, which previously used only 4-5 stripes in practice and dropped 500-5,500 events despite nowhere near exhausting total configured capacity, now shows zero drops across Producers=1/8/32 on both a 2-logical-core CI runner and a 20-logical-core workstation.
- **Dropped events are now returned to the internal object pool for reuse** instead of becoming GC garbage — this matters most under heavy concurrent load, where returning the event keeps the pool doing its job instead of being forced to allocate fresh instances.
- **Shutdown drains the rest of a batch without per-event exceptions.** `LogPipeline.ProcessAsync()` now substitutes `CancellationToken.None` immediately when cancellation has already fired before the call even starts, instead of throwing and catching an `OperationCanceledException` per event. Previously, every event after the first one in a post-shutdown drain batch hit the same already-cancelled token and threw individually.
- **Stripe assignment now spreads threads evenly.** Stripe assignment changed from `Thread.CurrentThread.ManagedThreadId % stripeCount` to round-robin assignment cached per thread, so a stripe isn't handed to a second thread until every other stripe has already been claimed once. Still exactly one stripe per thread for the queue's lifetime — the property that gives a thread's own sequential log calls their in-order delivery guarantee.
- **Concurrent throughput improved on low-core machines by removing the parallel "rescue queue"** (a `ConcurrentQueue` mirroring every enqueued event, kept only so `DrainAndStopAsync` could recover events after a cancelled drain loop). Confirmed against the BCL source that it was never actually needed — `BoundedChannelReader.TryRead` already checks the channel's real contents directly, and cancelling a read never touches items already buffered. Removing the mirror eliminates a second write and a second set of atomics on every single `Enqueue()` call. The improvement is measured, not just theoretical: on a 2-logical-core CI runner, `AsyncWrapperConcurrencyBenchmark`'s drop rate at 32 concurrent producers fell from roughly 25% to under 2% — the extra per-event write had been stealing cycles from the one drain loop a 2-core box can't spare.
- `AsyncLogQueue.DrainAndStopAsync()` now delivers every event exactly once, even when the drain's shutdown cancellation lands mid-flight — across both a single-sink pipeline and a multi-sink fan-out, including when a fast sink (e.g. the console sink) and a slower sink (e.g. a webhook HTTP call) are wired to the same event and the slower one is still in flight when shutdown cancellation fires.
- `LogPipeline.ProcessAsync()` awaits each sink's task individually instead of `Task.WhenAll`, and retries — with `CancellationToken.None` — only the sink(s) that were genuinely cut short by cancellation. A sink that already completed, fast or slow, is never invoked again for that event.

### Changed
- **Now multi-targets `net10.0` and `net9.0`** (previously `net9.0` only). .NET 9 reached end of support on 2026-11-10; .NET 10 is the current LTS (supported through November 2028). Multi-targeting means this package keeps installing cleanly for projects still on .NET 9 while also building a native `net10.0` assembly for projects that have moved — a single-TFM bump to `net10.0` would have broken installation for every `net9.0` consumer outright, since NuGet only allows a package to be consumed by an equal-or-newer target framework, never an older one. All other SinkSharp packages (Sinks.*, Dashboard, Dashboard.Redis, Enrichers.Azure), the test projects, every sample under `samples/`, and the benchmark project move to the same `net10.0;net9.0` pair in this release. One usage note: multi-targeting an *executable* project (a sample, or the benchmark harness) means `dotnet run` alone no longer picks a framework automatically — it now needs `dotnet run -f net10.0` (or `-f net9.0`). Updated in `samples/README.md` and `benchmarks/README.md`; if you had `dotnet run` scripted or memorized for a sample, add `-f net10.0`.
- On machines with 2 or fewer logical cores, the queue now uses a single stripe instead of attempting to stripe at all — avoiding pure drain-loop coordination overhead (a second `ReadAllAsync` loop, a second set of atomic counters) that bought no real parallelism payoff on that little hardware. Confirmed via `AsyncWrapperConcurrencyBenchmark` on a 2-core CI runner. No behavior change on any machine with 3+ cores.
- `QueueCapacity` is now a single shared budget across all stripes rather than being divided evenly per stripe (a direct consequence of the capacity fix above). If you were previously sizing `QueueCapacity` with 2-5x headroom for extra safety margin, that's no longer necessary — size it to your actual expected peak burst.

### Added
- Regression tests covering a fast sink alongside a slow, cancellable sink sharing a fan-out during drain (`DrainAndStopAsync_CancelsMidFanOut_DeliversEveryEventExactlyOnceToEverySink`), a single-sink pipeline with an event still in flight at shutdown (`DrainAndStopAsync_CancelsMidSingleSink_NeverLosesTheInFlightEvent`), and two tests covering recovery of events still sitting in the channel (not yet dequeued) at shutdown, for both non-critical and critical channels — every event reaches every sink exactly once, with no exceptions.

---

## [SinkSharp.Sinks.Slack 1.0.0] — 2026-11-22 — Initial release

### Added
- `SlackWebhookSink` — posts log events to a Slack channel via an Incoming Webhook URL. No OAuth app, no bot token.
- Block Kit message: level badge, rendered message, a fields row (category, UTC timestamp, correlation ID when present), and the exception as a code block.
- Message text falls back to the raw message template if `RenderedMessage` hasn't been populated yet (only relevant if the sink is driven outside the standard pipeline), so every message posted to Slack is always meaningful.
- JSON payload no longer `\uXXXX`-escapes emoji and non-ASCII punctuation (e.g. "…") — Slack decodes both forms identically, this is purely for readable logs/network captures while debugging.
- One retry with short back-off (300ms, 600ms, …) on a transient failure, configurable via `MaxRetries`; a persistent failure throws so the pipeline's own sink-failure handling logs and counts it, the same as any other sink.
- Short default HTTP timeout (5s) so a hung webhook call doesn't stall that event's sink fan-out. `SlackWebhookSinkOptions.HttpClient` lets you bring your own (e.g. from `IHttpClientFactory`).
- Intended as a push alerting channel alongside the Dashboard's pull model — pair it with a per-sink minimum level (usually `LogLevel.Error`) so only what someone needs to see right now reaches the channel.

---

## [SinkSharp.Sinks.MicrosoftTeams 1.0.0] — 2026-11-22 — Initial release

### Added
- `TeamsWebhookSink` — posts log events to a Microsoft Teams channel as an Adaptive Card, via a channel Workflow webhook, today's supported way to post into a channel.
- Card: level badge, rendered message, a fact set (category, UTC timestamp, correlation ID when present), and the exception as a monospace block.
- Message text falls back to the raw message template if `RenderedMessage` hasn't been populated yet (only relevant if the sink is driven outside the standard pipeline), so every card posted to Teams is always meaningful.
- JSON payload no longer `\uXXXX`-escapes emoji and non-ASCII punctuation (e.g. "…") — Teams decodes both forms identically, this is purely for readable logs/network captures while debugging.
- Same retry, timeout and `HttpClient` override behaviour as `SinkSharp.Sinks.Slack` — see above.

---

## [SinkSharp.Sinks.Dashboard 1.1.0] — 2026-11-16 — History store, Load older, resilient live stream

### Security
- **Token mode covers the live stream.** `UseToken()` now validates the SignalR connection as well as the stats and history endpoints. Bearer, Basic and IP-allowlist modes are unchanged. Recommended upgrade for everyone using `UseToken()`.

### Added
- **Pluggable history store** — `IDashboardHistoryStore`. The in-memory buffer is the default, so existing setups work as they are. `SinkSharp.Sinks.Dashboard.Redis` adds Redis Streams for history shared across pods and preserved across restarts.
- **Load older** — pages older events in from the history store; the active level, search and correlation filters are applied on the server.
- **`GET {dashboard}/history`** — paging endpoint (`cursor`, `count`, `level`, `q`, `corr`, `from`, `to`), protected the same way as the hub and stats.
- **`GET {dashboard}/health`** and `AddSinkSharpDashboardHealthCheck()` — a reachability check for the configured history store, for monitoring and uptime probes independent of whether a dashboard happens to be open.
- `DashboardOptions.ShowDashboardRequests()`; `DashboardOptions.ConfigureCatchUpPolling(intervalMs, count)`; `DashboardServer.HistoryStore`; stats include `historyStore` and `historyPersistent`.
- `IDashboardHistoryStore.TotalWritten`/`TotalDropped` (nullable, default `null`) — `/stats` and `/health` now report `historyTotalWritten`/`historyTotalDropped` for any store that tracks them.

### Improved
- **Non-blocking live stream** — events are pushed to browsers without holding the logging pipeline, so every other sink keeps its pace whatever the state of the Redis backplane.
- **Always-available dashboard** — while a backplane or history store is temporarily out of reach, the dashboard shows the pod's own recent events, says so plainly in the footer, and reconnects by itself with a gentle back-off (2 s up to 30 s). New events keep appearing on their own too, via a history poll while degraded — a manual refresh is never required.
- **Clean reconnects** — replayed events are de-duplicated and the list stays in time order.
- **Chronological list** — events are ordered by timestamp, including when several pods interleave.
- **Focused view** — below Warning, the dashboard leaves out its own traffic: requests to its endpoints, and SignalR, WebSocket and Kestrel connection logs. Other sinks receive everything. `o.ShowDashboardRequests()` includes it.
- **Event IDs** are unique across pods and restarts (`<instance>-<sequence>`).
- **Startup line** prints the bound address.

---

## [SinkSharp.Sinks.Dashboard.Redis 1.0.0] — 2026-11-16 — Initial release

### Added
- `RedisStreamHistoryStore` — dashboard history in a Redis Stream, shared by every pod that uses the same `StreamKey`, preserved across restarts and deployments.
- `AddSinkSharpDashboardRedisStreams()` for history; `AddSinkSharpDashboardRedis(sink, signalR, streams)` for the SignalR backplane plus history in one call.
- Non-blocking writes: events are queued and written in pipelined batches on a background task.
- Retention by age (`RetentionDays`, Redis 6.2+ or Valkey) and by count (`MaxLength`, default 100,000, any Redis 5.0+).
- `PingAsync()` — a real Redis round-trip with its own short timeout, backing the dashboard's `/health` endpoint and `AddSinkSharpDashboardHealthCheck()`.
- `TotalWritten`/`TotalDropped` implement the new `IDashboardHistoryStore` counters, so `/stats` and `/health` show real write/drop totals for this store instead of `null`.
- Resilient to Redis interruptions: logging and the live stream continue, the dashboard serves each pod's recent events, and shared history resumes automatically.
- Requires `SinkSharp.Sinks.Dashboard` 1.1.0 or later.

---

## [SinkSharp.Core 1.0.10] — 2026-11-13 — Dependency updates

### Changed
- `Microsoft.Extensions.Logging.Abstractions` updated to 10.0.15
- `Microsoft.Extensions.Hosting.Abstractions` updated to 10.0.15
- `Microsoft.Extensions.DependencyInjection.Abstractions` updated to 10.0.15
- `Microsoft.Extensions.Diagnostics.HealthChecks` updated to 10.0.15
- `Microsoft.Extensions.ObjectPool` updated to 10.0.15
- `System.Threading.Channels` updated to 10.0.15
- `Microsoft.AspNetCore.Http.Abstractions` updated to 2.3.14
- All existing functionality unchanged — safe to upgrade from 1.0.9

---

## [SinkSharp.Sinks.OpenTelemetry 1.0.1] — 2026-11-13 — Wire format fix

### Fixed
- **OTLP binary Protobuf field numbers** corrected to match current `opentelemetry-proto` specification: `severity_number = field 2`, `severity_text = field 3` (field 4 is reserved). Previously used wrong field numbers which caused `wrong wireType = 0 for field SeverityText` errors on all OTLP backends including Grafana Loki, Jaeger, and OTel Collector.
- **gRPC HTTP/2 transport** for plain `http://` endpoints: added `EnableMultipleHttp2Connections = true` to `SocketsHttpHandler` and `HttpVersionPolicy.RequestVersionOrHigher` to the gRPC `HttpRequestMessage`. Without these, .NET downgrades to HTTP/1.1 on non-TLS connections and gRPC fails with a connection error.

### Changed
- Removed `Google.Protobuf` direct package dependency. The Protobuf wire format is now implemented via `ProtoWriter` — a lightweight manual varint encoder. This reduces the dependency surface and eliminates version-specific API behaviour differences in `CodedOutputStream`.

### Verified
- Grafana Loki 3.4.1 — log lines, structured metadata, PII masking, `service_name` and `deployment_environment` labels ✅
- Jaeger 1.65.0 — HTTP request spans, span events, error spans ✅
- OTel Collector 0.164.0 — gRPC ingestion on port 4317 ✅

---

## [1.0.9] — 2026-10-27 — v1.1 feature release

### Added — SinkSharp.Core 1.0.9
- **Pluggable sampling** — `ISampler` interface + `PercentageSampler` implementation. Probabilistically drops Debug / Info / Trace events before enqueue. Warning / Error / Critical are never sampled — always pass through. ~2 ns overhead per `IsEnabled()` call via `Random.Shared` (thread-local, zero contention).
  - `.WithSampling(new SamplingOptions { [LogLevel.Debug] = 0.10 })` — dictionary form, per-level rates
  - `.WithSampling(rate: 0.10, maxLevel: LogLevel.Debug)` — simple single-level overload
  - `.WithSampling(ISampler)` — custom sampler implementation
- **`WithUserContext()` fluent overloads** — two new builder overloads that do not require an `IHttpContextAccessor` argument at builder time (accessor resolved from DI after container is built):
  - `.WithUserContext()` — default claims: `sub` → `UserId`, `name` → `UserName`, `role` → `UserRole`
  - `.WithUserContext(claims: ["userId", "personaId", "solutionName"])` — custom JWT claim types
- **Dashboard property filter UI** — `Props` button in toolbar opens a panel to filter visible events by any structured property key/value. Dynamic key dropdown built from events in the current buffer. Multiple filters AND-ed with existing level/text/time filters. Filter badges with individual remove.
- **Dashboard log bookmarking / pinning** — 🔖 button per row pins the event to a sticky `Pinned` section above the log list. Max 10 pins; oldest auto-dropped when limit reached. Cleared on `Clear All` and on page refresh.

### Fixed — SinkSharp.Core 1.0.9
- **`WithUserContext()` custom claims ignored** — `SinkSharpEnricherStartupService` previously hardcoded `sub`, `name`, `role` regardless of the claims configured in `AddSinkSharpUserContext(claims: [...])` or `.WithUserContext(claims: [...])`. Now delegates to the registered `UserContextEnricher` singleton via a new `DirectBag` per-invocation `IPropertyBag` — thread-safe, no shared state.
- **`SinkSharpBuilderTests` parallel test isolation** — static `_runtimeLevel` leaked between `DynamicLevelTests` and `SinkSharpBuilderTests` when xunit.v3 ran them in parallel. Added `IDisposable` with constructor + `Dispose()` reset in `SinkSharpBuilderTests`.

### Test suite — 1.0.9
- 240 tests, all passing (was 230 before this release)
- New: `SamplingTests` — 7 tests covering rate=0/1/0.5 statistical distribution, Warning bypass, multi-level `SamplingOptions`, custom `ISampler`, invalid rate validation

---

## [SinkSharp.Sinks.Dashboard 1.0.5] — 2026-10-27

### Added
- **Property filter panel** — `Props` toolbar button opens a panel to filter visible events by any structured property key/value. Dynamic key dropdown built from events in the current buffer. Multiple filters AND-ed with existing level/text/time filters. Filter badges with individual remove.
- **Log event bookmarking / pinning** — 🔖 button per row pins the event to a sticky `Pinned` section above the log list. Max 10 pins; oldest auto-dropped when limit reached. Cleared on `Clear All` and page refresh.
- **`📌 Only` toolbar button** — filters the main log list to show only pinned events (non-pinned rows faded to 18% opacity for context). Auto-disables when last pin is removed. Works independently of the Pinned view.
- **`⊞ Pinned` toolbar button** — opens a full-screen dedicated Pinned view that replaces the log list. Sticky header with pin count, `Unpin all`, and `← Back to logs`. Each row shows level badge, timestamp, full message, category, and unpin button. Clicking any row opens the detail panel. Auto-closes when last pin is removed. Clicking `⊞ Pinned` again closes and returns to the log list.
- Both pinned toolbar buttons start disabled and activate as soon as the first event is pinned.

---

## [SinkSharp.Sinks.OpenTelemetry 1.0.1] — 2026-11-10 — Dependency updates

### Changed
- `Google.Protobuf` updated from 3.30.1 to 3.36.2
- `OpenTelemetry.Extensions.Hosting` updated from 1.9.0 to 1.20.1

---

## [SinkSharp.Sinks.OpenTelemetry 1.0.0] — 2026-11-03 — Initial release

### Added
- **`OtlpLogSink`** — SinkSharp `ISink` that exports fully-enriched, PII-masked log events to any OpenTelemetry-compatible backend via binary Protobuf OTLP. Receives events from the SinkSharp drainer thread after all enrichers have run — PII is masked in-process before any data reaches the OTLP endpoint.
- **`OtlpLogSinkOptions`** — unified configuration for endpoint, protocol, API key headers, service name/version/environment, batch size, flush interval, export timeout, and retry count. One config object shared between `OtlpLogSink` and `AddSinkSharpTracing`.
- **`OtlpProtocol` enum** — `Grpc` (binary Protobuf over HTTP/2, port 4317) and `HttpProtobuf` (binary Protobuf over HTTP/1.1, port 4318).
- **`AddSinkSharpTracing()`** — registers OpenTelemetry distributed tracing via a `configureTracing` callback. Caller adds instrumentation libraries (AspNetCore, HttpClient, SqlClient) and the OTLP trace exporter — keeping the package independent of specific instrumentation packages.
- **`OtlpSuppressingHandler`** — `DelegatingHandler` that suppresses `Activity.Current` during each OTLP export call, preventing `AddHttpClientInstrumentation` from creating child spans for the sink's own export requests.
- **Binary Protobuf wire format** — implemented from scratch using `Google.Protobuf` primitives (`CodedOutputStream`, `WireFormat`, `ByteString`). No third-party proto package required.
  - gRPC path: Protobuf bytes wrapped in 5-byte gRPC frame (`Content-Type: application/grpc+proto`, HTTP/2)
  - HTTP path: raw Protobuf bytes (`Content-Type: application/x-protobuf`, POST to `/v1/logs`)
- **LogEvent → OTel LogRecord mapping** per the OTel Log Data Model specification:
  `SeverityNumber`, `SeverityText`, `Body`, `log.record.original`, `code.namespace`,
  `correlation.id`, `trace.id`, `span.id`, `exception.type`, `exception.message`, `exception.stacktrace`
- **Batching** — configurable `BatchSize` (default 512) and `FlushInterval` (default 5 seconds). Error and Critical events flush immediately.
- **Retry with exponential back-off** — 1s → 2s → 4s on transient failures (429, 503, network errors). Non-transient failures (400, 401, 403) are reported and dropped.
- **Graceful shutdown drain** — `DisposeAsync` flushes remaining buffered events before exit. Zero events lost at graceful shutdown.
- **`NOTICE.txt`** — Apache 2.0 attribution for opentelemetry-proto wire format specification bundled in the NuGet package.

### Verified backends
- Grafana Loki — all log levels, structured metadata, PII masking confirmed ✅
- Jaeger — HTTP request spans, span events in Logs tab, error spans confirmed ✅
- OTel Collector → Loki + Jaeger (Grafana profile) confirmed ✅

### Sample project
- `samples/SinkSharp.OpenTelemetrySample` — complete working sample with Docker Compose for Jaeger and Grafana + Loki + OTel Collector profiles. Demonstrates all endpoints, PII masking, span events, error recording.

### Dependencies
- `Google.Protobuf` 3.30.1
- `Grpc.Net.Client` 2.67.0
- `OpenTelemetry.Extensions.Hosting` 1.9.0

---

## [1.0.8] — 2026-10-25 — Correctness fixes

### Fixed
- **Data race in LogPipeline** (`_taskBuffer` field shared across concurrent drainer stripes when 2+ sinks configured) — each `ProcessAsync` call now rents a `Task[]` from `ArrayPool<Task>.Shared` and returns it in `finally`
- **Sink exception killed drainer stripe permanently** — per-sink `try/catch` around `EmitAsync`; all non-OCE exceptions increment `SinkFailureCount` and write to stderr; drainer continues; pool return in outer `finally`
- **Pool leak on sink exception** — `ReturnToPool()` moved to outer `finally` block, fires even if every sink throws
- **`TotalDropped` counter always returned 0** — `BoundedChannel.TryWrite` with `DropOldest` always returns `true`; drop detection replaced with atomic per-stripe occupancy counter (`_stripeOccupancy`); race-free under 32 concurrent producers
- **Critical drainer `IndexOutOfRangeException`** — `stripeIdx: _stripeCount` (e.g. 8 on 8-core) caused silent fault on `_rescueQueues[8]` (indices 0–7 only); fixed to `stripeIdx: -1` sentinel; Error/Critical events now correctly drained at shutdown
- **Shutdown race** — replaced plain `_disposed int` with state machine (`StateAccepting=0 / StateDraining=1 / StateStopped=2`) using `Interlocked.CompareExchange`; late producers enqueue safely; `DisposeAsync` is idempotent
- **Category prefix filter false match** — `MinimumLevelFor("Microsoft")` previously matched `"MicrosoftExtra"`; now requires exact match or dot boundary

### Added
- `SinkSharpLogger.ClearCallerCaptures()` — clears static HTTP-context enricher registrations between test instances
- `AsyncLogQueue.SinkFailureCount` — observable counter for sink errors without crashing the drainer
- Benchmark suite: `EndToEndDurabilityBenchmark` now asserts `Processed == Enqueued - Dropped` for all 9 producer/sink combinations

### Test suite
- 230 tests, all passing (was 227 before this release)

---

## [SinkSharp.Sinks.Dashboard 1.0.4] — 2026-10-25

### Fixed
- Dashboard in Worker Service and Console App no longer fails to connect — `DashboardServer` was missing `DashboardTokenStore` DI registration
- Dashboard page now loads with the correct auth mode in Worker Service / Console App — `__AUTH_MODE__` placeholder not replaced at server startup
- CSV export renders special characters and non-ASCII text correctly — UTF-8 BOM added

---

## [SinkSharp.Sinks.NATS 1.0.1] — 2026-12-28 — Native AOT support

### Added
- **Works in Native AOT–published apps.** JSON is written directly with `Utf8JsonWriter`, with every numeric type going through its own native overload (`byte` through `decimal`) for full precision on high-precision `decimal` properties.
- Output format and the `ShrinkToFit` oversized-payload truncate/drop behavior are unchanged.

## [SinkSharp.Sinks.Kafka 1.0.2] — 2026-12-28 — Native AOT support

### Added
- **Works in Native AOT–published apps.** `Serialize()` and `ShrinkToFit()` build JSON directly with `Utf8JsonWriter`, with every numeric type going through its own native overload for full precision on high-precision `decimal` properties.
- Output format, partition-key selection, and `ShrinkToFit` truncate/drop behavior are unchanged.

## [SinkSharp.Sinks.File 1.0.3] — 2026-12-28 — Native AOT support

### Added
- **Works in Native AOT–published apps.** `Serialize()` writes JSON directly with `Utf8JsonWriter`, switching on each property value's runtime type (`string`, numeric types, `bool`, `DateTime`/`DateTimeOffset`, `Guid`, `TimeSpan`, `Enum`, `IEnumerable`, with `ToString()` as the final fallback), with every numeric type going through its own native overload for full precision on high-precision `decimal` properties.
- Output format (the `@t`/`@l`/`@mt`/`@m`/`@i`/`@cat`/`@x`/`@xt` CLEF-style field names, one JSON object per line) is unchanged.
- `SinkSharp.Sinks.Kafka` and `SinkSharp.Sinks.NATS` ship the same Native AOT support in this release — see `SinkSharp.Sinks.Kafka 1.0.2` and `SinkSharp.Sinks.NATS 1.0.1` below.

## [SinkSharp.Sinks.File 1.0.2] — 2026-10-25
- README updated with Core 1.0.8 compatibility note. No functional changes.

---

## [1.0.7] — 2026-10-22

### Fixed
- Event delivery guaranteed at all producer counts — `DrainAndStopAsync()` now awaits all drainer tasks before returning
- Lock contention eliminated from hot path — `_enrichers` and `_callerCaptures` replaced with volatile int count fields written once at startup

---

## [1.0.6] — 2026-10-20

### Added
- `AddSinkSharpRequestId()` — stamps `RequestId` from `HttpContext.TraceIdentifier` on every HTTP request event; requires `AddHttpContextAccessor()`
- `AddSinkSharpUserContext()` — stamps `UserId` (sub), `UserName` (name), `UserRole` (role) from JWT claims; silently skips anonymous/unauthenticated requests; requires `AddHttpContextAccessor()`
- `AddSinkSharpRequestPath()` — stamps `HttpMethod` + `RequestPath` on every HTTP request event; requires `AddHttpContextAccessor()`
- `AddSinkSharpElapsedTime()` — stamps `ElapsedMs` since request start; reads `Stopwatch` from `HttpContext.Items` set by `app.UseSinkSharp()`; requires `AddHttpContextAccessor()`
- `SetGlobalLevel()` / `GetGlobalLevel()` on `SinkSharpLoggerFactory` — change minimum log level at runtime without restart

---

## [1.0.5] — 2026-10-18

### Added
- `WriteTo(sink, minLevel)` — per-sink minimum level; `WithDashboard(out sink, minLevel)` overload
- `WithMachineName()` — standalone MachineName enricher without AppName/Environment labels
- `.Filter(predicate)` — drops events before enqueue; zero allocation for filtered events (returned to pool immediately)
- `.WithEnricher(enricher, when: predicate)` — conditional enrichment; predicate receives the `LogEvent`; typical use: level gate or category prefix
- `app.UseSinkSharp()` — `SinkSharpCorrelationMiddleware`: reads `X-Correlation-Id` header, generates 12-char ID if missing, sets `CorrelationContext` (`AsyncLocal`), starts `Stopwatch` in `HttpContext.Items` for `WithElapsedTime`, writes `X-Correlation-Id` response header
- Dashboard: Copy correlation ID to clipboard (⧉ button in detail panel)
- Dashboard: Shareable URL with active filters — hash encodes level/service/corr filters
- Dashboard: Regex search toggle — `.* ` button in search bar
- Dashboard: Reconnect indicator — shows retry count during SignalR reconnect
- Dashboard: Buffer capacity display in stats bar

---

## [1.0.4] — 2026-10-15

### Fixed
- `DisposeAsync()` is now idempotent — double-dispose no longer throws `ObjectDisposedException`; uses `Volatile.Read` + `Interlocked.Exchange` guard
- Phone number PII masking regex corrected — `(555) 123-4567` format now matched correctly

---

## [1.0.1] — 2026-10-12

### Fixed
- Email PII masking regex corrected for edge cases (subdomains, plus-addressing)

---

## [1.0.0] — 2026-10-10

### Initial release
- Striped async channel queue — 1 `BoundedChannel` per logical CPU (max 16); bounded `DropOldest` for Info/Debug/Warn; unbounded for Error/Critical
- `ISink`, `IEnricher`, `IFormatter` abstractions — full extensibility
- MEL `ILogger<T>` and `ILoggerFactory` compatible — zero changes to existing log call sites
- `LogEvent` object pool — reduces GC pressure under sustained load
- `MessageTemplate` parsing and caching — zero repeated parse cost
- `CorrelationIdEnricher` — `AsyncLocal<string?>` propagation
- `EnvironmentEnricher` — stamps `AppName`, `Environment`, `MachineName` at startup
- `PiiMaskingEnricher` — email, credit card (16-digit), SSN, phone (compiled regex)
- `AzureContextEnricher` (`SinkSharp.Enrichers.Azure`) — reads 8 Azure/AKS env vars once at startup; zero per-event cost
- `ColoredConsoleSink` — level-coloured structured output
- `RollingFileSink` — daily JSONL/CLEF rolling files
- `DashboardSink` — SignalR real-time stream, 500-event circular buffer replay
- `SinkSharpHealthCheck` — Healthy/Degraded/Unhealthy based on drop rate and queue pressure
- `SinkSharpBuilder` — fluent builder, no DI required
