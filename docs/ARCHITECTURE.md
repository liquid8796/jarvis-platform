# Architecture decisions · 1.0.103

## 1.0.103 synchronized permanent session deletion (current)

Protected application-session handles are stateless Data Protection claims, so deleting only the Agent's local row was insufficient: the server could still resolve an old handle and attempt to route it. Permanent deletion now uses monotonic tombstones at both boundaries. In one local SQLite transaction the Agent inserts `deleted_agent_sessions(owner,device,session,deleted_ms)` and deletes the session row, whose mailbox events cascade. All admission paths check the tombstone before open/get/dispatch, so the same `js_...` identity cannot be resurrected after restart.

The additive `application-session-deletion-sync-v1` capability carries bounded `session.deletions.changed` pages. Payload rows contain only session ID and deletion time. The server attaches owner/device from the authenticated `AgentPeer`, validates the full page before opening a transaction, upserts schema-v3 `ApplicationSessionTombstones`, and checks the index after protected-handle validation but before dispatch. Malformed pages are rejected as protocol errors and close only that Agent connection without partial tombstone writes. This makes revocation effective while the Agent is offline and prevents payload-based cross-owner/device deletion. Replays are idempotent and monotonic; the Agent replays every local tombstone on reconnect instead of depending on an acknowledgement cursor.

Tombstones are retained indefinitely because version-2 handles have no absolute expiry. Deleting an enrolled device cascades its server tombstones. Older peers omit the capability and continue their previous behavior; a new Agent keeps local tombstones until a capable server is available. **Stop work**, terminal **close**, and permanent **delete** remain distinct lifecycle states.

## 1.0.76 interactive cancellation and durable session handles (current)

Interactive desktop ownership now follows the remote call lifetime for both `browser` and `computer` categories. `ToolExecutionResources.ReleaseCallLeaseOnCancellation(...)` keeps this policy explicit: the acquired call-owned resource reference is wrapped in `CancellationBoundResourceLease`, whose cancellation callback queues release outside the token callback. This closes the `computer.request_access` gap where a timed-out grant/permission dialog could continue unwinding while still holding the shared `desktop` resource and leave a subsequent browser action queued. Filesystem, shell and process leases retain their existing completion/retention behavior, and retained process-job references are unaffected.

Application-session handles are correlation capabilities rather than standalone authorization, so their lifetime follows the underlying Agent session instead of an absolute wall-clock expiry. New handles carry claims version 2 and no `ExpiresAt`; resolution continues to require valid data protection, authenticated owner equality, enrolled-device equality and a valid `js_...` session identity. Since 1.0.103, server-side deletion tombstones are checked before dispatch and the Agent still performs its own open/closed/deleted check. The server deliberately accepts legacy claims version 1 without enforcing the old expiry timestamp only while the referenced session remains valid. OAuth/access-token lifetime, device authorization, Arm/Pause, local tool approval, per-call deadlines, explicit session close and permanent delete remain separate enforcement boundaries.

## 1.0.75 browser companion build closure

Desktop and CLI now carry non-assembly project references to `Jarvis.Agent.BrowserService` and `Jarvis.Agent.BrowserHost`. These references exist for MSBuild ordering only: the Agent entry point does not link either executable assembly. After a normal project `Build`, a shared target copies the browser-service app files into the Agent output root and the native-host app files into `browser/`, then removes any transitive root-level `jarvis-browser-host.*` artifacts. This makes ordinary `bin/<Configuration>/net10.0-windows` output obey the same runtime layout expected by browser registration instead of relying on `scripts/Build.ps1` packaging.

The official release script still owns self-contained win-x64 packaging. It publishes the native host independently under `browser/` and validates the final output. `Verify-AgentOutput.ps1` now also rejects a root-level native host, so an accidental transitive copy cannot silently become a second registration candidate.

## 1.0.74 cancelled-call resource reclamation

Browser calls now wrap the coordinator lease in a call-cancellation-bound reference after resource admission. Stopping/cancelling a session, cancelling the call, or losing its owning connection therefore releases that call-owned browser lease promptly even when the underlying browser task is slow to unwind. Cancellation-triggered release is queued outside the token callback so a bulk stop/revocation can first cancel sibling calls rather than re-entrantly waking one while the cancellation sweep is still in progress. This is especially important for Chrome operations that claim both `browser|<isolation-scope>` and the shared `desktop`: a stale call from an old session can no longer keep a newer session queued after cancellation.

