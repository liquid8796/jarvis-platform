# Computer Use V3

Version 1.0.123 rebuilds the Windows `computer_use` tool (canonical ID `computer_use.computer_use`) for speed, accuracy and
collaboration, using OpenAI's Skydive (December 2026) as the reference point. Skydive is fast because it replaces the
screenshot → act → screenshot loop with a continuous view and a rebuilt model-to-computer bridge, draws on the screen to
guide the user, yields to the user's own mouse and keyboard, stops on Esc twice, and pauses before irreversible actions.
MCP is request/response, so Jarvis cannot stream video; instead it removes round trips and tokens, and adds the
collaboration and safety behaviours.

The observation-binding rules from [Computer Use Observation V2](COMPUTER-USE-OBSERVATION-V2.md) still apply: every input
call consumes the current `observation_id`, and coordinate input also needs the matching `screenshot_id`.

## What changed

| Area | Before (1.0.92) | Now (1.0.123) |
|---|---|---|
| Screenshot transport | Full-resolution PNG, and the same image again as a `data:` URL inside the JSON text (sent up to three times per MCP reply) | One JPEG image block (PNG on request), downscaled to `max_image_size` (default 1366 px); JSON carries metadata only |
| Coordinates | Window pixels | Pixels of the returned screenshot; Jarvis maps them back through the observation's scale |
| Accessibility | Uncached traversal (about ten cross-process reads per element), JSON objects, 50 000-character document text by default | One subtree-cached UI Automation call per root, `named`/`interactive`/`all` filters, compact indented text, 4 000-character text budget |
| Input per call | One action | `batch` of up to 50 steps with live `target` selectors, `wait_for` and per-step guards |
| After input | Optional fresh observation | `effect` summary (visual change and region, settled, focus, foreground and new windows, title) plus optional `return_state` |
| Focus | Every observation activated the window | Observations never activate the window; UI Automation actions send no pointer or keyboard input (some providers, such as WPF text boxes, still bring their window forward); pointer and keyboard steps activate robustly |
| Popups | `PrintWindow` missed menus and dropdowns | `capture: auto` copies the screen when the window is uncovered (menus visible) and renders it in the background otherwise; owned dialogs and popup menus are included in the accessibility tree |
| Activation | Plain `SetForegroundWindow` (fails from a background Agent) | Thread-input attachment, then an injected placeholder key (no Alt tap, so no stray menu activation in the user's window), then verification |
| Drag | Straight line between the first and last point | Every path vertex is followed with interpolated motion |
| Keys | Limited key map, no extended-key flag | DOM, xdotool and Windows key names, punctuation through the active layout, extended keys, sequences, repeat and hold |

Measured on the same machine against an out-of-process 1600×1000 WPF window with about 830 UI Automation elements
(opt-in benchmark `ComputerUseBenchmarkTests`, `JARVIS_COMPUTER_USE_BENCH=1`):

| Observation | 1.0.122 | 1.0.123 |
|---|---|---|
| Screenshot only | 147 ms, 172 753 text characters | 37 ms, 566 text characters |
| Screenshot + accessibility | 1 483 ms, 247 965 text characters | 832 ms, 21 056 text characters |

A three-step batch plus a full fresh observation completes in about 2 s in a single tool call.

## Observe

- `get_window_state`: one window (`window: {id}` from `list_windows`, or `{app}` / `{title}` to pick the frontmost match).
  `include_text: true` adds the accessibility tree, the focused element, selected text and document text.
  `annotate_elements: true` draws numbered boxes on the screenshot (set-of-marks) so the model can answer with an
  `element_index`. `capture`, `max_image_size`, `image_format` and `image_quality` tune the image.
- `get_screen_state`: a whole display (`display` from `list_displays`, default: the display of the foreground window). Windows
  of denied or ungranted applications are painted over when grants are required. The reply lists visible windows.
- `find`: searches the live tree by `target` selector or `query` text and returns the matches as a new accessibility
  observation whose `element_index` values refer to those matches.
- `zoom`: a sharp crop of a screenshot region. Zoom pixels are not action coordinates.
- `watch`: a filmstrip of 2–8 frames over time plus a fresh observation, for animations, progress and loading.

Compact tree lines look like `[12] Button "Save" id=SaveButton @120,40,80,24 focused can=invoke`, where `@x,y,w,h` uses
screenshot pixels. The `named` filter drops unnamed layout containers and labels that only repeat their parent's name.

## Act

Single actions and `batch` steps: `click` (`button`, `click_count`, `modifiers`), `double_click`, `right_click`, `move`,
`drag` (`path`, or a source plus `to_element_index` / `to_target` / `to_coordinate`), `scroll` (`scroll_direction` and
`scroll_amount`, or `delta_x` / `delta_y`), `press_key` (`key`, `keys`, `repeat`, `hold_ms`), `type_text` (`method: auto |
keys | paste`), `set_value`, `perform_secondary_action` (`invoke`, `expand`, `collapse`, `toggle`, `select`,
`add_to_selection`, `remove_from_selection`, `scroll_into_view`, `focus`), `activate_window`, `window_action`
(`minimize`, `maximize`, `restore`, `bring_to_front`, `close`, `move`, `resize`), `wait`, `wait_for`, `clipboard_read`,
`clipboard_write` and `annotate`.

A target can be:

- `element_index` from the consumed observation;
- a live `target` selector `{name | name_contains | role | automation_id | class_name | value_contains | index}` resolved when
  the step runs, so it stays valid while the UI changes during a batch;
- a `coordinate` in screenshot pixels. Inside a batch, coordinates always refer to the screenshot taken before the call.

`wait_for` waits for `{type: element, state: appears | disappears | enabled | focused}`, `{type: window, state: appears |
disappears}`, `{type: title, state: contains | not_contains}` or `{type: screen, state: stable | changed}` instead of
blind sleeps. A failed wait stops the batch unless `stop_on_error: false`.

`set_value` and `perform_secondary_action` use UI Automation patterns, so they neither move the pointer nor change focus.
`InvokePattern` runs on a worker with a timeout because some applications block it until a modal dialog closes; the step
then reports `pending: true`.

`type_text` with `method: paste` (or `auto` for 200+ characters when the clipboard-write grant allows it) pastes through
the clipboard only when the user's clipboard holds unmarked plain text or nothing. The pasted text is marked to stay out
of clipboard history and cloud sync, and the user's text is restored afterwards (once, even when pastes overlap);
otherwise, including when the clipboard holds privacy-marked text such as a password, the text is typed.

Example:

```json
{
  "action": "batch",
  "window": { "app": "notepad", "id": 12345 },
  "observation_id": "obs_0123456789abcdef0123456789abcdef",
  "actions": [
    { "action": "press_key", "key": "ctrl+s" },
    { "action": "wait_for", "condition": { "type": "window", "title_contains": "Save as" }, "timeout_ms": 4000 },
    { "action": "type_text", "text": "report.txt" },
    { "action": "press_key", "key": "enter" }
  ],
  "return_state": "screenshot"
}
```

Note that `wait_for` resolves elements in the target window and its owned dialogs; to act inside a separate top-level
dialog, observe that window (its ID appears in `effect.new_windows`).

## Feedback

Every input reply includes `effect`, measured once the screen settles (`settle_ms`, default 300 ms, or 800 ms with
`return_state`): `visual_change` (fraction of the frame), `changed_region` in screenshot pixels, `settled`, the focused
element, a changed title, a foreground window from another process, and new top-level windows. `return_state:
screenshot | accessibility | full` returns the next observation in the same reply. Batches report `status`
(`completed`, `partial`, `failed`, `interrupted_by_user`, `cancelled_by_user`, `stopped`), per-step results and the first
error.

## Collaborate

- `annotate` draws circles, rectangles, arrows, points, notes and freehand paths on the user's screen, anchored to
  elements, selectors or screenshot pixels, for `duration_ms` (default 8 s, at most 10 minutes). The overlay is a
  click-through, never-activated layered window excluded from screen capture (`WDA_EXCLUDEFROMCAPTURE`), so it never
  appears in Jarvis' own screenshots. `clear_annotations` removes the session's drawings; Pause and session stop clear them too.
  Annotations are hidden while any Jarvis window (an approval or access prompt) is visible, so nothing can point at or
  relabel a prompt, and no overlay drawing ever covers a denied application's window.
- `visualize: true` flashes each pointer or keyboard action.
- `speed: fast | balanced | deliberate` paces cursor glides, typing and step delays so a person can follow.
- While Jarvis drives the desktop, a small pill at the top of the display reads "Jarvis is using this PC · Esc Esc to stop".

## The user stays in control

- Jarvis tags its own `SendInput` events. Low-level mouse and keyboard hooks are installed while Jarvis drives the desktop
  and for 30 s afterwards; they record only timestamps, never keystrokes. Any other movement, click, wheel or key press
  ends the run before the next step with `USER_INTERRUPTED`; the model should let the user finish and observe again.
  Injected reserved or unassigned virtual keys are ignored: UI Automation itself injects one (`0xB9`) to activate a
  background window during pattern calls, and utilities such as AutoHotkey use them as no-op mask keys.
- Esc twice within one second, with no other input in between, raises `EMERGENCY_STOP`: the run stops, annotations are
  cleared and Jarvis Agent pauses local control exactly like the tray Pause command (audited as
  `COMPUTER_USE_EMERGENCY_STOP`). This also works between tool calls during the linger period, while the model is thinking.
- Clicks or UI Automation invokes on elements whose names look irreversible (send, delete, pay, purchase, transfer,
  confirm, uninstall, and Vietnamese equivalents such as gửi, xóa, thanh toán, chuyển tiền) and chords such as
  `shift+delete` or `ctrl+enter` show a 2-second on-screen countdown first. Esc or moving the mouse cancels it with
  `CANCELLED_BY_USER`, which the model must not retry. If the overlay is unavailable, the reply notes that no review was possible.

## Safety checks before input

- Grants: the window's application must hold the tier the steps need (click for plain left clicks and scrolling, full
  for typing, keys, right/middle/modified single or double clicks and drags). Clipboard steps and explicit paste request
  the clipboard grants, and system shortcuts (`alt+tab`, `win+r`, `ctrl+alt+delete`, ..., and every Windows-key chord)
  request `systemKeyCombos`; key aliases such as `lwin`, `lalt` or `control` are normalized before the check. Local Full
  permission bypasses grants but never denied applications.
