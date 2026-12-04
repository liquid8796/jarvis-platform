# jarvis-mcp-server

See [root README](../README.md), [OAuth](../docs/OAUTH-MCP.md), [task gateway](../docs/AGENT-TASK-GATEWAY.md) and [OCI deployment](../docs/DEPLOYMENT-OCI.md). Current package: **1.0.120**, assembly/file: **1.0.120.0**. Source publication and local packaging do not deploy or restart the live service.

## Separate Agent connection origin (1.0.120)

Set optional `Jarvis:AgentOrigin` in the external private server configuration (or `Jarvis__AgentOrigin` in the environment) to advertise a separate HTTPS origin during device enrollment and token rotation. For example, `https://192.0.2.10` connects an Agent directly to an IP without changing the web/MCP URL in `Jarvis:PublicOrigin`. Omitting it keeps the existing behavior.

The Agent appends `/agent/connect`; configure that route on the IP's TLS virtual host. The address must have a publicly trusted certificate covering the IP, with automatic renewal. Do not disable certificate validation or use plain HTTP. OAuth discovery, issuer and resource continue to use `PublicOrigin`; existing device IDs/tokens and Agents remain compatible. See the [deployment runbook](../docs/DEPLOYMENT-OCI.md#shared-ingress).

## Application-session deletion revocation (1.0.103)

The server negotiates `application-session-deletion-sync-v1` with matching Agents. Each deletion message carries only bounded session-ID/timestamp rows; `WsAgentRouter` supplies the authenticated owner and enrolled device, then persists monotonic tombstones in schema-v3 `ApplicationSessionTombstones`. `McpGateway` checks this index after validating a protected handle and before dispatch, returning `SESSION_DELETED` even when the Agent is offline.

The migration is additive and preserves existing OAuth, device, catalog, task, audit and Data Protection state. Replayed batches are idempotent. Older Agents simply do not negotiate the capability; a new Agent retains local tombstones and replays them after it reaches a capable server.

## Connection profile and whoami (1.0.98)