The fail-safe is intentionally browser-only. Filesystem, shell and process resource lifetimes retain their prior semantics, including explicit `RetainResources()` references for long-running owned process jobs. Queue fairness and the existing per-session browser/runtime isolation remain unchanged.

## 1.0.73 native-host lifecycle hardening

The native-messaging relay is intentionally process-ephemeral: either Chrome stdin ending or the browser-service pipe ending terminates the relay. The extension-to-service pump therefore runs independently from the service-to-extension pump and the host waits for whichever side closes first. A browser-service restart can no longer leave the host blocked indefinitely on idle Chrome stdin; process exit closes the native port so extension 1.3.0 reconnects through its normal backoff to the new service instance.

## 1.0.71 browser runtime isolation and rendered-verification architecture

Browser execution is now outside the Desktop/CLI Agent process. `ToolInventory` publishes the existing `browser.*` descriptors and `SessionBrowserToolSet` remains the compatibility adapter, but execution crosses `JarvisAgent-browser-service-v1` to `jarvis-browser-service.exe`. That service owns `BrowserBridge`, browser connection selection, application-session/tab ownership, browser observation state and per-family tool suites. Chrome/Edge native messaging is a second boundary: the browser starts the minimal `jarvis-browser-host.exe`, which relays framed native-messaging bytes to `JarvisAgent-browser-extension-v2`. A browser crash/host restart therefore does not embed browser runtime state back into the Agent process.

Browser requests carry an explicit runtime context: call ID, optional application-session ID, isolation scope, workspace roots, local permission result and browser family. `auto` routes loopback targets to `dev`; `dev` launches Chrome/Edge with a Jarvis-owned profile plus only the unpacked Jarvis extension. `chrome`/`edge` require a matching ready external browser; `extension` selects a ready non-dev external connection and cannot inherit a previously selected dev browser. Existing tool IDs and argument schemas remain backward compatible except for the optional `browserFamily` routing field.

The extension/runtime contract is versioned independently from MCP. Extension 1.3.0 sends browser protocol 2, native-host protocol 2, capability names, browser family and a persistent extension instance ID. `BrowserBridge` marks older peers non-ready; the Agent↔service pipe has its own protocol-1 handshake and capability set. Packaging keeps `jarvis-browser-service.exe` in each Desktop/CLI publish root so it shares the Agent's already-validated self-contained runtime and dependency set, while the independently self-contained native host lives under `browser/jarvis-browser-host.exe`; package verification requires both boundaries.

Rendered frontend verification is now deterministic Core behavior for `AUTONOMOUS` frontend tasks, not merely prompt policy. The host discovers a loopback rendered target from the goal/steps/artifacts and invokes the normal guarded browser tools using `browserFamily=dev` to collect target identity, accessibility DOM, framework-overlay status, console errors, screenshot and a browser input/post-state observation. Visual work additionally checks desktop/mobile viewport sizes, horizontal overflow and a structural visual-fidelity baseline. `FrontendVerificationGate` runs even when `_agentic` is null, so missing browser readiness, target identity or evidence prevents `COMPLETED`. If a goal explicitly asks for Figma/pixel-perfect/reference-image parity, structural checks intentionally do not manufacture semantic reference-comparison evidence; an agentic verifier must still supply that proof.

## 1.0.65 prompt-continuity architecture (historical release contract)

MCP transport remains stateless, and ordinary calls no longer depend on an opaque application-session handle surviving in model context. `McpGateway` validates an explicit handle when present; otherwise ordinary tools and `agent_task_*` receive a fresh `call_<random>` execution ID. The agent never persists that call ID as a chat session. Stateful local components that need cross-call continuity derive a stable `anon_<hash>` isolation scope from authenticated owner + enrolled device; explicit `js_...` application sessions continue to use their own session ID and protected metadata/workspace/mailbox boundaries.

The stable sessionless scope is intentionally not a substitute chat identifier: two chats using the same OAuth account and enrolled agent without explicit sessions may share sessionless process/browser/local-state ownership. Clients that need strict per-chat isolation call `session__open`. This tradeoff keeps Jarvis callable when the host drops a prior handle while preserving a deliberate path to stronger isolation. Resource IDs/job IDs remain unguessable and owner/device checks remain mandatory.