- Display-scope pointer input checks the grant of the application under each point; display-scope keys check the
  foreground application.
- Window-scope pointer input activates the target and refuses (`TARGET_OCCLUDED`) when another process' window would
  receive the click. Keyboard input is refused (`FOREGROUND_LOST`) unless the target or its own dialog has focus, and
  this is re-checked (with the user-takeover monitor and, for display scope, the foreground grant) before every chord,
  every typed batch and every 30 ms while a chord is held, so a sequence stops and releases its keys the moment focus
  moves elsewhere or the user takes over.
- Paste never holds privacy-marked clipboard content (as set by password managers); such text is typed instead, and
  overlapping pastes share one saved original so the user's clipboard is restored exactly once.
- `effect.focused` reports the focused element only for the target or an application the screenshot shows unmasked;
  denied applications are hidden from `foreground` and `new_windows`. Only Jarvis' own click-through overlay is exempt
  from masking; other processes' click-through windows are masked like any other window.
- After the user takes over (`interrupted_by_user`, `stopped`, `cancelled_by_user`) no `return_state` observation is
  taken, so Jarvis never restores or re-activates a window the user just moved away from.
- Elevated applications (`ELEVATED_TARGET`) are refused up front because Windows UIPI drops lower-integrity input.
- Coordinate steps are refused when the window moved or resized, or when more than 30 % of the frame changed since the
  screenshot (`STALE_OBSERVATION`). The live frame is masked exactly like the screenshot, so ungranted windows neither
  trip this check nor leak their activity through `effect`.
- Held keys and buttons are always released when a step fails or the run is cancelled.

## Verification

- `CodexComputerUseToolTests` drive an in-process WPF window through UI Automation: compact trees without inline base64,
  live-selector batches, observation consumption, `find`, `wait_for`, review cancellation, user interruption, emergency
  stop, grant refusal, annotation mapping, zoom, chord parsing and alias canonicalization, step tiers and grant flags,
  display-scope coordinates while ungranted windows are masked, exact absolute-coordinate mapping, sensitive-label
  classification and descriptor size limits.
- `ComputerUseRealInputTests` (opt-in, `JARVIS_UI_INPUT_TESTS=1`, run on an idle desktop) send real pointer and keyboard
  input into a test window, including a click through a downscaled screenshot, verify that Jarvis' own input never trips
  the takeover monitor, that UI Automation actions on a background app and injected placeholder keys do not either, that
  foreign mouse input interrupts and releases a held chord at once, that Esc twice stops, and that the overlay is visible
  to the user, excluded from screen capture and hidden while a Jarvis window is open.
