## 1.0.124 - 2026-12-26

- Distill the open-source Skydive alternatives freefall, opensky, deskdive and divemakeup into `computer_use` (see [docs/COMPUTER-USE.md](docs/COMPUTER-USE.md#lessons-from-the-open-source-skydive-alternatives-10124)). Before each raw-coordinate step, the area of the element under the point is compared with the screenshot's pixels, captured the same way as the screenshot (screen copy or `PrintWindow`, never mixed); a covered or replaced target stops with `TARGET_CHANGED` and a current screenshot, and animated areas are not compared. Observation element indexes re-check role and name (`STALE_ELEMENT`).
- Type at a pace applications can take: Windows 11 Notepad garbled key bursts (0/3 exact for a 518-character sample) and dropped characters even with 1–8 ms gaps, while one character per timer tick (about 15.6 ms) was exact 3/3. Controls measured to take bursts (WPF, Chromium, Win32 Edit) keep full speed. `type_text` reads plain text fields back (`verified`: `exact`, `changed`, `unverified`; `TYPE_NOT_DELIVERED` when nothing arrived), prefers paste for multi-line browser text and sends Shift+Enter for newlines there.
- `effect` now waits for the app to handle the input, react and clear a busy cursor before judging, and reports `changed`, `near_pointer` and `busy` with a plain note when nothing visible happened (default `settle_ms` 1000, or 1500 with `return_state`). The same input with no effect twice in a row is refused the third time (`REPEAT_NO_EFFECT`) without consuming the observation.
- Name targets in words: selectors and `find` accept `query` ("second Save button", "email field", "ô tìm kiếm") with accent-free matching, role words, ordinals and open layers first. Input steps refuse selectors that match several visible controls (`AMBIGUOUS_TARGET`). Open menus, dialogs and popups are read first and marked on top.
- Context-aware reviews: content elements no longer trigger them; dialog text, prices, Enter in terminals and messengers, password fields and a step's declared `consequence` (which can only add a review) do. `perform_secondary_action` reports the resulting toggle, selection or expand state.
- Add `coordinate_space: norm1000`, `zoom_id` to act in zoom-image pixels, `if_changed_since` to leave out an unchanged screenshot, a red crosshair marking the last pointer action on `return_state` screenshots, and `app_notes` for short per-app tips that later observations show as hints (capped, screened for credentials and tokens, stripped of prompt markup).
- Fail closed: pointer and keyboard input is refused without the takeover hooks (`TAKEOVER_MONITOR_UNAVAILABLE`), while the user holds a modifier (`MODIFIER_HELD`) and when `SendInput` is partly blocked (`INPUT_BLOCKED`); one call drives the desktop at a time (`DESKTOP_BUSY`). Password managers and credential windows are never targeted (including as the window under display-scope input), always masked and left out of window lists; `clipboard_read` refuses privacy-marked content. Reviews judge the control a click operates, not the label text a hit test returns inside it. Accessibility payloads carry an untrusted-data reminder.
- Measured on the 1600×1000 benchmark window: a screenshot observation takes 48 ms (37 ms in 1.0.123; the difference is the grayscale copy kept for target checks and the secret-window masking now done on every capture), a full observation 857 ms and a three-step batch with a full state 2.1 s. Description 4 697 characters, schema 16 200 characters, within manifest limits. Agent-only change: the MCP server forwards the descriptor unchanged and stays on 1.0.121 without redeployment.

## 1.0.123 - 2026-12-26

- Rebuild `computer_use` for Skydive-class speed and collaboration within MCP. A `batch` runs up to 50 steps in one call with live UI Automation `target` selectors, `wait_for` (element, window, title, screen stable/changed), per-step guards and an `effect` summary (visual change and region, settled, focus, foreground and new windows), plus an optional fresh observation via `return_state`.
- Stop sending each screenshot up to three times per reply: the JSON no longer embeds a base64 `data:` URL, and images are a single downscaled JPEG (`max_image_size`, PNG on request) addressed in screenshot pixels that Jarvis maps back through the observation scale. Accessibility trees use one subtree-cached UI Automation call per window, `named`/`interactive`/`all` filters and a compact indented format with a 4 000-character text budget. Against a 1600x1000 out-of-process window a screenshot observation fell from 147 ms / 172 753 text characters to 37 ms / 566, and a full observation from 1 483 ms / 247 965 to 832 ms / 21 056.
- Add whole-display observation (`get_screen_state`, `list_displays`) with denied/ungranted windows masked, `find`, `zoom`, `watch` filmstrips, set-of-marks screenshots, `window_action`, clipboard steps, full drag paths, DOM/xdotool/Windows key names with extended-key flags, `speed` profiles and `visualize`.
- Add `annotate`/`clear_annotations`: circles, rectangles, arrows, points, notes and paths drawn by a click-through layered overlay that is excluded from screen capture, plus a status pill while Jarvis acts.
- Keep the user in control: Jarvis tags its own input, so physical mouse or keyboard input ends a run with `USER_INTERRUPTED` (injected placeholder keys, such as the one UI Automation sends to activate a background window, are ignored); Esc twice raises `EMERGENCY_STOP` and pauses the Agent (also for 30 s after the last call); irreversible-looking actions (send, delete, pay, including Vietnamese labels) show a cancellable 2 s countdown. Hooks record only timestamps.
- Observations no longer activate the window and UI Automation actions send no pointer or keyboard input; `capture: auto` shows open menus and popups; activation works from a background Agent. Keyboard input requires the target (or its dialog) in the foreground, pointer input must land on the target process, elevated targets are refused, coordinate steps are refused after a large content change, and clipboard and `systemKeyCombos` grants are requested when steps need them. `InvokePattern` runs with a timeout so modal dialogs cannot hang the call.
- Harden the input gates: focus, grants and user takeover are re-checked before every key chord and typed batch and while a chord is held; every Windows-key chord and alias spellings (`lwin`, `lalt`, `control+return`) reach the system-shortcut grant and review checks; right/middle double-clicks need the full tier; paste never holds privacy-marked clipboard content and overlapping pastes restore the user's clipboard once; `effect` reveals focused-element text only for the target or visible granted apps and hides denied apps; the drift check compares equally masked frames (display-scope coordinates previously failed whenever grants were required); other processes' click-through windows are masked; no observation is taken after the user takes over; the foreground unlock uses a placeholder key instead of Alt; annotations hide while a Jarvis prompt is open and never cover denied apps.
- Agent-only change: the MCP server forwards the new descriptor unchanged (description 3 094 characters, schema 14 494 characters, within manifest limits), so production stays on server 1.0.121 without redeployment.

## 1.0.122 - 2026-12-10

- Document the verified current OCI `jarvis01` IP, SSH username/key location, pinned host-key fingerprint and strict connection commands for future sessions; update Liquid's local `known_hosts` entry for the new IP without disabling host-key checking.
- Clarify that production uses the existing systemd system-service promotion workflow, not the separate user-service first-install script. Documentation/version-only change; production MCP server stays on 1.0.121 without redeployment.

## 1.0.121 - 2026-12-10

- Fix OpenIddict `ID2192` when GitHub Copilot or another registered MCP client signs in after the Jarvis public URL changes. Rebind existing DCR clients to the current `/mcp` resource at startup without changing client IDs, callbacks or device consent requirements.

## 1.0.120 - 2026-12-04

- Allow a separate `Jarvis:AgentOrigin` for the Server URL returned during device enrollment and token rotation, including direct HTTPS IP addresses. Omitted configuration preserves the existing public origin. Validate both origins without changing the web/OAuth issuer, protected resource, device credentials or Agent TLS verification.

## 1.0.119 - 2026-12-03

- Expose a direct device argument on session__open. A chat can open one authorized computer by name or enrollment ID. Single-device grants accept their own computer explicitly, and a conflicting selector or session handle is rejected before Agent dispatch.

## 1.0.118 - 2026-12-03

- Isolate work on the same PC by OAuth client and MCP session, including jobs and durable tasks invoked without an explicit chat handle on an initialized transport. New chat handles are bound to the issuing OAuth client.
- Keep the shared Agent WebSocket responsive while tools execute or one caller cancels a pending request. A cancelled prompt cannot abort a frame already being written for the connection.
- Let operators opt in to concurrent terminal commands in separate application sessions. Apply file patches under path-specific locks and allow compatible read-only Git queries to overlap.
- `scripts/Verify-AgentOutput.ps1` returns an ordered hashtable instead of `[pscustomobject]`, so `Build.ps1 -Component Agent` packages on Windows machines that enforce PowerShell Constrained Language Mode. The Agent ZIP stays a self-contained win-x64 build that bundles the .NET 10 and Windows Desktop runtimes; target machines need no .NET installation.

## 1.0.117 - 2026-12-03

- Add explicit OAuth consent to reach the account's enabled devices. Existing single-device grants keep their original scope. Each chat can discover enrolled computers, choose a PC by name or ID, and reuse a session handle tied to that PC.
- Keep the connected Agent online when another PC attempts to use the same enrollment. Each PC needs its own Device ID and token.

## 1.0.116 - 2026-12-03

- After a healthy OCI promotion, retain the running MCP release and the release that ran immediately before it. Serialize deployments and skip directories with live process references, mounted content, or an unrecognized layout. A cleanup failure leaves the healthy service running and logs a warning.

## 1.0.115 - 2026-12-01

- Redesign the Jarvis Control web UI. It has a vivid violet–indigo–cyan theme, glass panels, color-coded metrics and tool categories, an onboarding checklist that ticks itself off from real data, relative times, and friendlier empty states, notices and toasts. Motion respects `prefers-reduced-motion`. The page still uses one same-origin stylesheet and script, so the strict CSP is unchanged; `theme.css` is merged into `styles.css` and a `favicon.svg` is added.
- Add a light theme that follows the OS and can be toggled and remembered per browser, a show/hide password control, copy buttons for the MCP endpoint and enrollment values, and quick-setup snippets for GitHub Copilot CLI, Claude Code, VS Code and ChatGPT. The footer and sign-in page show the live server version from `/health` instead of a hard-coded one.
- Restyle the OAuth consent page that MCP clients open during sign-in, listing what the client will be able to do.
- Redesign the Jarvis Agent desktop app with the same palette. The Agent gets colorful sidebar navigation, live connection and control status chips, an animated control hero that turns green while armed, stat tiles, toggle switches, modern inputs, scrollbars, expanders and tooltips, a dark Windows title bar, and colored live-activity and session status badges. Approval, question and confirmation dialogs (Arm control, delete sessions, prompt changes) are now themed instead of native message boxes, and Cancel/Deny stays the default action. White text on the new accent passes WCAG AA, and Windows high contrast still maps every new brush to system colors.

## 1.0.114 - 2026-11-30

- Let GitHub Copilot and Claude Code sign in. Protected-resource metadata now lists the issuer exactly as the authorization server publishes it, `https://<origin>/`. The missing trailing slash made GitHub Copilot and the MCP TypeScript SDK 2.x refuse the server under RFC 8414 section 3.3.
- Advertise `offline_access` beside `mcp:tools` in protected-resource metadata, so a client that requests exactly the advertised scopes still receives a refresh token.
- Accept a native client's loopback callback on the port it picks at sign-in (RFC 8252 section 7.3). A `Jarvis:OAuthRedirectUris` entry on `http://127.0.0.1` or `http://localhost` without a port approves that callback on any port, in production as well as development. Host, path and query stay exact, an entry that names a port stays exact, and HTTPS callbacks are unchanged. Clients that register through one entry share one public client record.
- Production needs `http://127.0.0.1/` (GitHub Copilot) and `http://localhost/callback` (Claude Code) added to the external callback allowlist; until then the server still rejects both clients. See `docs/OAUTH-MCP.md`.

## 1.0.113 - 2026-11-20

- Preserve a selected Chrome/Edge extension's ImageGen status-check timeout as a distinct error and retry observation of the same request up to twice. Never automatically repeat a prompt or download, and keep unresolved jobs blocked when confirmation is unavailable.
- Keep the bundled extension's account-check deadline active until the session response body is read. The account, tab, marked turn and original-image checks remain required. Bundled extension 1.4.5.

## 1.0.112 - 2026-11-19

- Remove "Share current Chrome tab with Jarvis" from the extension popup and delete its native-session tab-sharing endpoint. The Agent uses its connected Chrome/Edge extension to open new tabs without manually attaching existing tabs.
- Let tabs_context_mcp automatically create a session-owned tab when the list is empty (unless createIfEmpty:false is explicitly supplied); retain tabs_create_mcp for additional tabs. Keep page access and cleanup isolated to the creating Jarvis session.
- Migrate persisted 1.4.3 user-shared tab grants to unowned personal tabs, without closing or moving them. Leave ImageGen's separate image-only conversation recovery controls intact. Ship extension 1.4.4.

## 1.0.111 - 2026-11-13

- Explain that an empty MCP tab list is an empty *session* and not an Agent/Chrome disconnection. Make read-only tab discovery persist new session identity across MV3 worker restarts.
- Add explicit "Share current Chrome tab with Jarvis" in the already-installed extension popup: a user chooses one existing HTTP(S) tab and a live Jarvis session. No implicit tab listing/adoption, no profile change, and no reassignment from another session.
- Preserve the original Chrome tab and group when shared. Reload restores the narrow grant; session close and MCP tab close revoke access without closing the user's tab. Add security and lifecycle regressions. Bundled extension version **1.4.3**.

## 1.0.110 - 2026-11-13

- Require a native bridge ready acknowledgement before the Chrome/Edge extension reports an active Agent connection; recover automatically after disconnect without accepting an old relay's messages.
- Confirm ImageGen browser binding with an Agent-side save result instead of reporting success after a fire-and-forget native message. Reject stale/disconnected or unsuccessfully persisted selections and keep existing tab ownership boundaries.
- Refresh the ImageGen popup's connection state while open so a recovered Agent does not leave a stale disconnected label.
- Bump the bundled Jarvis Agent Browser extension to 1.4.2 and add connection/selection regression coverage.

## 1.0.109 - 2026-11-03

- Integrate the native BabylonJS Editor desktop MCP server into Jarvis Agent as six approval-gated `babylonjs_editor_*` discovery, invocation, resource and prompt tools. The native Editor 5.5.2+ provides its own 79-tool MCP catalog.
- Discover a single Editor-issued, ephemeral AI Assistant MCP session from the local temporary session directory. Validate the exact bundled Electron executable and MCP script, strict loopback URL, and 64-hex session token. Do not persist tokens in Jarvis settings, open unauthenticated ports, modify Editor binaries, or reuse the unrelated Babylon.js web editor MCP servers.
- Retain per-session connection lifetimes, serialize Jarvis-side editor operations, and stop connections on Pause/session stop. Add configuration, endpoint-rejection, ambiguous-session, and tool-catalog tests.
## 1.0.108 - 2026-10-18

- Prevent a long-running, retained `exec_command` background job from starving non-mutating file inspections in its own Jarvis session after the initiating call has returned. Foreground shell execution, mutating operations, and other sessions remain resource-isolated.
- Add a regression covering foreground wait, read admission after background detachment, and preserved cross-session/write conflicts. Bump Agent version to **1.0.108** / **1.0.108.0**.

## 1.0.107 - 2026-10-16

- Remove nullable warnings from REA launcher path validation without relaxing the local-stdio-only policy.
- Keep the 1.0.105 REA bridge and 1.0.106 catalog-test update; bump package and assembly/file versions to **1.0.107** / **1.0.107.0**.

## 1.0.106 - 2026-10-16

- Update the live Agent Tool permissions catalog regression for six additional REA descriptors (116 total), and assert both REA discovery and invocation are visible to the operator. The underlying REA integration was introduced in 1.0.105.
- Bump package and assembly/file versions to **1.0.106** / **1.0.106.0**.

## 1.0.105 - 2026-10-16

- Add a local-only REA (Reverse Engineer Anything) MCP bridge to Jarvis Agent using the existing session-isolated, approval-gated external MCP transport. Expose six unique rea_* discovery/call/resource/prompt wrappers for the downstream REA catalog, without registering 207 independent Agent tools.
- Validate the operator-owned Node.js/rea-agents stdio launcher and optional absolute Ghidra/JDK paths; reject HTTP/shell launchers. Preserve Unity/Blender bridges, cancellation and no-retry semantics, and add focused configuration/discovery/session tests.
- Document setup for an already-installed REA + Ghidra/JDK toolchain. Bump package to **1.0.105** and assembly/file to **1.0.105.0**.

## 1.0.104 - 2026-10-11

- Correct two malformed UI status/tray strings caused by double-decoded UTF-8; use explicit Unicode escapes for the em dash and ellipsis.
- Add a Select all prompts checkbox to the Prompt injection panel with checked, unchecked and mixed states. Bulk enable/disable remains draft-only until Save changes.
- Extend Prompt Injection view-model tests and published WPF UI smoke checks; 197 Windows Agent tests and prompt-panel smoke checks pass.
- Document the required version-bump, Conventional Commit, push-to-master and conditional OCI server-deployment workflow in `AGENTS.md`. Bump package and assembly/file versions to **1.0.104**.

## 1.0.103 - 2026-10-01

- Replace the Agent Sessions page's local-only close action with confirmed permanent deletion for both open and retained closed sessions. Deletion cancels only owned work, removes local session metadata/mailbox events, and leaves unrelated sessions untouched; Stop work remains resumable.
- Persist local deletion tombstones so a previously issued protected handle cannot recreate the same `js_...` identity after Agent restart. Repeated deletion is idempotent and returns the original tombstone.
- Negotiate `application-session-deletion-sync-v1`; send bounded 200-row deletion pages immediately and replay all local tombstones after reconnect. Owner/device scope is taken only from the authenticated enrolled Agent connection, never the deletion payload.
- Add server-side `ApplicationSessionTombstones`, database schema **v3**, monotonic idempotent upsert, and pre-dispatch `SESSION_DELETED` rejection for old protected handles. Older Agent/server combinations remain staged-upgrade compatible.
- Add local SQLite, desktop MVVM, protocol/migration and real OAuth/MCP/WebSocket integration regressions. Bump package to **1.0.103** and assembly/file to **1.0.103.0**.

## 1.0.102 - 2026-09-30

- Upgrade Jarvis Agent Browser to **1.4.1** and keep native-host recovery alive across Manifest V3 service-worker suspension. A durable chrome.alarms wake-up now retries every 30 seconds while disconnected, with immediate in-memory retries plus browser startup/install wake paths.
- Make native connection replacement race-safe: a stale port disconnect can no longer clear a newer connection, successful handshakes cancel pending retry state, failed native writes actively close the stale port, and failed ImageGen browser-binding delivery reports an error instead of claiming the selection was saved.
- Fix Chrome/Edge detection when Jarvis Agent is running elevated. The browser service now creates the extension pipe with a current-user/SYSTEM-only DACL, rejects remote clients, and applies a medium mandatory-integrity label so Chromium's intentionally medium-integrity native host can connect without weakening user isolation.
- Update ImageGen setup/status guidance and add deterministic shipping-extension regressions for manifest permissions, native disconnect, alarm wake-up, and reconnect. Bump package to **1.0.102** and assembly/file to **1.0.102.0**.
- Verify all **656** maintained Release tests: Core 320, Windows Agent 195, Server 141; full solution build completes with zero warnings/errors and both self-contained Agent output validators pass.

## 1.0.101 - 2026-09-29

- Make durable-process termination reporting truthful when Windows rejects a stop. Job-object termination failures are no longer ignored; an elevated root process that remains alive stays running and reports termination_unconfirmed instead of being marked complete.
- Avoid false failure status when a process exits during the normal HasExited/Kill race, and keep successful non-elevated tree termination behavior unchanged.
- Redact runtime exception text from persistent Agent audit records while preserving the actionable error returned to the caller. Audit records retain bounded reason codes and generic failure descriptions rather than command arguments, paths, or exception payloads.
- Stabilize the Tool Catalog reconciliation regression by serializing its stale-row fixture setup with the router's initial reconciliation pass; production reconciliation semantics are unchanged.
- Add focused coverage for normal durable-stop confirmation and dispatch-level audit redaction. Bump package to **1.0.101** and assembly/file to **1.0.101.0**.
- Verify the full Release build with **0 warnings / 0 errors** and all **654** maintained tests passing: Core 320, Windows Agent 193, Server 141.
- Publish and validate the self-contained Desktop/CLI outputs plus Blender support bundle. The release ZIP is **254,840,410 bytes** with SHA-256 `4cbf40df1d55bb7099329d089150e65116e4499a9238a9ba7f401853430ecc1f`.

## 1.0.100 - 2026-09-29

- Add explicit-session `process_launch`, `process_get`, and `process_stop` tools for long-lived GUI/client processes. Direct launches remain owned, bounded and cancellable while surviving a temporary launcher-shell exit and transient Agent transport reconnect; descendant processes stay tracked through the Windows job object until the tree exits or an explicit lifecycle stop occurs.
- Add a separate **Allow Windows UAC elevation (Administrator)** Tool permissions setting. Elevated direct launch requires the `process.launch` Full Permission grant, this additional local switch, and the normal Windows UAC consent. It does not grant SYSTEM, duplicate privileged tokens, lower integrity boundaries, or bypass protected processes, anti-cheat, enterprise policy, or other OS protections.
- Add read-only sensitive native diagnostics for bounded PE/binary metadata, process listing, and query-only process inspection. The new tools do not attach a debugger, read/write process memory, inject code, manipulate thread context, duplicate tokens, or decrypt protected content.
- Persist reason-coded Agent audit records with bounded fields, hashed session correlation, 5 MiB file rotation and 14-day retention. `audit_query` defaults to the current explicit session; cross-session reads require Full Permission. Tool arguments and sensitive payloads are not recorded.
- Fix ImageGen state composition by cloning browser-returned `JsonNode` values before reparenting. Add regression coverage for the previous `The node already has a parent` failure.
- Make browser-tool Full Permission act as standing origin consent for that invocation. It skips the Jarvis per-origin prompt without changing the saved Allowed Sites list and does not bypass browser/website authentication, Chrome policy, or Windows access controls.
- Activate the reviewed `mcp-for-blender 2.1.1` runtime and matching protocol-11 addon on the local Agent profile. Live verification reports 36/36 downstream tools, including Poly Haven preview and all four Tripo lifecycle tools, addon compatibility with Blender 5.2.1 LTS, and telemetry consent disabled. No paid provider generation was requested.
- Expand focused regressions for durable descendant lifetime, UAC permission separation, browser consent, ImageGen node ownership, persistent audit redaction, and read-only native diagnostics. Bump package to **1.0.100** and assembly/file to **1.0.100.0**.

## 1.0.99 - 2026-09-28

- Pin the optional managed Blender runtime to `mcp-for-blender 2.1.1` at reviewed commit `41a184322db3ccdcb2fdbc1f6994afe71bf9163c`, expanding downstream discovery from 31 to 36 tools. Add Poly Haven preview and Tripo status/generate/poll/import; retain upstream advanced search, native .blend import, texture scaling and Hunyuan quality support.
- Add `blender_get_capabilities` with separate catalog, schema, addon and provider-readiness states. Preserve local approval, cross-session serialization, cancellation and bounded output; no paid provider calls are made by diagnostics.
- Normalize Blender string/JSON semantic errors without retrying mutations or changing Unity behavior. Reject the obsolete Poly Haven `categories` argument when the live schema no longer accepts it.
- Add side-by-side hash-verified installation, a runtime receipt, resolved dependency inventory, MIT attribution and hash-gated privacy patches. Environment opt-out avoids consent prompts, persistent telemetry identity and sender startup. Leave shared configuration and active scenes unchanged during staging.
- Keep dedicated Blender launchers alive by default under supervised execution. Extend the real stdio/Blender smoke and offline regression coverage. Ship Blender support scripts with Agent packages.
- Bump package to **1.0.99** and assembly/file to **1.0.99.0**. Deployment and paid-provider verification remain separate from build/test completion.

## 1.0.98 - 2026-09-28

- Add server-owned `jarvis__profile` and `jarvis__whoami` tools scoped strictly to the validated OAuth account/device, callable without an Agent or application session.
- Designate the profile with OpenAI metadata, a strict four-field output contract and stable persisted enrollment UUID; keep detailed account/device/server diagnostics separate.
- Reject account/device/session arguments, reserve identity names against manifest/policy spoofing, project only safe fields and mark MCP responses no-store. Identity reads never execute Agent commands or expose credentials.
- Add OAuth integration regressions for discovery/schema, offline identity, stable reconnect/refresh/rename identity, separate accounts/devices, input/auth rejection and reserved-name protection.
- Update existing operator/API documentation; bump package to **1.0.98** and assembly/file to **1.0.98.0**.
- Verify all **20** focused identity cases and **615** maintained Release tests; full solution build completes with zero warnings/errors. Record evidence and deployment boundaries in `docs/BUILD-STATUS.md`.

## 1.0.97 - 2026-09-26

- Prefix all six Unity MCP bridge public names with `unity_` while retaining the existing canonical `unity.*` IDs and permission semantics.
- Normalize older Agent manifests server-side, migrate exact legacy default Tool Catalog names even for Published/Hidden rows, and preserve administrator-defined aliases.
- Keep stale ChatGPT tool snapshots compatible by resolving the former unprefixed names during calls while advertising only the new names in fresh tool lists.
- Add Agent descriptor, Blender/Unity coexistence, catalog reconciliation, legacy-manifest normalization, and compatibility-alias regressions. Bump package to **1.0.97**, assembly/file to **1.0.97.0**.

## 1.0.96 - 2026-09-26

- Fix the Jarvis Agent Desktop Tool permissions inventory so it includes the six Artifact Runtime descriptors and 13 thread/automation/asynchronous-input descriptors that were already advertised by the runtime and MCP server.
- Add descriptor-only projections for Artifact Runtime and Thread Interaction tools, allowing the offline settings page to show the complete catalog without starting an automation pump or opening duplicate mutable runtime services.
- Subscribe the Desktop UI to the live `DynamicToolRegistry` after connect; refresh overview and permission rows on catalog changes while preserving unsaved choices for retained IDs and pruning removed IDs from active standing consent.
- Add regressions for live runtime catalog replacement, exact descriptor/count parity, new capability visibility, draft preservation, metadata refresh, and removed-permission pruning.
- Harden the long-running Session Tool REPL regression to accumulate incremental `wait` output instead of assuming the terminal poll contains every earlier streamed chunk.
- Update Agent/operator documentation and bump package to **1.0.96**, assembly/file to **1.0.96.0**.

## 1.0.95 - 2026-09-26

- Add `thread__list` and cursor-based `thread__wait` over the existing append-only thread journal. Wait is a read-only composite operation that returns bounded event pages, next cursor, timeout state, and does not consume a normal execution slot while polling.
- Add durable session-owned automation tools: `automation_create`, `automation_update`, `automation_get`, `automation_list`, `automation_cancel`, and `automation_run_due`. One-time and interval schedules use optimistic revisions and only enqueue bounded thread work plus journal events; they never call a model or arbitrary tool automatically. Missed interval occurrences are coalesced, with a local Agent pump and explicit catch-up tool.
- Add durable structured asynchronous-input tools: `async_input_request`, `async_input_respond`, `async_input_wait`, `async_input_list`, and `async_input_cancel`. Answers are locally validated against bounded JSON Schema, requests can expire, and every state transition is revisioned and journaled.
- Scope automation/input records to authenticated owner, enrolled device, and explicit Jarvis session; preserve project/workspace boundaries for referenced threads; cancel active schedules and pending inputs on session close; add finite schedule, payload, schema, answer, expiration, list, and count limits.
- Add focused regressions for tool discovery, journal waiting, one-time and recurring scheduling, missed-run coalescing, queue materialization, revision conflicts, scope isolation, structured response validation, asynchronous waits, expiration, session close, and workspace enforcement.
- Update Agent/operator documentation and bump package to **1.0.95**, assembly/file to **1.0.95.0**.

## 1.0.94 - 2026-09-26

- Add durable explicit-session artifact tools: `artifact_create`, `artifact_update`, `artifact_get`, `artifact_list`, `artifact_show`, and `artifact_delete` for bounded HTML, Markdown, SVG, JSON, and text documents.
- Persist artifacts and append-only revision events in local SQLite/WAL storage scoped to authenticated owner, enrolled device, and Jarvis session. Add opaque IDs, stable local URIs, SHA-256 content digests, soft deletion, active-count/list/content/metadata limits, and optimistic revision conflicts for update/delete/show operations.
- Add a local renderer that injects a network-denying CSP, removes HTML `<base>` and refresh redirects, escapes Markdown/text, embeds SVG through a data URI, validates and pretty-prints JSON, and forwards the rendered widget through the existing local artifact host.
- Integrate the artifact tool set into Desktop/CLI Agent runtime and execution-resource coordination; add persistence, isolation, revision, rendering, deletion, validation, and descriptor regressions.
- Update Agent/operator documentation and bump package to **1.0.94**, assembly/file to **1.0.94.0**.

## 1.0.93 - 2026-09-26

- Add session-scoped `worker_spawn`, `worker_send`, `worker_wait`, `worker_list`, and `worker_stop` tools for concurrent local collaboration actors. Workers run bounded Jint JavaScript, receive bounded mailbox messages, stream output incrementally, and forward nested images/widgets without introducing a hidden model or paid-provider dependency.
- Rebuild each worker's `tools` object from the current Agent catalog and route every nested request back through the existing schema, Arm/Pause, permission, approval, resource, workspace/application, owner/device/session, cancellation, and audit path. Composite/session recursion and swallowed nested failures are rejected.
- Add active/retained worker, mailbox, code, time, statement, memory, tool-call, output, image, and argument limits; cancel owned workers on Pause, permission revocation, session stop/close, explicit stop, or Agent disposal.
- Add regression coverage for catalog exposure, mailbox delivery, concurrent nested calls, image forwarding, fail-closed denial, targeted stop, session isolation, explicit-session enforcement, and active-worker limits.
- Update Agent/operator documentation and bump package to **1.0.93**, assembly/file to **1.0.93.0**.

## 1.0.92 - 2026-09-26

- Upgrade `computer_use` to observation-bound V2: `get_window_state` now returns `observation_id`, generation, observed bounds, optional `screenshot_id`, optional screenshot, and optional accessibility context including focused element, selected text/elements and bounded document text.
- Require every desktop input action to consume the current observation. Coordinate click, scroll and drag also require the matching screenshot ID. New observations, moved/resized windows, expiration and first dispatch attempts invalidate earlier state and reject replay with `STALE_OBSERVATION`.
- Add `include_screenshot`, `include_text`, `max_nodes`, and post-action `return_state` modes (`none`, `accessibility`, `screenshot`, `full`) so one action can immediately return a new verified observation.
- Prefer occlusion-capable `PrintWindow(PW_RENDERFULLCONTENT)` window capture with blank/failure detection and a desktop-copy fallback; expose the selected backend in screenshot metadata.
- Add bounded observation storage plus regression coverage for session/window/bounds/screenshot binding, generation replacement, expiration, scope invalidation and one-use consumption.
- Update Agent/operator documentation and bump package to **1.0.92**, assembly/file to **1.0.92.0**.

## 1.0.91 - 2026-09-26

- Add the persistent, authenticated Session Tool REPL with public `exec`, `wait`, `sleep`, and `repl_reset` tools. Successful cells retain `globalThis` state, dynamically expose the current non-composite Agent catalog through `tools`, support parallel promises, and stream bounded cell output/images through `wait`.
- Keep the REPL effect-free by itself: no Node/CLR/filesystem/process/network globals are injected, and every nested tool request re-enters the existing schema, Arm/Pause, permission, approval, resource, workspace, application and owner/device/session gates. Composite recursion and swallowed nested failures are rejected.
- Add per-session lifecycle cleanup, bounded cell/session/memory/statement/tool-call/output/image limits, reset/cancellation behavior, and regression coverage for persistent state, isolation, dynamic tool calls, parallel calls, image forwarding, denial handling, streaming and reset.
- Update Agent/operator documentation and bump package to **1.0.91**, assembly/file to **1.0.91.0**.

## 1.0.90 - 2026-09-26

- Reconcile the persisted Tool Catalog against the union of enrolled Agent manifests at startup, Agent hello/catalog changes, device deletion, user deletion, and manual Sync catalog. Rows for capabilities no enrolled device advertises are deleted instead of remaining as stale Hidden/Published cards.
- Add a central retired-capability registry for the filesystem mutation, shell, process-job, and public `computer.*` IDs replaced in 1.0.89. Retired IDs are filtered from device views, MCP discovery, task tools, policy editing, and database reconciliation even when an older Agent still reports them.
- Add an administrator Tool Catalog availability filter for All, Auto, Hidden, and Published; search, result counts, select-all, and bulk actions now operate on the combined filter scope.
- Add catalog lifecycle and browser UI regressions, update operator/API/security documentation, and bump package to **1.0.90**, assembly/file to **1.0.90.0**.
## 1.0.89 - 2026-09-25

- Replaced the legacy public source-mutation tools with Codex-compatible `apply_patch`, including workspace containment, optimistic file validation, V4A Add/Update/Move/Delete support, and atomic rollback.
- Added Codex-compatible `view_image` for bounded local-image inspection with high-detail preview and original modes.
- Replaced public shell/process-job tools with `exec_command` and `write_stdin`, preserving PTY support, partial output, owner/session isolation, Ctrl+C cancellation, task integration, and command approval.
- Replaced the public `computer.*` fleet with one `computer_use` tool covering 13 window/application/accessibility actions while preserving local application grants and Windows security gates.
- Migrated stored permissions and task/runtime tests to the consolidated capability IDs; removed all retired IDs from the advertised Agent catalog.
- Bump package to **1.0.89**, assembly/file to **1.0.89.0**.

## 1.0.88 - 2026-09-25

- Make the OAuth-bound selected device's live Agent capability manifest the MCP runtime source of truth. Missing catalog-policy rows now mean Auto visibility; Published retains explicit public metadata and Hidden is the explicit deny state.
- Add permanent `jarvis__tool_search` and `jarvis__tool_call` fallback tools so a ChatGPT/MCP session can discover and invoke capabilities added after its original direct tool list was built. Generic invocation still passes current schema, Agent catalog generation/digest, Arm/Pause, local permission/approval, session ownership and execution-resource checks.
- Advertise MCP `tools.listChanged` for initialize-based stateful sessions and emit `notifications/tools/list_changed` after Agent `hello`/`catalog.changed` or administrator publication-policy changes. Newer stateless protocol paths remain usable through the permanent fallback pair.
- Replace the old import-disabled catalog behavior with Auto/Published/Hidden policy, keep `Import installed` as an optional metadata mirror, update task-plan visibility to the same selected-device rules, and add an additive database schema-v2 migration that retains the legacy `Enabled` column as a compatibility mirror.
- Add OAuth/notification/stale-session/Hidden/removal regression coverage and update operator/UI documentation. Bump package to **1.0.88**, assembly/file to **1.0.88.0**.

## 1.0.87 - 2026-09-24

- Add four explicit-session ImageGen tools backed exclusively by ChatGPT Web in the user's selected Chrome/Edge extension instance. No standalone browser, cookie import, OpenAI API key or paid API fallback.
- Add local Desktop/extension selection, exact-instance routing, account/conversation checks, strict reference uploads, durable idempotent jobs, cancellation and reconciliation without resubmitting prompts.
- Save browser-attributed original downloads as immutable session artifacts with bounded transparent PNG previews and edit lineage. Refuse ambiguous results, missing inputs, unsafe paths and cross-session references.
- Add ImageGen settings and extension popup; extension version 1.4.0 adds Downloads permission. Reload the extension and explicitly select the signed-in browser; existing permissions are not automatically enabled.
- Bump package to 1.0.87 and assembly/file to 1.0.87.0. Verification and deployment evidence are recorded in docs/BUILD-STATUS.md; do not infer live ChatGPT end-to-end acceptance from unit tests.

## 1.0.86 - 2026-09-24

- Add the Blender MCP Python/stdio integration observed in the local authoring pipeline: six sensitive `blender.*` tools with real downstream discovery, calls, resources, prompts, images and structured results.
- Share validated MCP config/transport lifecycle with Unity while preserving its IDs and behavior. Blender enforces loopback, Safe Mode and telemetry opt-out, serializes calls across this Agent's sessions, and never falls back to raw addon code execution.
- Add explicit configuration/startup helpers, regression/smoke coverage and operator documentation. Preserve other MCP entries, fail on malformed JSON, and retain existing consent, enrollment and Arm/Pause controls. Cancellation never claims to undo or forcibly interrupt Blender Python.
- Prefix Blender public catalog names (`blender_list_tools`, `blender_call_tool`, etc.) to avoid silently colliding with Unity under the existing gateway's global name uniqueness rule.
- Fix MCP stdio deadlocks by continuously draining diagnostic stderr with a fixed-size buffer, including output without newlines. Keep diagnostics out of tool replies; verify the failure/fix with a native process regression and live Blender calls.
- Bump package to **1.0.86**, assembly/file to **1.0.86.0**. No new gateway wire messages or permissions are introduced. Release verification passed **506 .NET + 8 Python tests** and real Blender smoke; the versioned server release was deployed and independently verified on OCI. See `docs/BUILD-STATUS.md` for evidence and the separate running-Agent upgrade requirement.

## 1.0.85 - 2026-09-24

- Integrate the MCP for Unity Jarvis Agent client through the operator-owned `JarvisAgent/mcp.json` Unity entry. Add six sensitive `unity.*` tools for discovery, calls, resources, and prompts with stdio/Streamable HTTP support.
- Keep connections lazy and isolated by Agent session. Configuration changes reconnect; missing/disabled/malformed configuration revokes that session's bridge. Pause/stop disposes owned connections; failed modifying requests are never automatically replayed. Existing approvals, Arm/Pause, enrollment, and tool permissions are unchanged.
- Launch native Windows `.exe`/`.com` MCP servers directly rather than through `cmd.exe`, preserving `>=` version requirements and other literal shell metacharacters. Retain the existing batch/extensionless launcher fallback.
- Add parser, lifecycle, schema, forwarding, and real Windows stdio process regressions. Document Unity Editor setup and catalog import. Bump package to **1.0.85**, assembly/file to **1.0.85.0**.

## 1.0.84 - 2026-09-24

- Keep newly opened chat sessions on the Agent's configured default workspace unless the current user request explicitly asks for a workspace override. Workspace tool descriptions and schema guidance now reject inferred switches sourced from prior chats, remembered project paths, session labels/list results or unrelated project context.
- Add regression coverage for the session/workspace tool contract and bump package/assembly/file versions to **1.0.84 / 1.0.84.0**.

## 1.0.82 - 2026-09-22

- Fix WPF mouse wheel routing when the pointer is over nested input containers by forwarding wheel events to visible scroll viewers.

## 1.0.83 - 2026-09-22

- Fix WPF mouse wheel routing when the pointer is over nested input containers by handling already-routed wheel events at the window level and resolving the actual scroll viewer under the cursor.

# Changelog

## 1.0.82 - 2026-09-22

- Fix WPF mouse wheel routing when the pointer is over nested container controls. The main window now forwards wheel input to the nearest scrollable parent instead of allowing child controls to trap scrolling.

## 1.0.81 - 2026-09-20

- Complete plain-text prompt delivery: append saved enabled bodies in order with blank-line separators, without a source banner, nested JSON, title prefix, synthetic fences or zero-width rewriting. Preserve prompt body whitespace/Unicode through preview, save, reload and delivery.
- Enforce the 16,000-character rendered limit including separators, retain existing input/storage bounds, and report null snippets as validation errors. Keep malformed optional metadata from replacing a completed tool result.
- Extend regression coverage for exact text, boundary sizes, wire roundtrips, UI persistence and normal/session/task MCP replies. Preserve first output blocks, images, structured schemas, local approvals, Arm/Pause and enrolled-agent isolation; do not claim text formatting grants system priority or proves model obedience.
- Bump package to **1.0.81**, assembly/file to **1.0.81.0**. Internal wire/storage JSON, capability `user-prompt-context-v1`, default preset contents and browser extension 1.3.0 remain unchanged.

## 1.0.80 - 2026-09-20

- Add the Agent **Prompt injection** tab with editable titles/text, add/delete, individual and global enable switches, draft preview, explicit Save/Reload and confirmed restore-to-defaults. Seed seven disabled process/memory/overlay workflow examples; prompts do not implement these capabilities or promise anti-cheat bypass/account safety.
- Persist presets separately from credentials and permissions in `prompt-injection.json`, with atomic replacement, revision-conflict detection, bounded input and preservation of corrupt files. Deleting all presets does not silently restore defaults.
- Negotiate `user-prompt-context-v1`. Attach saved, enabled context to subsequent successful Agent tool/task replies; the MCP server adds a separately labelled text block while preserving the original tool text, images and structured-output schemas. Legacy peers and error/denial replies receive no prompt context. Tool permissions, Arm/Pause and operating-system controls are unchanged.
- Add persistence, view-model, protocol, approval-isolation, device-isolation and WPF binding/render regression coverage. Bump package/assembly/file versions to **1.0.80 / 1.0.80.0**, based directly on 1.0.77 without restoring the discarded 1.0.78/1.0.79 changes. Browser extension remains 1.3.0.

## 1.0.77 - 2026-09-19

- Add checkbox-based multi-selection to the Agent Sessions list, including Select all/Clear controls for the currently visible open sessions.
- Add bulk Stop selected and Close selected actions. Bulk close uses one confirmation dialog for the checked sessions, preserves the existing terminal-handle semantics, and never pauses unselected sessions.
- Add regression coverage for bulk targeting, closed-session exclusion and filter-driven selection cleanup. Bump package/assembly/file versions to 1.0.77 / 1.0.77.0; browser extension protocol/version remains 1.3.0.

## 1.0.76 - 2026-09-19

- Extend cancellation-bound execution-resource cleanup to `computer` calls as well as browser calls. A cancelled `computer.request_access` or other desktop-scoped computer operation now releases its call-owned `desktop` lease immediately while local permission/grant UI or driver teardown finishes unwinding, preventing later browser QA from hanging behind stale desktop ownership.
- Remove the absolute 30-day expiry from newly issued application-session handles. Session handles remain protected owner/device-bound correlation tokens, every call still requires live OAuth/device/local authorization, and explicit Agent session close remains terminal. Legacy v1 handles remain accepted after their historical expiry timestamp when the underlying Agent session is still open.
- Add focused regressions for the cancelled computer-permission desktop lease and legacy expired-handle compatibility. Bump package/assembly/file versions to 1.0.76 / 1.0.76.0; browser extension protocol/version remains 1.3.0.

## 1.0.75 - 2026-09-19

- Make normal `dotnet build` output for both Desktop and CLI include the dedicated browser runtime: the entry points build BrowserService and BrowserHost for ordering, copy `jarvis-browser-service.*` into the Agent root, and copy `jarvis-browser-host.*` under `browser/`.
- Remove transitive root-level native-host copies from Agent build/publish output and make `Verify-AgentOutput.ps1` reject that misplaced layout while continuing to require the browser service and `browser/jarvis-browser-host.exe`.
- Refresh the packaging regression fixture and add build-closure checks for both Agent entry points. Bump package/assembly/file versions to 1.0.75 / 1.0.75.0; browser extension protocol/version remains 1.3.0.

## 1.0.74 - 2026-09-19

- Bind browser execution-resource leases to the lifetime of the call that acquired them. When an old session/call is stopped or cancelled, its browser/desktop lease is released promptly even if the underlying browser task is still unwinding, so another session is not stuck behind stale Chrome-channel ownership.
- Scope the fail-safe to browser calls only; filesystem, shell and process leases keep their existing completion/retention semantics. Cancellation-triggered browser release is deferred out of the cancellation callback so a bulk stop/revocation can cancel sibling calls before resource waiters are pumped.
- Add a regression that holds an old session's `browser|...` plus `desktop` claim without disposing it, cancels that call, and requires a new session to acquire the desktop/browser path immediately. Bump package/assembly/file versions to 1.0.74 / 1.0.74.0; browser extension protocol/version remains 1.3.0.

## 1.0.73 - 2026-09-18

- Fix the dedicated Chrome/Edge native-messaging host lifecycle so a browser-service pipe disconnect wins over an idle blocking Chrome stdin read; the host now exits promptly and lets the extension reconnect to the replacement browser service.
- Add a regression that holds Chrome input idle, drops the browser-service pipe and requires the relay to terminate without waiting for another browser frame.
- Bump package/assembly/file versions to 1.0.73 / 1.0.73.0. Browser extension protocol/version remains 1.3.0.

## 1.0.72 - 2026-09-18

- Show the raw `js_...` session ID directly under each session name in the Agent Sessions list so operators do not need to expand details to identify a chat.
- Render session names and IDs as read-only selectable text with an I-beam cursor, mouse text selection and normal copy behavior while keeping them out of the keyboard tab order.
- Add static XAML and rendered WPF smoke coverage for visible/selectable session identity text; update operator documentation and bump package/assembly/file versions to 1.0.72 / 1.0.72.0.

## 1.0.71 - 2026-09-18

- Move browser execution out of the Agent process: keep the existing flat `browser.*` MCP surface as a proxy, add dedicated `jarvis-browser-service.exe` runtime ownership and a minimal `jarvis-browser-host.exe` Chrome/Edge native-messaging relay, and package/verify both companions for Desktop and CLI.
- Add browser-family routing (`auto`, `dev`, `chrome`, `edge`, `extension`). Loopback targets use an isolated Jarvis dev-browser profile; external calls select a ready non-dev browser so frontend verification cannot leak into the user's normal browser selection.
- Add versioned browser capability negotiation: extension 1.3.0 advertises browser/native-host protocol versions, family, capabilities and persistent instance identity; incompatible extension connections remain non-ready. The Agentâ†”browser-service channel has a separate protocol/capability handshake and retains existing browser tool IDs for client compatibility.
- Enforce rendered frontend verification in production even when no `IRemoteTaskAgenticCoordinator` is configured. Autonomous frontend tasks deterministically collect target, DOM, overlay, console, screenshot and post-interaction evidence; visual tasks also collect desktop/mobile/overflow and structural fidelity evidence. Missing target/browser/evidence fails closed, while explicit Figma/pixel-perfect/reference-image work still requires semantic comparison evidence.
- Add routing/session/frontend regressions, require browser companion executables in publish validation, and bump package/assembly/file versions to 1.0.71 / 1.0.71.0.

## 1.0.70 - 2026-09-17

- Add a bounded immutable `VisualFidelityLedger` covering layout, typography, color, iconography, overflow and interaction-state mismatches; visual/layout frontend completion now requires `VisualFidelity` evidence and unresolved blocking mismatches fail the normal verification gate.
- Make visual fidelity a first-class agentic goal-verifier output so the host converts returned ledgers into typed frontend evidence and feeds unresolved fidelity debt through the existing repair loop.
- Add six stable Codex-parity coding scenarios plus `EngineeringEvidence`, `CodingHarnessEvaluator` and additive `HarnessEvaluator.EvaluateEngineering(...)` metrics for build/test/browser/console/interaction/visual pass rates, corrective loops and evidence counts while preserving historical throughput metrics.
- Add Core regressions for ledger resolution/bounds, visual completion blocking and coding benchmark aggregation; bump package/assembly/file versions to 1.0.70 / 1.0.70.0.

## 1.0.69 - 2026-09-17

- Add `PluginSkillLoader` progressive disclosure for catalog-validated `SKILL.md` roots: bounded metadata discovery, reparse/out-of-root protection, size/UTF-8 validation and per-skill diagnostics; full instructions are decoded only after explicit planner/verifier selection.
- Project compact skill metadata into agentic planning and goal-verification prompts, expose explicit `LoadSelectedSkills(...)` on both contexts, and wire discovery/loading through `PluginRuntimeBootstrap`, `AgentConnection` and Windows startup without executing plugin entry code.
- Add per-session `BrowserObservationTracker` freshness semantics: refs from the latest `browser.read_page/find` generation are invalidated after material browser mutations and stale `ref`/`ref_id` usage is rejected before raw Chrome execution.
- Add Core/Windows regressions for lazy skill loading, outside-root/oversize rejection, skill-context projection and browser ref invalidation; bump package/assembly/file versions to 1.0.69 / 1.0.69.0.

## 1.0.68 - 2026-09-17

- Add deterministic frontend/visual change classification and a fail-closed `FrontendVerificationGate` for autonomous coding tasks. Base rendered proof now requires target identity, rendered DOM/accessibility state, framework-overlay health, console health, screenshot evidence and an interaction/post-state proof; visual/layout work additionally requires desktop, mobile and overflow evidence.
- Feed missing/failing rendered evidence back into the agentic coding prompt as verification debt across bounded goal-repair rounds, and combine that gate with the configured goal verifier before allowing `COMPLETED`.
- Add typed `RemoteTaskSnapshot.verification` protocol summaries and matching strict MCP output schemas for retained evidence, missing kinds and failed kinds while keeping the field optional for legacy/deterministic task JSON.
- Add Core and Server regressions covering classification, latest-evidence semantics, fail-closed frontend completion, full visual completion and schema compatibility; bump package/assembly/file versions to 1.0.68 / 1.0.68.0.

## 1.0.67 - 2026-09-17

- Add vendor-neutral `IRemoteTaskAgenticCoordinator` support for goal-only `AUTONOMOUS` tasks: generated plans are persisted and revalidated, normal step execution/repair remains permission-gated, and final completion now requires an independent goal-verification pass when the agentic coordinator is active.
- Allow failed goal verification to request at most two bounded repair rounds; append and validate those repair steps as part of the durable plan, execute them through the existing runner, and retain bounded goal-verifier artifacts.
- Add `CodingPromptAssembler` with deterministic bounded layers for coding policy, rendered frontend/browser QA policy, resolved workspace, sorted tool capabilities, selected skills, outcomes and verification debt; inject these layers into agentic planning/goal contexts without choosing a model provider or granting permissions.
- Add focused agentic/prompt regressions plus the Codex-parity design/implementation plan documents; bump package/assembly/file versions to 1.0.67 / 1.0.67.0.

## 1.0.66 - 2026-09-17

- Publish human-readable MCP `title` plus matching `annotations.title` for every dynamic Jarvis action and all six `agent_task_*` tools, following the metadata pattern used by mature MCP servers such as Desktop Commander; dynamic titles split namespace/underscore and Pascal/camel-case identifier boundaries.
- Preserve existing read-only/destructive/open-world hints, schemas, permissions, routing and execution behavior; ChatGPT remains responsible for the final compact/collapse presentation.
- Add JSON-RPC `tools/list` regression coverage for task, session and dynamic process actions.
- Bump package/assembly/file versions to 1.0.66 / 1.0.66.0. Production deployment and ChatGPT tool-definition refresh remain separate steps.

## 1.0.65 - 2026-09-17

- Make `_jarvis.sessionHandle` optional for ordinary MCP tools and `agent_task_*`: missing handles now dispatch through a per-call ephemeral execution ID instead of failing `SESSION_REQUIRED` before the local agent. Explicit session/workspace tools still require a validated owner/device-bound handle.
- Keep stateful sessionless resources usable across later prompts with a stable authenticated owner/device isolation scope for process jobs, filesystem read-before-write observations, computer state, per-session adapters, browser suites, scheduler fairness and resource claims; explicit `js_...` sessions retain strict per-session ownership.
- Add resumable `session__stop_work`; remove destructive `session__close` from normal tool discovery while retaining raw/operator/UI close behavior. A stopped session remains readable/resumable; only explicit close is terminal.
- Add pre-dispatch gateway rejection audit records such as `rejected:SESSION_REQUIRED` without logging tool arguments or session handles, plus reason-coded agent reachability states for connect/reconnect/heartbeat/transport diagnostics.
- Add regressions for prompt-to-prompt ordinary calls without handles, sessionless task/process/file/computer/browser continuity, explicit-session isolation, resumable stop-work and rejection auditing.
- Bump package/assembly/file versions to 1.0.65 / 1.0.65.0. Browser extension remains 1.2.0; production deployment remains a separate step.

## 1.0.64 - 2026-09-17

- Add protected application-session handles bound to authenticated owner and agent, schema envelope validation/stripping, persistent metadata/workspace revisions and bounded coordination mailboxes. Missing/foreign/closed sessions fail explicitly; handles are not permissions and metadata never exposes another session's handle.
- Allow an empty agent default workspace. Add session/workspace tools and preserve the accepted request's workspace snapshot when a chat changes its folder. Default edits affect new sessions only.
- Add live revisioned execution settings with default 5 calls/process jobs/durable tasks, fair per-session queues, queue expiry, independent cancellation/status capacity, and server acknowledgement. Reducing limits drains existing work without canceling it; composites do not deadlock at limit 1.
- Enforce owned process/task operations and scoped stop/close, resource coordination for files/repositories/browser/desktop, per-session browser selection/tab groups and per-session desktop service state. Unknown shell effects retain conservative exclusion. Existing-file writes require this session's successful read and a matching content fingerprint; stale writes fail before mutation.
- Add WPF Execution limits and Sessions pages using UI UX Pro Max WPF guidance: inline validation, persisted drafts, acknowledgement visibility, metadata-only session rows, filter/empty/error states, scoped stop/confirmed close, keyboard actions, dynamic high-contrast tokens, and scroll-safe narrow layouts.
- Pin official Microsoft.Windows.Console.ConPTY 1.24.260710001 and ship its native host alongside the matching assets. Fix redirected-parent stdio inheritance, answer the one-time startup handshake, drain final output and retain resources through process cleanup.
- Validate architecture-specific native hosts in Windows publish outputs before packaging; expose an isolated `--pty-only` smoke that loads the actual published ConPTY library and checks final output/exit status without connecting to the live agent.
- Bump package/assembly/file versions to 1.0.64 / 1.0.64.0; vendored bridge assemblies to 1.0.25 / 1.0.25.0; browser extension to 1.2.0. Live deployment is a separate acceptance step.

## 1.0.63 - 2026-09-17

- Add a persistent `Always approve` choice to the local approval dialog only for the constrained `process.start` and `process.spawn` tools; persistence is exact-tool scoped and is written atomically before the active request is approved.
- Keep permanent constrained-process grants separate from ordinary Full permission and scoped capability leases. AgentRuntime/CLI reload the new permission-file v2 format while v1 files remain supported.
- Show active permanent process grants as `Always approved` in Tool permissions with a `Require approval again` revocation action; revocation immediately restores scoped-lease/interactive approval behavior and signals owned activity to stop.
- Clarify Desktop permission copy so Full permission no longer appears to promise bypass of the constrained-process exception; add focused policy, invocation and runtime-reload regressions.
- Bump package/assembly/file versions to 1.0.63 / 1.0.63.0.

## 1.0.62 - 2026-09-16

- Publish object-root `outputSchema` definitions for every dynamic MCP tool and all six `agent_task_*` operations; return matching `structuredContent` on success and tool-level errors.
- Keep ordinary tool text opaque in `{text, isError}`; expose typed task snapshots, artifact pages and errors, and wrap task tool descriptors in `{tools: [...]}` only in structured content. Preserve legacy text and omit unavailable nullable fields.
- Preserve image content without duplicating base64 or local widget HTML in structured results. Correct the existing image adapter to use SDK `ImageContentBlock.FromBytes`, preventing decoded image bytes from being serialized as base64 text.
- Add OAuth/WebSocket contract regressions for discovery, task lifecycle and owner/device isolation, local validation/permission errors, descriptor wrapping, artifact pagination, omitted fields, malformed output types and binary image round-tripping. No permission policy or agent wire-contract changes.
- Bump package/assembly/file versions to 1.0.62 / 1.0.62.0. Live server deployment and ChatGPT tool-definition refresh remain separate from source publication.

## 1.0.61 - 2026-09-16

- Make the Jarvis Agent settings sidebar the single visible navigation surface for `Connection center` and `Tool permissions`, with persistent selected/hover/focus treatment and two-way `SelectedTab` synchronization.
- Keep the existing `TabControl` only as an internal content host: its header strip is removed and the host itself is no longer keyboard-focusable, avoiding a second invisible navigation stop.
- Remove the redundant tab-selection commands, bind the desktop footer version to the running assembly, extend the UI smoke harness with sidebar/content/version regressions, make its layout verification avoid same-thread `ApplicationIdle` deadlocks, and make desktop shutdown tolerate a detached WPF `Application` in the reflection-based smoke host.
- Bump package/assembly/file versions to 1.0.61 / 1.0.61.0.

## 1.0.60 - 2026-09-16

- Add `tool_script.run`, a fresh-engine Jint JavaScript sandbox with statement/memory/time/script/call/argument/output bounds and exactly one host capability: guarded `invokeTool(toolId, argsJson)`; CLR/Node/filesystem/network/process globals are not enabled.
- Fail the complete script when any nested tool call is rejected or fails, even if JavaScript attempts to catch the Promise rejection, and reject recursion into either composite code mode.
- Add bounded adaptive DAG concurrency for independent ready actions only when the live tool registry marks them read-only and non-sensitive; mutating/sensitive actions and repairs remain serialized.
- Centralize Core host-tool descriptors so live runtime, CLI `list-tools` and Desktop permissions expose the same `tool_program`, `tool_script` and developer tools.
- Upgrade Harness V2 with production-bootstrap/process/thread/plugin/protocol/doctor/safe-script/parallel-DAG groups, schema-v2 throughput/p95 scenario metrics and bounded p50/p95/max real tool-latency metrics; bump package/assembly/file versions to 1.0.60 / 1.0.60.0.

## 1.0.59 - 2026-09-16

- Activate a managed plugin runtime that hot-reloads validated local manifests into the live dynamic tool catalog while retaining the last-known-good snapshot when validation fails.
- Bind declared interrupt/stop/subagentStop hooks only to explicit host-supplied implementations and isolate failures per plugin so cleanup fan-out continues.
- Extend manifest validation with optional maximum Agent compatibility, contained skill roots, bounded MCP dependency metadata and provenance while retaining SHA-256 entry pinning and no arbitrary code loading/downloading.
- Add atomic local install/update with rollback plus manifest-only uninstall; entry payload cleanup remains explicit so shared/local artifacts are not deleted implicitly.
- Extend redacted doctor metadata with plugin skill-root/MCP-dependency counts; add runtime/hot-reload/package/hook production-bootstrap regressions and bump package/assembly/file versions to 1.0.59 / 1.0.59.0.

## 1.0.58 - 2026-09-16

- Add a profile-local SQLite thread runtime with append-only project/thread event journals, persisted turns/items/artifact references, goals/sections and parent/fork-event lineage.
- Add durable per-thread queue add/update/delete/reorder/start operations and bounded project search; queue rows are materialized for ordering while every mutation is also journaled.
- Add non-destructive compact/rollback checkpoints: default timeline projection may hide compacted events, while audit reads can still include the complete immutable event history.
- Publish seven production `thread.*` tools through AgentRuntime, CLI discovery and Desktop permission catalog with selected-project scope guards and bounded schemas.
- Add persistence/reopen, compaction, queue/fork/search and production-bootstrap regression coverage; bump package/assembly/file versions to 1.0.58 / 1.0.58.0.

## 1.0.57 - 2026-09-16

- Add `process.spawn` for exact argv execution without an inserted shell, bounded environment overrides and optional Windows ConPTY sessions while retaining `process.start` as the compatibility shell wrapper.
- Add `process.write_stdin` and `process.resize_pty`; `process.read` remains cursor-compatible and now includes bounded structured stdout/stderr/pty/system events alongside combined output.
- Create Windows ConPTY children suspended, attach them to the existing kill-on-close Job Object before resume, and retain Pause/disconnect/permission-revocation cleanup so interactive jobs cannot escape Agent ownership.
- Extend Task Gateway managed-process handling and scoped capability leases to `process.spawn`, including token-wise argv command-prefix matching.
- Add regression coverage for argv/environment execution, stdin, ConPTY resize/cancel and spawn capability leases; bump package/assembly/file versions to 1.0.57 / 1.0.57.0.

## 1.0.56 - 2026-09-16

- Add additive agent capability protocol v2 negotiation in hello/welcome while retaining `WireMessage.version = 1` for legacy frame compatibility; current negotiated features are Task Gateway v1, catalog synchronization and capability leases.
- Add redacted `AgentDoctor` operational diagnostics for package/assembly drift, protocol/capabilities, catalog identity/tool count, plugin metadata health, permission-store/grant/lease counts, bounded task-snapshot health/count and local process/computer/browser readiness.
- Add `jarvis-agent doctor --json`; the command emits no credentials, raw local paths, permission/lease/session identifiers, plugin manifest content or tool arguments/results and returns a non-zero diagnostic status when a checked subsystem is unhealthy.
- Preserve existing legacy peers that omit protocol metadata and cover v2 negotiation plus doctor redaction/invalid-plugin behavior with regression tests.

## 1.0.55 - 2026-09-16

- Wire the existing adaptive Task Gateway extension point and pinned local plugin catalog into the production Windows `AgentRuntime` composition root; the default coordinator may repair only installed read-only/non-sensitive steps and cannot broaden tool arguments or permission.
- Add live catalog synchronization: registry changes send generation/digest/descriptors, the server validates/persists and acknowledges them, later calls are pinned to the acknowledged catalog identity, and stale calls fail locally before tool/schema execution.
- Add expiring session/turn capability leases with workspace and command-prefix constraints. `process.start`/future `process.spawn` require a matching invocation-time lease for Full Permission rather than treating one saved arbitrary-process tool grant as unconstrained authority.
- Reuse the existing permission-revocation cancellation path for lease expiry/revocation, preserving local Arm/Pause and no-replay behavior.
- Add production-composition, catalog-race/stale-state and capability-lease regression coverage; document the runtime-closure architecture and security boundary.

## 1.0.54 - 2026-09-16

- Add `developer.symbol_search`, a bounded workspace-scoped source/text search that skips VCS/build/dependency directories and returns structured file/line matches.
- Add `developer.test`, a sensitive/mutating fixed `dotnet test` wrapper with workspace path validation, cancellation/owned-process cleanup, bounded stdout/stderr and structured passed/failed/skipped/total parsing.
- Add a DAP adapter launcher/session contract that validates adapter/workspace inputs and owns only the process it starts; stop/cancellation kills that owned adapter and no arbitrary attach/injection API is exposed.
- Add `HarnessEvaluator` machine-readable metrics plus `scripts/Run-HarnessEvaluation.ps1`, which runs deterministic real regression groups for dynamic catalogs, policy/pause, adaptive no-replay, tool code mode/plugins, delegation/SQLite memory, developer tools, stale Computer Use state and task transport robustness.
- Publish the two developer tools through the dynamic Agent host so they retain the same local schema, Arm/Pause, exact-permission and approval boundaries as other tools.

## 1.0.53 - 2026-09-16

- Add durable task lineage (`parentTaskId`, `rootTaskId`, `depth`) to task snapshots and persist it across agent restart/reopen while preserving top-level create digest compatibility.
- Add bounded child-task creation: same owner/device/project, child execution mode may only stay equal or narrow, maximum depth 3 and maximum 8 direct children per parent.
- Add `RemoteTaskDelegation.JoinAsync` for bounded fork/join coordination with cancellation and terminal-state polling; expose optional `parentTaskId` through REST and `agent_task_create` MCP input.
- Replace the misleading in-memory `SqliteMemoryStore` with a real SQLite store using WAL, parameterized queries, owner/project/namespace partitions, provenance, upsert, TTL expiry and bounded search.
- Pin SQLite dependencies to `Microsoft.Data.Sqlite.Core` 10.0.11 / `SQLitePCLRaw` 2.1.12 to avoid the 2.1.11 high-severity restore advisory observed during RED/GREEN work, and disable connection pooling so store disposal releases database files deterministically.

## 1.0.52 - 2026-09-16

- Add `tool_program.run`, a bounded JSON interpreter with call/set/if/forEach/assert/return operations and hard instruction/tool-call/time/output budgets; it has no eval, shell escape or direct OS API.
- Route every nested program call back through the existing guarded local invoker so nested tools independently enforce installed schema, Arm/Pause, exact permission and approval policy; recursive program calls are rejected.
- Add composite-tool scheduling so the outer orchestrator releases execution/interactive slots after approval before nested calls, avoiding nested-call semaphore deadlocks without weakening nested policy.
- Add local plugin manifest/catalog contracts with min-agent-version checks, entry-file SHA-256 pins, bounded declarations, supported lifecycle hook names and path-traversal rejection.
- Bind plugin declarations only to locally supplied implementations and hot-project validated plugin tools into `DynamicToolRegistry`; manifests do not download or load arbitrary remote code.

## 1.0.51 - 2026-09-16

- Add validated adaptive DAG contracts plus an async plan/execute/verify/replan loop that never replays already verified actions.
- Bound repairs to the failed logical action and a maximum repair budget; replacement actions keep the same logical ID and cannot introduce unmet dependencies.
- Add optional Task Gateway adaptive coordination for `AUTONOMOUS` tasks only. Normal/read-only task execution remains deterministic, and cancellation/timeout is never automatically repaired.
- Validate gateway repair replacements for logical ID/stage, installed tool/schema and existing local permission/approval boundaries before execution.
- Preserve default behavior when no adaptive coordinator is configured; the gateway does not silently invent an LLM planner.

## 1.0.50 - 2026-09-16

- Add opaque per-session computer observation state IDs and generations; stale, evicted, invalidated or cross-session state fails closed before desktop input reaches the baseline tool.
- Wrap `computer.computer_batch` with a required current `stateId`, strip Jarvis metadata before vendor dispatch, and invalidate the state after dispatch so coordinates cannot be blindly reused.
- Add `computer.get_state` with foreground-window identity, focused UI Automation metadata and a bounded accessibility-tree snapshot; UIA access failure returns partial state without escalating privileges.
- Append fresh state metadata to successful standalone screenshots and invalidate all computer state on local Pause/owned-activity stop.
- Preserve existing app grants, denied-app handling, Arm/Pause, local approval and Full Permission boundaries.

## 1.0.49 - 2026-09-16

- Add a runtime `DynamicToolRegistry` with immutable snapshots, catalog generations, canonical SHA-256 descriptor digests and precompiled local schemas.
- Make ordinary remote calls and Task Gateway validation resolve the current installed-tool snapshot at execution time while preserving Arm/Pause, schema, approval and exact-permission gates.
- Add optional thread/turn correlation to the wire execution context and a local lifecycle hub for interrupt/stop/subagent-stop cleanup notifications.
- Add release-version verification so `VERSION`, root package/assembly/file versions, README heading and the newest CHANGELOG release cannot silently drift.
- Preserve no-replay semantics and keep dynamic discovery non-authoritative for permission: replacing a catalog never grants tool consent.

## 1.0.48 - 2026-09-16

- Add an authenticated Task Gateway over the existing outbound agent WebSocket, with additive task-v1 capability negotiation; older agents retain ordinary tool calls.
- Expose create, submit-plan, status, paged artifacts and cancellation HTTP APIs plus six OAuth-device-bound MCP task tools and canonical installed-tool schema discovery.
- Run client-supplied engineering plans through the same installed-tool schema, local Arm, standing-permission and explicit-approval gates as ordinary tool calls. Task modes do not grant permissions.
- Persist bounded task snapshots and text artifacts atomically on the agent; repeated identical IDs do not replay actions, changed payloads conflict, and interrupted work never automatically resumes.
- Wire real owned process start/read/cancel to step execution and wait for actual exit codes. Preserve partial output on timeout/cancel, stop later stages after failure, and permit bounded retries only for non-sensitive read-only tools.
- Distinguish FAILED task deadlines from INTERRUPTED transport loss. Retain original README/changelog history, use assembly-derived health/CLI versions, and align package/assembly/file versions at 1.0.48 / 1.0.48.0.
- Add offline cache-only packaging and a full-solution build before release tests. Keep NoRestore semantics consistent for agent and server publishing.
- Scope: goal-only requests remain NEEDS_PLAN until a client supplies steps. This release is not a configured LLM planner or SQLite memory implementation, does not deploy/restart live services, and makes no Codex-parity claim. See docs/AGENT-TASK-GATEWAY.md and docs/BUILD-STATUS.md for executed evidence.


## 1.0.23 - 2026-09-15

- Recognize the seven required System.Private.* framework DLL filenames during packaging; continue rejecting private configuration, credentials and font binaries.
- Detect Windows through the runtime platform rather than the optional OS environment variable when packaging the Agent.
- Add multi-folder selection, remove/additional-folder management and primary-folder selection to the Agent GUI.
- Persist additionalDirectories with backward compatibility for the existing single-workspace profile; pass them through connection and native tool contexts. CLI configure supports the same folders.
- Add an optional workingDirectory to managed jobs; shell/process commands are not confined by a project-directory sandbox.
- Integrate the supplied Jarvis icon in the executable, main window, sidebar, tray and local dialogs.
- Add multi-directory/path/profile regression tests and bump package/assembly versions to 1.0.23 / 1.0.23.0.
- Scope limitation: workspace-guard removal and the full-permission tab were blocked by the editing platform and are NOT part of this release. Existing approvals and file guards remain; unfinished permission integration was removed.

## 1.0.22 - 2026-09-15

- Add tool-card checkboxes, select all filtered tools, clear selection, and confirmed bulk publish/disable actions.
- Add an admin/CSRF protected bulk API; validate revisions and installed capabilities before atomically updating availability and audit records. No automatic publishing.
- Replace the 30-minute local-control lease with an explicit process-local arm state that lasts until Pause, manual Disconnect or Exit. Restart always starts paused.
- Temporary transport reconnects keep the local arm choice, cancel interrupted jobs and never replay them. Per-tool consent, call deadlines and authentication stay unchanged.
- Remove the countdown/lease timer from Desktop and align CLI prompts. Assembly/FileVersion 1.0.22.0.
- Execution evidence for build, test, package and deployment will be recorded in docs/BUILD-STATUS.md.


## 1.0.21 - 2026-09-15

- Fix Chromium OAuth consent navigation: retain same-origin form submission and permit the exact validated client callback origin only on the consent document.
- Keep default CSP, PKCE, exact redirect registration, device ownership and CSRF checks enabled; no wildcard or global security-policy relaxation.
- Add consent CSP regression coverage and native Chromium navigation verification; do not confuse an HTTP 302 test with browser navigation success.
- Bump package/assembly/file versions to 1.0.21 / 1.0.21.0. Final executed evidence is recorded in docs/BUILD-STATUS.md.

## 1.0.20 - 2026-09-15

- Publish the existing /connect/register DCR endpoint in both OpenIddict discovery documents with the supported public-client token authentication method none.
- Use the OpenIddict 7.7 HandleConfigurationRequestContext extension point; construct metadata URLs from the configured issuer, not Host headers.
- Stop advertising openid because the consent flow issues only MCP access/refresh grants. Preserve PKCE S256, exact callback allowlists, CSRF, resource/device binding and token validation.
- Add discovery-driven OAuth/MCP integration regression tests and a non-secret verification script; document ChatGPT Dynamic Client Registration and user-defined client setup.
- Bump package/assembly/file versions to 1.0.20 / 1.0.20.0. No production credential rotation or wildcard callback policy is part of this patch.


## 1.0.19 - 2026-09-15

- Include all four reused vendor projects in the root and Agent solutions so Visual Studio owns their restore/build graph; preserve their project references and all tool implementations.
- Reproduce the missing Agent Windows reference assembly; the initial vendor restore assets contain NU1012 with an unversioned Windows platform, preventing dependent build outputs from completing.
- Remove the redundant ProtectedData PackageReference only from Agent Windows. Windows desktop framework supplies it; vendor Host retains its required package.
- Retain the existing standalone JarvisCode.App host exclusion; do not delete tool DLLs or disable reference assembly generation.
- Add Verify-AgentReferences.ps1 to verify complete solution membership, canonical Windows restore targets, restore errors and versioned reference assemblies; retain Verify-AgentOutput.ps1 for standalone-host exclusion checks.
- Bump package/assembly/file versions to 1.0.19 / 1.0.19.0. Verification results are recorded in docs/BUILD-STATUS.md after execution.


## Unreleased - Agent build output fix (2026-09-15)

- Exclude the standalone JarvisCode.App executable/deps/runtimeconfig from agent Debug and Release build copy lists as well as publish output.
- Clean only the three exact obsolete filenames from existing agent output folders; preserve required tool DLLs, PDB symbols, assets and the standalone vendor project.
- Add scripts/Verify-AgentOutput.ps1 to check for unwanted host files and missing runtime dependencies.
- Scope the build policy to Jarvis.Agent.Desktop, Jarvis.Agent.Cli and Jarvis.Agent.Windows; skip filesystem cleanup during design-time builds.

## 1.0.18 - 2026-09-14

- Preserve OAuth authorization parameters in the consent POST body, including PKCE, state and resource. Keep CSRF and local device checks enabled.
- Register MVC view/antiforgery services required by the consent validation filter; do not bypass CSRF.
- Add browser-form OAuth regression coverage for state escaping, CSRF, deny, PKCE/resource failures, replay and refresh.
- Handle concurrent WebSocket disposal during disconnect/cancellation without an unhandled exception.
- Exclude only the unused standalone JarvisCode.App executable manifests from Agent publish; retain its tool assembly and duplicate-file validation.
- Apply the Window theme explicitly to the derived WPF main window after a real Windows render revealed the missing background.
- Make package/export names follow VERSION and add an existing-service upgrade script with health-gated command rollback; private server configuration and data remain in place.
- Synchronize assembly/file/package versions at 1.0.18 / 1.0.18.0. Build, regression and runtime evidence will be recorded in docs/BUILD-STATUS.md after execution.

## 1.0.17

### Added
- Production deployment baseline for Jarvis MCP Server.
- linux-arm64 deployment notes.
- MCP Streamable HTTP deployment documentation.
- Agent local build baseline.

### Security
- Private certificates and OAuth secrets must remain external runtime configuration.

### Commit
feat(jarvis): prepare v1.0.17 agent build baseline


## 1.0.47

- Add autonomous execution loop tests.
- Validate retry policy behavior.
- Update agent harness documentation.
- Add runtime identifiers and assembly version alignment for agent packaging.
- Fix agent publish target resolution for win-x64 packaging.
- Allow publish restore to resolve runtime assets when package generation is executed.
- Align package metadata with VERSION 1.0.47.