`jarvis__profile` is the designated authenticated OpenAI profile tool; `jarvis__whoami` provides a separate safe account/device/server diagnostic projection. Both accept only `{}`, need no application session/Agent connection/Arm, and use the validated OAuth owner/device binding rather than caller-supplied IDs. For a single-device grant, the profile ID is the persisted device enrollment UUID. An explicit all-devices grant has an account-level profile ID. Use `jarvis__list_devices` to discover authorized PCs and `session__open({"device":"Liquid"})` to open a session on the named PC. Detailed output and identity stability/security/refresh rules are documented in [API](../docs/API.md#oauth-connection-profile-and-identity--1098).

These server-owned names are always advertised, reserved against Agent/policy collisions and excluded from local Agent/task/generic-call surfaces. Deploy only the server for this feature; older Agents and current grants remain compatible. Invalid identity arguments return a text-only MCP error rather than an invalid profile-shaped structured result; successful results carry identical structured and JSON-text objects.

## Unity public-name migration (1.0.97)

Selected-device manifests are normalized so the six canonical `unity.*` capabilities publish as `unity_list_tools`, `unity_call_tool`, `unity_list_resources`, `unity_read_resource`, `unity_list_prompts`, and `unity_get_prompt` even when an older Agent still advertises the unprefixed names. Reconciliation renames only persisted rows whose current name is the exact historical default; administrator aliases are preserved across Auto, Published, and Hidden policies.

For stale ChatGPT turns, the gateway still resolves the six historical unprefixed names to their canonical Unity IDs. New discovery responses and the admin catalog expose only the prefixed names.

## Catalog lifecycle and availability filters (1.0.90)

The persisted `Tools` table is now a policy mirror, not an append-only history. Startup and every relevant manifest/account lifecycle event reconcile it against the union of enrolled device manifests: current capabilities are added or refreshed, while capabilities absent from every device are deleted. A central retired-ID list additionally removes the mutation/shell/process/public-computer tools replaced in 1.0.89, even if an older Agent still advertises them. Add future intentionally removed canonical IDs to `AgentToolCatalogRules` so deployment startup cleans their rows before serving the admin UI.

The admin Tool Catalog supports **All / Auto / Hidden / Published** filtering. Search, counts, checkbox selection and bulk policy actions operate on the combined visible scope. **Sync catalog** reports added, refreshed and removed counts; normal synchronization also runs automatically and emits the existing MCP tool-list change notification when needed.
## Live dynamic tool surface (1.0.88)

The selected OAuth-bound device's live capability manifest is the runtime source of truth. Missing policy rows mean **Auto**, so newly added Agent tools become discoverable without an Import/Enable pass. **Published** retains an explicit public name/description; **Hidden** blocks direct discovery, live search, generic invocation and task-plan use.

Initialize-based MCP clients run statefully, advertise `tools.listChanged=true`, and receive `notifications/tools/list_changed` after Agent catalog or admin-policy changes. Every client also gets permanent `jarvis__tool_search` and `jarvis__tool_call` tools. They resolve canonical IDs and schemas from the selected device at call time, so a chat with a stale direct tool list can still discover and invoke a tool added after the chat started.

The generic fallback does not grant authority. Calls still pass device routing, current Agent catalog generation/digest checks, Arm/Pause, schema validation, local permissions/approval, session ownership and execution-resource scheduling. Database schema v2 is additive: it keeps the legacy `Enabled` column as a compatibility mirror and adds `PublicationMode`; no database recreation is performed.

## MCP output contracts (1.0.62)

Every tool advertised by `tools/list` now includes an object-root `outputSchema`. Ordinary Agent tool-level results include matching `structuredContent`, including validation, local permission and execution errors. The strict server-owned identity tools added in 1.0.98 instead omit structured output on errors so a failed request cannot resemble an authenticated profile. HTTP/OAuth or JSON-RPC protocol failures remain protocol failures, not fabricated successful tool results.

- Ordinary installed tools and `jarvis__tool_call` expose `{ "text": "...", "isError": false }`. `jarvis__tool_search` exposes a typed `{ "tools": [...] }` result. Text remains opaque; existing text blocks and image blocks stay in `content`. Image data is encoded through the SDK's `ImageContentBlock.FromBytes` factory and is not duplicated in structured output. Local widget HTML is not exposed.
- `agent_task_create`, `agent_task_plan`, `agent_task_get` and `agent_task_cancel` expose the existing `RemoteTaskReply` with a typed task snapshot or error. A task whose status is FAILED can still be read successfully; only an operation-level error sets the MCP error flag.
- `agent_task_artifacts` describes the task snapshot, artifact array, optional `nextOffset`, and error fields. Null wire members are omitted. Artifact exit codes can be negative; adaptive attempts are not incorrectly capped at the per-step retry limit.
- `agent_task_tools` exposes `{ "tools": [...] }` while its legacy text remains the original descriptor array. All task operations also support `{ "error": "..." }` for local validation/exception results.

Schemas are cached, self-contained, use JSON Schema 2020-12 vocabulary and are validated against real OAuth/WebSocket responses in `AgentTaskMcpTests`. Input schemas, tool names, owner/device authorization, local approval/Arm/Pause policy and agent wire contracts are unchanged. Object roots intentionally retain compatibility with the tested MCP 2025-11-25 protocol even though newer revisions support broader JSON shapes.

After deployment, new Agent capabilities default to Auto and do not require a manual Import/Enable pass. Stateful MCP clients are asked to refresh direct definitions with `tools/list_changed`; clients that do not refresh still retain the permanent live search/call fallback. A source push alone does not upgrade a running server or Agent.

Protocol reference: https://modelcontextprotocol.io/specification/2025-11-25/server/tools

ChatGPT app updates: https://help.openai.com/en/articles/12584461-developer-mode-and-mcp-apps-in-chatgpt

Executed build/test evidence: [BUILD-STATUS.md](../docs/BUILD-STATUS.md).
