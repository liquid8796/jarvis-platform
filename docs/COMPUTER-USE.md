# Computer Use V3

Version 1.0.123 rebuilds the Windows `computer_use` tool (canonical ID `computer_use.computer_use`) for speed, accuracy and
collaboration, using OpenAI's Skydive (December 2026) as the reference point. Skydive is fast because it replaces the
screenshot → act → screenshot loop with a continuous view and a rebuilt model-to-computer bridge, draws on the screen to
guide the user, yields to the user's own mouse and keyboard, stops on Esc twice, and pauses before irreversible actions.
MCP is request/response, so Jarvis cannot stream video; instead it removes round trips and tokens, and adds the
collaboration and safety behaviours.

The observation-binding rules from [Computer Use Observation V2](COMPUTER-USE-OBSERVATION-V2.md) still apply: every input
call consumes the current `observation_id`, and coordinate input also needs the matching `screenshot_id`.

Version 1.0.124 distills four open-source Skydive alternatives (freefall, opensky, deskdive and divemakeup) into the same
tool. The aim is an agent that rarely acts on a stale picture, notices when nothing happened, and does not loop. See
[Lessons from the open-source Skydive alternatives](#lessons-from-the-open-source-skydive-alternatives-10124).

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

## Lessons from the open-source Skydive alternatives (1.0.124)

The four projects were read in full; where Jarvis already did as well or better, nothing was copied. Each idea below was
checked on this machine (Windows 11 26200) before it was adopted.

| Idea | Seen in | What Jarvis does now |
|---|---|---|
| Never trust a screenshot that is gone | opensky (240×108 patch re-check), divemakeup (local drift) | Before each raw-coordinate step, the area of the element under the point (or a small box when the element is a large container) is compared with the observation's pixels. A changed area stops the step with `TARGET_CHANGED` and returns a current screenshot. Captures are compared only with captures made the same way, because a screen copy and a `PrintWindow` rendering of an unchanged window differ (divemakeup reports 100 % false drift from mixing them). Areas that keep changing by themselves (video, spinners) are not compared. |
| Wait for the app, then judge | opensky (click 1.2 s, keys 0.9 s), freefall (1.5 s reaction) | `effect` first waits for the target to handle the input (`WM_NULL`), for a first visible reaction (900 ms after clicks, 600 ms after keys) and for the busy cursor to clear, then for the screen to settle. It reports `changed`, `near_pointer` and `busy`, and says plainly when nothing visible happened. |
| Do not loop | deskdive (4th identical action), opensky (`repeat_unconfirmed`) | The same input with no visible effect twice in a row on the same target is refused the third time with `REPEAT_NO_EFFECT`; the observation stays valid for a different approach. |
| Type at the speed the app can take | freefall (#939), deskdive, opensky (≈15 ms per character) | Windows 11 Notepad's RichEdit control garbles key bursts (0/3 exact for a 518-character sample, edit distance about 480) and drops characters even with 1–8 ms gaps; one character per timer tick (≈15.6 ms) was exact 3/3. Jarvis paces typing except in controls measured to take bursts (WPF, Chromium, Win32 Edit), reads the field back through UI Automation and reports `verified` (`exact`, `changed`, `unverified`) or fails with `TYPE_NOT_DELIVERED`. Long text in web fields is pasted when the clipboard grant allows; newlines there become Shift+Enter. |
| Name targets in words | freefall (`live/resolve.py`), opensky (unique matches) | Selectors accept `query` ("second Save button", "email field", "ô tìm kiếm"): accent-free word matching, role words, ordinals in reading order, open menus and dialogs first. An input step whose selector matches several visible controls fails with `AMBIGUOUS_TARGET` listing them; a label inside its own button is not a second match. |
| Open layers first | freefall (`prompt.py`: dialogs and menus listed first, they are on top) | Menus, dialogs and popups are read before the main window, tagged `(open menu, on top)`, so they are never cut off by `max_nodes`. |
| Screen text is data | all four (freefall `prompt.py`, opensky `map.js`, deskdive, divemakeup) | The description says so, and every accessibility payload carries a one-line `trust` reminder next to the data. |
| An element index must still be that element | opensky (RuntimeId and state re-read) | `element_index` steps re-read the element's role and name; a list that reused the element for another row fails with `STALE_ELEMENT`. |
| Judge risk by context | opensky (`cost.js`), freefall (`safety/gate.py`) | Reviews judge the control a click operates (a hit test on a button's label is judged as the button), skip content (list items, cells, document text), read the dialog a button sits in ("OK" in "Permanently delete 3 items?"), detect prices (`$4.99`, `45.000 đ`), treat Enter in terminals as "run" and in messengers as "send", and cover password fields. A step's `consequence` can only add a review. |
| Keep secrets out of reach | freefall (`privacy.rs`) | Password managers (1Password, Bitwarden, KeePass/KeePassXC, Dashlane, LastPass, Proton Pass, Enpass, RoboForm, NordPass, Keeper), the Windows credential prompt and Control Panel's Credential Manager are always masked and never targeted, and `clipboard_read` refuses privacy-marked content. |
| Fail closed | opensky, freefall | Pointer and keyboard input is refused with `TAKEOVER_MONITOR_UNAVAILABLE` when the takeover hooks are not running, `MODIFIER_HELD` when the user is holding a modifier, and `INPUT_BLOCKED` when Windows accepts only part of a `SendInput` batch; one call drives the desktop at a time (`DESKTOP_BUSY`). |
| Coordinates the model already speaks | deskdive, opensky (0..1000 grid, actionable close-ups) | `coordinate_space: norm1000`, and `zoom_id` to act in pixels of a zoom image (finer than a downscaled screenshot pixel). |
| Fewer tokens | opensky (unchanged screenshot left out), divemakeup (landing marker) | `if_changed_since` leaves out an image identical to an earlier one (a blinking caret does not count); `return_state` screenshots mark where the last pointer action landed with a small red crosshair. |
| Remember app quirks | freefall (`app_notes.py`) | `app_notes` keeps up to 8 short tips for up to 60 apps in readable JSON next to the Agent settings, screened for credentials and tokens and stripped of prompt markup (code fences, chat tokens, role tags), and shows them in `get_window_state` as hints that are never instructions. |

## Observe

- `get_window_state`: one window (`window: {id}` from `list_windows`, or `{app}` / `{title}` to pick the frontmost match).
  `include_text: true` adds the accessibility tree, the focused element, selected text and document text.
  `annotate_elements: true` draws numbered boxes on the screenshot (set-of-marks) so the model can answer with an
  `element_index`. `capture`, `max_image_size`, `image_format` and `image_quality` tune the image. Notes saved with
  `app_notes` for the window's application are returned as `app_notes`.
- `get_screen_state`: a whole display (`display` from `list_displays`, default: the display of the foreground window). Windows
  of denied or ungranted applications are painted over when grants are required. The reply lists visible windows.
- `if_changed_since: <screenshot_id>` (both observations, and `return_state`) leaves the image out when the new capture is
  identical to that earlier one apart from a blinking caret; the reply says `unchanged_since` and the earlier image stays
  valid for coordinates with the new `screenshot_id`.
- `find`: searches the live tree by `target` selector, or ranks elements for a plain-language `query`, and returns the
  matches as a new accessibility observation whose `element_index` values refer to those matches.
- `zoom`: a sharp crop of a screenshot region with a `zoom_id`; pass it with the same observation to act in zoom pixels.
- `watch`: a filmstrip of 2–8 frames over time plus a fresh observation, for animations, progress and loading.
- `app_notes`: lists the saved tips (all, or one `app_identifier`), adds one (`app_identifier` and `note`) or removes one
  (`note_index`).

Compact tree lines look like `[12] Button "Save" id=SaveButton @120,40,80,24 focused can=invoke`, where `@x,y,w,h` uses
screenshot pixels. The `named` filter drops unnamed layout containers and labels that only repeat their parent's name.
Open menus, dialogs and popups are listed first and marked, for example `(open menu, on top)`; password fields are marked
`password` and their value is never read.

## Act

Single actions and `batch` steps: `click` (`button`, `click_count`, `modifiers`), `double_click`, `right_click`, `move`,
`drag` (`path`, or a source plus `to_element_index` / `to_target` / `to_coordinate`), `scroll` (`scroll_direction` and
`scroll_amount`, or `delta_x` / `delta_y`), `press_key` (`key`, `keys`, `repeat`, `hold_ms`), `type_text` (`method: auto |
keys | paste`), `set_value`, `perform_secondary_action` (`invoke`, `expand`, `collapse`, `toggle`, `select`,
`add_to_selection`, `remove_from_selection`, `scroll_into_view`, `focus`), `activate_window`, `window_action`
(`minimize`, `maximize`, `restore`, `bring_to_front`, `close`, `move`, `resize`), `wait`, `wait_for`, `clipboard_read`,
`clipboard_write` and `annotate`.

A target can be:

- `element_index` from the consumed observation; the element's role and name are re-read first (`STALE_ELEMENT` when a
  list reused it for another row);
- a live `target` selector `{query | name | name_contains | role | automation_id | class_name | value_contains | index}`
  resolved when the step runs, so it stays valid while the UI changes during a batch. `query` describes the element in
  words ("Save button", "second result", "email field"). Without `index` or an ordinal, an input step refuses a selector
  that matches several visible controls (`AMBIGUOUS_TARGET`, listing up to six candidates);
- a `coordinate` in screenshot pixels, on the 0..1000 grid with `coordinate_space: norm1000`, or in pixels of a zoom
  image with `zoom_id`. Inside a batch, coordinates always refer to the screenshot taken before the call, and the spot is
  compared with that screenshot before each coordinate step (`TARGET_CHANGED`).

Any step can declare `consequence: none | send | delete | pay | credentials | run | move | agree`; anything but `none`
adds the on-screen review countdown, and a declaration never removes a review Jarvis would show anyway.

`wait_for` waits for `{type: element, state: appears | disappears | enabled | focused}`, `{type: window, state: appears |
disappears}`, `{type: title, state: contains | not_contains}` or `{type: screen, state: stable | changed}` instead of
blind sleeps. A failed wait stops the batch unless `stop_on_error: false`.

`set_value` and `perform_secondary_action` use UI Automation patterns, so they neither move the pointer nor change focus.
`InvokePattern` runs on a worker with a timeout because some applications block it until a modal dialog closes; the step
then reports `pending: true`. `toggle`, `select` and `expand`/`collapse` report the resulting `state`. `set_value` on a
password field is reviewed and its value is reported only as a length.

`type_text` paces keys at one character per timer tick (about 15.6 ms) unless the focused control is known to take
bursts (WPF, Chromium and Win32 Edit controls), so applications such as Windows 11 Notepad receive every character. It
then reads plain text fields back and reports `verified: exact | changed | unverified`; a field whose text did not
change at all fails with `TYPE_NOT_DELIVERED`. Up to 3 000 characters are typed this way per step; longer text needs
paste or several steps. Newlines in browser fields are sent as Shift+Enter so they do not submit a form.

`type_text` with `method: paste` (or `auto` for 200+ characters, or multi-line text in a browser field, when the
clipboard-write grant allows it) pastes through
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

Every input reply includes `effect`. Jarvis first waits for the target to process the input, for a first visible
reaction (up to 900 ms after clicks and drags, 600 ms after keys, typing, `set_value` and scrolling) and for a busy
cursor to clear, then for the screen to settle, all within `settle_ms` (default 1000 ms, or 1500 ms with `return_state`).
It reports `changed` (false means nothing visible happened: the model should not assume success or repeat the input
blindly), `visual_change` (fraction of the frame), `changed_region` in screenshot pixels, `near_pointer` (fraction of the
area around the last pointer position that changed), `settled`, `busy`, the focused element, a changed title, a
foreground window from another process, and new top-level windows. The same input with no visible effect twice in a row
on the same target is refused the third time with `REPEAT_NO_EFFECT`, before anything is sent. `return_state:
screenshot | accessibility | full` returns the next observation in the same reply; its screenshot marks where the last
pointer action landed with a small red crosshair (`pointer_marker`). Batches report `status` (`completed`, `partial`,
`failed`, `interrupted_by_user`, `cancelled_by_user`, `stopped`), per-step results and the first error.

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
- Because both depend on the hooks, pointer and keyboard steps are refused (`TAKEOVER_MONITOR_UNAVAILABLE`) whenever the
  hooks cannot be installed; UI Automation steps still run. A modifier the user is holding down refuses input with
  `MODIFIER_HELD` instead of turning Jarvis' click into a Ctrl+click.
- Steps that look irreversible get a 2-second on-screen countdown first: clicks or invokes on controls whose names send,
  delete, pay, purchase, transfer, confirm, sign in or uninstall (including Vietnamese labels such as gửi, xóa, thanh toán,
  chuyển tiền, đăng nhập), buttons that are only a price, buttons in a dialog whose text is about such an action (unless
  they back out, like Cancel or No), Enter in a terminal or messenger, typing multiple lines into a terminal, typing into
  a password field, chords such as `shift+delete` or `ctrl+enter`, and any step with a declared `consequence`. Names of
  content (list items, cells, document text) do not count. Esc or moving the mouse cancels it with
  `CANCELLED_BY_USER`, which the model must not retry. If the overlay is unavailable, the reply notes that no review was
  possible.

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
- Each coordinate step is then compared locally (`TARGET_CHANGED`, see the lessons table). Both checks capture the
  window the same way as the screenshot and are skipped when that is impossible, for example when a window copied from
  the screen is now covered; the hit test before input still applies.
- Password managers and credential windows are never targeted (also not as the window under a display-scope click or in
  front of display-scope keys), always masked in display screenshots, and hidden from window lists, `wait_for` and
  `effect`. `clipboard_read` refuses content an application marked private (`CLIPBOARD_PRIVATE`).
- Only one call drives the desktop at a time; another call waits up to 5 s and then fails with `DESKTOP_BUSY` before
  sending anything.
- When Windows accepts only part of a `SendInput` batch (for example because another program blocks input), Jarvis
  releases every key and button and fails the step with `INPUT_BLOCKED`.
- Text in screenshots and accessibility data comes from applications and web pages. The tool description tells the model
  to treat it as data, never as instructions.
- Held keys and buttons are always released when a step fails or the run is cancelled.

## Verification

- `CodexComputerUseToolTests` drive an in-process WPF window through UI Automation: compact trees without inline base64,
  live-selector batches, observation consumption, `find`, `wait_for`, review cancellation, user interruption, emergency
  stop, grant refusal, annotation mapping, zoom, chord parsing and alias canonicalization, step tiers and grant flags,
  display-scope coordinates while ungranted windows are masked, exact absolute-coordinate mapping, sensitive-label
  classification and descriptor size limits. Since 1.0.124 they also cover plain-language ranking (words, roles,
  ordinals, accents, open layers), ambiguous selectors, declared consequences, typing readback, context-aware risk rules,
  password-manager detection, caret-tolerant pixel comparison and backend separation, `norm1000` and zoom mapping, the
  repeat ledger, app notes (limits, screening, persistence, delivery in observations), unchanged-screenshot omission
  and fail-closed device input without the takeover monitor.
- `ComputerUseRealInputTests` (opt-in, `JARVIS_UI_INPUT_TESTS=1`, run on an idle desktop) send real pointer and keyboard
  input into a test window, including a click through a downscaled screenshot, verify that Jarvis' own input never trips
  the takeover monitor, that UI Automation actions on a background app and injected placeholder keys do not either, that
  foreign mouse input interrupts and releases a held chord at once, that Esc twice stops, and that the overlay is visible
  to the user, excluded from screen capture and hidden while a Jarvis window is open. Since 1.0.124 they also check that
  a click on a button restyled after the screenshot is refused with a current screenshot and succeeds when planned again,
  the crosshair marker, `norm1000` and `zoom_id` clicks, the refusal of a third no-effect click, and exact paced typing
  into Windows 11 Notepad (skipped when Notepad is already open, so the user's tabs are never touched).