`session__stop_work` is a resumable cancellation operation. Model discovery omits terminal `session__close`; raw close remains available for compatibility, while the operator UI performs synchronized permanent deletion. Scheduler fairness and browser/file/computer state use `IsolationScopeId`, so new ephemeral call IDs do not reset state on every prompt. Gateway rejection audit occurs even before agent dispatch, and agent reachability emits reason-coded connection states without changing ordinary tool replay semantics.

## 1.0.64 application-session architecture (historical release contract)

These rules supersede older shared OAuth-session, fixed 4-call and mandatory-workspace descriptions below. MCP remains stateless. `McpSessionContext` protects a random application-session ID with ASP.NET Data Protection, the authenticated account and the OAuth-bound execution device. A transport connection, access token, browser or chat client device is not used as a chat ID. Each chat must retain its own handle; deliberately reusing a handle means sharing that logical session.

At 1.0.64, the local SQLite session registry keyed records by owner/device/session, snapshotted the workspace at admission, kept optimistic revisions, persisted bounded cursor mailboxes, and retained closed-session metadata. Version 1.0.76 removed the wall-clock handle cutoff; version 1.0.103 adds indefinite deletion tombstones and server revocation. Agent context still validates ownership before approval/execution, Data Protection keys must remain persistent across upgrades, and account/device mismatches, closed/deleted sessions and missing required handles fail closed.

`AgentExecutionSettings` is local authority: default 5 calls, 5 process jobs, 5 durable tasks, queue 100 and 60-second queue timeout. The settings store uses revision-checked atomic replacement. AgentHello negotiates settings; live changed/ack messages expose actual acknowledged revision. A reduction stops new starts until active usage drains. Each scheduling key is the full identity. Fair execution and hierarchical path/repository resource coordination are independent of the permission policy. A bounded control lane remains usable while ordinary slots are full. Composite orchestrators release their outer execution slot before guarded children. Process jobs retain resource leases through real exit/output cleanup.

The native browser bridge uses an AsyncLocal application scope and per-session selected browser. The extension receives session identity in a trusted envelope, stores separate group/tab ownership, rejects foreign tabs even during origin preflight, and persists ownership through service-worker restarts. Up to 512 active sessions and bounded closed tombstones prevent unbounded growth; closing does not consume active capacity. Browser groups are not cookie/profile isolation. Computer service instances and observation IDs are per-session, with shared invalidation after desktop-affecting operations.

Metadata projection and mailbox coordination are not transcript access. Existing explicitly invoked project journals remain project-scoped shared artifacts, not automatic chat history; selecting the same project grants no extra tool permissions. No push-to-idle-chat capability or unattended model service is added. Different agent machines remain separate OAuth bindings and filesystem namespaces.

The filesystem adapter records bounded SHA-256 observations after stable reads. Existing-file Write/Edit/NotebookEdit require that session's current observation; changes fail with FILE_CHANGED. This protects cooperating Jarvis calls under resource locks, not arbitrary external applications atomically modifying a file between validation and write. Canonical paths also preserve the private-agent-directory exclusion through directory links.

## Transport choice

ChatGPT-facing transport is **MCP Streamable HTTP over HTTPS**, implemented by `ModelContextProtocol.AspNetCore`, not hand-written JSON-RPC. Stateless MCP requests are appropriate because workflow/job state belongs to the agent and explicit job IDs; protocol lifecycle compatibility is delegated to the official SDK. Request-scoped `McpGateway` reads identity from the authenticated HTTP context. No browser cookie is accepted as an agent credential.

Agent transport is one outbound **WSS** connection per enrolled device. JSON text envelopes avoid a second application runtime and keep debugging readable. HTTPS ingress upgrades `/agent/connect`. No compression of secret-bearing frames. This is a practical interoperability/latency tradeoff, **not a measured claim of optimal or fastest transport**. A binary transport could reduce large-image overhead but is not implemented. No remote protocol enables an always-running ChatGPT reasoning loop.

## Boundaries and patterns

Server: `Transport` contains thin HTTP/MCP adapters; `Application` contains DeviceService and ToolCatalogService; `Domain` contains entities and ports `IAgentRouter`, `IAuditWriter`; `Infrastructure` implements EF storage and WebSocket routing; `Security` handles OAuth and current access. Dependency injection and explicit interfaces are used instead of a universal service locator. The SDK callback resolves one scoped gateway at the transport composition root. Services do not invoke HTTP controllers or another use case.

Agent Core depends only on shared protocol and policy/tool abstractions. The Windows adapter owns baseline tool lifecycles. WPF uses MVVM with view-only PasswordBox/tray/hotkey code behind. CLI is a separate host. `LegacyToolAdapter` is an Adapter pattern; `ToolInventory` is an explicit registry/factory; policy wraps tools instead of rewriting their logic. The typed tool contract is `Descriptor + ExecuteAsync`; runtime implements lifecycle coordination, not a new business domain.

Baseline reuse is intentionally a ProjectReference to `JarvisCode.App` for public Windows services/resources. That assembly is heavier than a extracted library, but avoids silently diverging from the supplied computer/browser implementations. Future extraction into a dedicated baseline-tools library should preserve tests and schemas. No claim that all old baseline code has been refactored.

## Invocation lifecycle

OAuth grants bind user+device. Gateway rechecks active status/security stamp/ownership and enabled catalog alias. Schema is from the **bound device's actual manifest**, not arbitrary admin-edited executable content. Router authorizes enrollment token again before dispatch and enforces four in-flight calls per device. Deadline uses UTC; machines must have synchronized clocks.

Agent validates the envelope against the current immutable `DynamicToolRegistry` snapshot and its precompiled local schema, checks the local arm state, serializes sensitive/mutating operations, prompts the local user, checks arm state/cancellation again, then invokes that same snapshot tool. Read-only file operations still require the local arm state but may not prompt each time. Metadata audit surrounds server dispatch; no tool arguments/results are written into the audit database.

A lost connection faults in-flight requests with completion unknown. Reconnect does not replay them and preserves the user-selected arm state within the same process. An in-memory bounded completion cache reduces duplicate execution for the same call ID within the current agent process; this is not durable idempotency or exactly-once delivery. If sending a successful result fails, the client must inspect state before retrying.


## Dynamic tool catalog and lifecycle

Installed tools are represented by immutable registry snapshots. Each snapshot includes the exact implementation map, schemas, ordered descriptors, generation and digest, so one invocation cannot observe half of a hot catalog replacement. The handshake advertises the current descriptor snapshot; later calls and task-plan validation deliberately resolve the latest local snapshot. Catalog replacement is not an authorization event: `ToolPermissionPolicy` remains exact-ID and local approval remains in the invocation path.

Optional `threadId` and `turnId` fields correlate calls without becoming authorization inputs. Local interrupt/stop/subagent-stop notifications are fan-out cleanup signals only and cannot arm control or grant permissions.

### Runtime closure and catalog synchronization - 1.0.55

The Windows composition root now owns one production registry and injects both the conservative adaptive coordinator and the validated local plugin bootstrap into `AgentConnection`; these are no longer test-only seams. A registry replacement sends the complete immutable catalog snapshot as `catalog.changed`. The server validates schemas/descriptors, persists the bound device manifest, updates peer generation/digest and replies `catalog.ack`; subsequent calls carry that acknowledged identity and stale calls fail locally before tool lookup/schema execution.

Standing consent remains separate from discovery. `ToolPermissionPolicy` adds expiring capability leases scoped to a session or turn with optional workspace roots, command prefixes and network allowance. Legacy exact-ID Full Permission remains for ordinary tools, but `process.start`/`process.spawn` require a matching invocation-time lease rather than treating an arbitrary shell/process surface as one unconstrained saved capability. Lease expiry/revocation reuses the existing in-flight cancellation path.

### Capability protocol and diagnostics - 1.0.56

`WireMessage.Version` remains 1; protocol v2 is additive metadata in hello/welcome, so older peers continue deserializing the same envelope. The agent advertises a bounded capability-name set, the server intersects it with supported names, and a missing/zero protocol version is normalized to legacy v1. Feature handlers still validate their own fields and never treat capability advertisement as authorization.

`AgentDoctor` is a read-only Core diagnostic projection, and the CLI exposes it as `doctor --json`. The snapshot deliberately contains only counts, booleans, generic status/type names, versions and catalog identity. Plugin/task checks are bounded and no credential, raw local path, permission tool ID, lease/session ID, command argument/result or manifest body is serialized. Doctor health is operational evidence, not an Arm/permission grant or a substitute for tests.

## Managed plugin lifecycle - 1.0.59

`PluginCatalog` validates declarative manifests only. A pinned entry file proves package identity/provenance but is never dynamically loaded; tool and lifecycle-hook implementations must already be supplied by the local host. Compatibility can be bounded by minimum/maximum Agent versions; skill roots must resolve inside the plugin directory and MCP dependencies/provenance remain bounded metadata.

`PluginRuntimeBootstrap` owns one last-known-good snapshot, a debounced `FileSystemWatcher`, explicit host hook bindings and local atomic package management. A valid reload publishes through `Changed` into `AgentConnection.ApplyPluginCatalog`; a failed validation preserves the previous snapshot and records redacted error type. Lifecycle dispatch maps interrupt/stop/subagentStop to declared host bindings and catches failures per plugin so one extension cannot block later cleanup subscribers.

## Durable thread journal - 1.0.58

The Agent profile owns a separate SQLite `thread-runtime.db` used by `ThreadRuntimeToolSet`. The normalized thread row carries current project/title/goal/section, fork lineage and checkpoint watermarks; `thread_events` is the append-only audit journal for thread creation, turns/items/artifact references, queue changes, metadata, forks and checkpoints. Queue rows are materialized to support deterministic reorder/start without replaying journal history.

Compaction and rollback are projections, not destructive rewrites. A compact checkpoint stores a summary and `compact_through_event_id`; ordinary timeline reads start after that watermark while audit reads may include all prior events. Rollback records `rollback_target_event_id` and a journal event but does not delete later facts. All thread tools verify that the persisted project stays inside the current selected workspace set.

## Long jobs

`process__start` remains the compatibility shell wrapper; `process__spawn` launches an exact bounded argv with optional environment overrides and Windows ConPTY, and both return opaque owned job IDs. `process__write_stdin` sends bounded text only to an owned running job; `process__resize_pty` resizes only an owned ConPTY. `process__read` keeps combined output compatibility and adds structured stdout/stderr/pty/system events plus incremental cursor, truncation, completion and exit code. `process__cancel` targets only an owned job. Maximum four active jobs, 30-minute process timeout, 128 KiB retained characters/job, 32k read chunks, at most 50 retained completed jobs. Local arming has no timed expiry. Manual Pause/Disconnect/Exit and connection interruption can still cancel an owned job.

Windows Job Objects are used to group the launched shell and children with kill-on-close. Piped jobs are assigned immediately after `Process.Start`; ConPTY jobs use `CREATE_SUSPENDED`, attach to the Job Object, then resume the main thread so PTY descendants cannot race ownership. This is still not a hardened adversarial process sandbox. Arbitrary commands can affect files/network outside the workspace. The old short shell tool stays available under explicit consent; its detached background mode is rejected.

## Storage and scale

SQLite WAL and EF Identity/OpenIddict tables use additive schema version **3**. Version 2 added Tool Catalog publication mode; version 3 adds application-session revocation tombstones. Existing DB is never dropped/recreated. `EnsureCreated` is initial-schema-only; later schema changes require reviewed migrations and backups. Optimistic revisions protect device/catalog edits. One process keeps live sockets in memory: do not run multiple replicas behind round-robin. Horizontal scale would require an external routing directory/message bus and a shared production database, neither provided in this version.

Archive is a source release, not evidence that these workflows have all passed runtime tests. See BUILD-STATUS and ACCEPTANCE.

## Adaptive orchestration boundary - 1.0.51

Adaptive orchestration is an Agent Core policy layer, not a new authority. Plans are validated DAGs and repairs can replace only the currently failed logical action; completed actions are not replayed. The Task Gateway coordinator hook is optional and receives no direct tool execution capability: returned replacement steps go back through local schema validation and `AgentConnection` guarded invocation.

Default composition supplies no model planner. It does supply the conservative production repair coordinator introduced in 1.0.55, which may retry only the same installed read-only/non-sensitive logical step without changing arguments or authority. The generic adaptive DAG loop can run independent ready actions concurrently only when a live-registry policy marks them read-only/non-sensitive; concurrency is bounded to 1..8, while mutating/sensitive actions and repairs remain serialized.

## Composite tool and plugin boundary - 1.0.52 / 1.0.60

Composite tools are orchestration surfaces, not alternate execution authorities. AgentConnection still owns the guarded nested invoker. The composite marker changes semaphore lifetime only: approval occurs before slots are released, and nested calls independently reacquire policy/limits. `AgentCoreHostTools` is the descriptor/implementation factory for host-owned composites and developer tools, so live runtime registration, CLI discovery and Desktop permission UI cannot silently diverge.

`tool_script.run` adds a fresh Jint engine per call with explicit script/statement/memory/time/tool-call/argument/output budgets. Jint CLR interop is never enabled and no Node/process/filesystem/network host objects are injected. The only host delegate is async `invokeTool(toolId,argsJson)`, and any failure/denial recorded by that delegate fails the complete script even if JavaScript catches the Promise rejection. Nested invocation of either code-mode composite is rejected.

Plugin manifests are discovery/integrity metadata. Hash pins protect the referenced local entry file, but a manifest does not cause Jarvis to load that file. A host must provide matching `IAgentTool` instances explicitly; only those instances can be projected into the dynamic tool registry.

## Delegation and memory boundary - 1.0.53

Delegation does not introduce a second execution authority. Forked work is materialized as ordinary persisted RemoteTask records with explicit lineage and therefore traverses the same tool registry, local policy gates and no-replay logic as parent work. Scope inheritance is enforced locally, not trusted from the server or caller.

Durable autonomous memory is SQLite-backed and explicitly partitioned; it is not an implicit global model memory. Owner/project/namespace are part of the primary key, TTL is enforced during reads, and provenance remains attached to each current value.

## Developer and evaluation boundary - 1.0.54

Developer convenience is layered on top of existing governance rather than bypassing it. Published developer tools remain normal `IAgentTool` instances in `DynamicToolRegistry`; test execution is not treated as read-only. DAP support is deliberately a local owned-process contract without remote attach/injection semantics.

Evaluation is credential-free and deterministic. Harness V2 binds Core contract tests to shipping Windows/server composition tests so production bootstrap, Process V2, durable threads, plugin lifecycle, protocol/doctor, stale desktop state, adaptive no-replay/read-only parallelism, both code modes, delegation/memory and task transport are all named scenario groups. The PowerShell report records targeted-test throughput and p95 scenario duration; `HarnessEvaluator` can additionally consume bounded tool-latency samples and emit p50/p95/max metrics.

## Codex-compatible tool consolidation (1.0.89)

The Windows agent registry exposes five mutation/inspection primitives: `source.apply_patch`, `image.view_image`, `unified_exec.exec_command`, `unified_exec.write_stdin`, and `computer_use.computer_use`. Legacy filesystem-write, shell, process-job, and public computer helper descriptors are no longer included in `AgentHello.Tools` or `catalog.changed`.

`apply_patch` performs workspace-relative V4A Add/Update/Move/Delete operations with optimistic session-read validation and rollback. `exec_command` owns the process and returns a numeric `session_id` when it outlives the initial yield; `write_stdin` polls, writes, or sends Ctrl+C while enforcing owner/device/session identity. `computer_use` resolves native windows and displays, captures observation-bound screenshots and subtree-cached UI Automation state, and executes single actions or batches (live selectors, `wait_for`, per-step guards and an effect summary) while retaining the existing local application-grant gate. A Win32 layered overlay owned by the Agent draws annotations and review countdowns outside screen capture, and short-lived low-level input hooks let the user take over or stop Jarvis (Esc twice pauses the runtime). See [Computer Use V3](COMPUTER-USE.md). Internal access-request and application-launch helpers are implementation details and are not advertised as public MCP tools.

## Authoritative catalog lifecycle (1.0.90)

`Device.CapabilitiesJson` remains the persisted per-device capability snapshot, while `Tools` stores optional publication policy and public metadata. `ToolCatalogReconciler` computes the union of all enrolled manifests under a process-wide serial lock, filters the central retired-ID set, adds missing `Auto` rows, refreshes live metadata for `Auto`, and deletes duplicate or no-longer-advertised policy rows. Reconciliation runs before HTTP serving and after Agent/device/user lifecycle changes, so the admin catalog is not an append-only history.

Selected-device execution still resolves directly from that device's manifest. The same retired-ID filter is applied before MCP listing, generic search/call and task-plan validation, so an older Agent cannot revive a server-retired surface. Retirement is explicit for compatibility: when a future release intentionally removes a canonical ID while older Agents may still report it, that ID must be added to `AgentToolCatalogRules`; ordinary dynamic removals need no code change because absence from every persisted manifest is sufficient.