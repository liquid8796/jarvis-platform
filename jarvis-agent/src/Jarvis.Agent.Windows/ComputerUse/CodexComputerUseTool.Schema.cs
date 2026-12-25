using System.Text.Json;
using Jarvis.Protocol;

namespace Jarvis.Agent.Windows;

public sealed partial class CodexComputerUseTool
{
    internal const string Description =
        "Skydive-class Windows computer control: see the screen, act fast, collaborate with the user. Observation-bound and permission-gated.\n" +
        "OBSERVE: get_window_state (window by id or {app,title}) returns observation_id, screenshot_id, a downscaled JPEG and, with " +
        "include_text:true, an indented accessibility tree '[i] Role \"name\" @x,y,w,h flags can=...' (tree_filter named|interactive|all; " +
        "annotate_elements:true numbers elements on the image). get_screen_state captures a whole display (ungranted apps masked) plus its " +
        "windows. find searches elements cheaply; zoom returns a sharp crop of a region; watch returns a filmstrip of frames over time plus a " +
        "fresh observation. list_windows, list_apps, list_displays, get_window and launch_app discover targets.\n" +
        "ACT: click, double_click, right_click, move, drag, scroll, press_key, type_text, set_value, perform_secondary_action, activate_window, " +
        "window_action, wait, wait_for, clipboard_read, clipboard_write, annotate - singly, or as batch with actions:[...] (max 50) in ONE call. " +
        "Every input call consumes the current observation_id; coordinate steps also need its screenshot_id. Coordinates are pixels of that " +
        "screenshot (it may be downscaled; Jarvis converts). Prefer element_index or live target selectors " +
        "{name|name_contains|role|automation_id|value_contains|index}: they stay valid while the UI changes inside a batch, whereas coordinates " +
        "always refer to the pre-batch screenshot. Use wait_for {type: element|window|title|screen, state: appears|disappears|enabled|focused|" +
        "stable|changed} instead of sleeping. set_value and perform_secondary_action (invoke, toggle, expand, collapse, select, scroll_into_view, " +
        "focus) use UI Automation without moving the user's mouse. type_text method:paste is fastest for long text. press_key takes chords " +
        "like ctrl+shift+t or keys:[...].\n" +
        "FEEDBACK: input replies include effect (visual_change ratio and changed_region, settled, focused element, foreground and new windows, " +
        "title change), often enough to continue without a screenshot. Set return_state (screenshot|accessibility|full) to receive the next " +
        "observation in the same reply. Batch replies list per-step results and a status.\n" +
        "COLLABORATE: annotate draws circles, arrows, boxes, points, notes and paths on the user's screen (never in screenshots) to show where " +
        "to click or to explain; clear_annotations removes them. visualize:true flashes each action; speed fast|balanced|deliberate paces the " +
        "cursor so people can follow.\n" +
        "THE USER WINS: physical mouse/keyboard input interrupts the run (status interrupted_by_user): let the user finish, then observe " +
        "again; never fight the user. Esc twice stops and pauses Jarvis (EMERGENCY_STOP): stop working. Actions that look irreversible " +
        "(send, delete, pay...) show a short on-screen countdown; CANCELLED_BY_USER means do not retry. Keys stop with FOREGROUND_LOST the " +
        "moment focus leaves the target. App grants (read/click/full tiers), denied apps, clipboard and system-shortcut grants (every " +
        "Windows-key chord counts), Arm/Pause, approvals and Windows integrity limits (elevated apps cannot be driven) remain enforced.";

    private static readonly string[] DiscoveryActions =
    [
        "list_windows", "get_window", "list_apps", "list_displays", "launch_app", "get_window_state", "get_screen_state", "find", "zoom",
        "watch", "clear_annotations", "batch"
    ];

    private static object Ref(string name) => new Dictionary<string, object> { ["$ref"] = "#/$defs/" + name };
    private static object Text(string description, int max = 260) => new { type = "string", minLength = 1, maxLength = max, description };
    private static object Integer(int min, int max, string description) => new { type = "integer", minimum = min, maximum = max, description };
    private static object Flag(string description) => new { type = "boolean", description };
    private static object OneOf(string description, params string[] values) => new { type = "string", @enum = values, description };

    private static Dictionary<string, object> StepProperties() => new()
    {
        ["element_index"] = Integer(0, 100000, "Element index from the consumed observation (include_text or find)."),
        ["target"] = Ref("selector"),
        ["coordinate"] = Ref("point"),
        ["button"] = OneOf("Mouse button for click/drag.", "left", "right", "middle"),
        ["click_count"] = Integer(1, 3, "Clicks for click (2 = double, 3 = triple)."),
        ["modifiers"] = new { type = "array", maxItems = 4, items = new { type = "string", @enum = new[] { "ctrl", "alt", "shift", "win" } } },
        ["key"] = Text("Key or chord, e.g. enter, ctrl+s, alt+f4, f5, pagedown, ?", 64),
        ["keys"] = new { type = "array", minItems = 1, maxItems = 20, items = new { type = "string", minLength = 1, maxLength = 64 }, description = "Chords pressed in order." },
        ["repeat"] = Integer(1, 100, "Repeat press_key."),
        ["hold_ms"] = Integer(0, 10000, "Hold press_key chords down."),
        ["text"] = new { type = "string", maxLength = 65536, description = "type_text / clipboard_write text." },
        ["method"] = OneOf("type_text: auto (paste long text when clipboardWrite is allowed), keys, or paste.", "auto", "keys", "paste"),
        ["delta_x"] = new { type = "number", description = "Scroll pixels; +right." },
        ["delta_y"] = new { type = "number", description = "Scroll pixels; +down." },
        ["scroll_direction"] = OneOf("Scroll direction (alternative to deltas).", "up", "down", "left", "right"),
        ["scroll_amount"] = Integer(1, 50, "Wheel notches for scroll_direction."),
        ["value"] = new { type = "string", maxLength = 65536, description = "set_value text or number." },
        ["path"] = new { type = "array", minItems = 2, maxItems = 256, items = Ref("point"), description = "drag path in screenshot pixels; every vertex is followed." },
        ["to_element_index"] = Integer(0, 100000, "drag destination element."),
        ["to_target"] = Ref("selector"),
        ["to_coordinate"] = Ref("point"),
        ["secondary_action"] = OneOf("UI Automation action without the pointer.", "invoke", "expand", "collapse", "toggle", "select",
            "add_to_selection", "remove_from_selection", "scroll_into_view", "focus"),
        ["window_action"] = OneOf("Window management.", "minimize", "maximize", "restore", "bring_to_front", "close", "move", "resize"),
        ["bounds"] = new { type = "array", minItems = 4, maxItems = 4, items = new { type = "integer" }, description = "move/resize [x,y,width,height] in screen pixels." },
        ["ms"] = Integer(0, 30000, "wait duration."),
        ["condition"] = Ref("condition"),
        ["timeout_ms"] = Integer(0, 30000, "wait_for / launch_app timeout (default 5000 / 8000)."),
        ["delay_ms"] = Integer(0, 10000, "Extra pause after this step."),
        ["shapes"] = new { type = "array", minItems = 1, maxItems = 30, items = Ref("shape") },
        ["duration_ms"] = Integer(0, 600000, "annotate lifetime; 0 = 10 minutes or until clear_annotations (default 8000)."),
        ["replace"] = Flag("annotate: replace this session's earlier annotations (default true).")
    };

    private static JsonElement Schema()
    {
        var step = StepProperties();
        step["action"] = new { type = "string", @enum = StepActions.Order(StringComparer.Ordinal).ToArray() };
        var top = StepProperties();
        top["action"] = new { type = "string", @enum = DiscoveryActions.Concat(StepActions.Order(StringComparer.Ordinal)).ToArray() };
        top["window"] = new
        {
            type = "object",
            properties = new { app = new { type = "string" }, id = new { type = "integer" }, title = new { type = "string" } },
            additionalProperties = false,
            description = "Target window: id from list_windows, or app and/or title to pick the frontmost match."
        };
        top["id"] = new { type = "integer", description = "Native window ID from list_windows." };
        top["display"] = Integer(1, 16, "Display number (list_displays) for screen-scope observation and input.");
        top["app_identifier"] = Text("launch_app: Start-menu name or executable.");
        top["observation_id"] = new { type = "string", pattern = "^obs_[a-f0-9]{32}$", description = "Current observation; consumed by input actions." };
        top["screenshot_id"] = new { type = "string", pattern = "^shot_[a-f0-9]{32}$", description = "Screenshot of that observation; required for coordinates." };
        top["include_screenshot"] = Flag("Include a screenshot (default true).");
        top["include_text"] = Flag("Include the accessibility tree, focused element, selected and document text (default false).");
        top["max_nodes"] = Integer(1, 2000, "Accessibility element budget (default 400).");
        top["tree_filter"] = OneOf("named (default) drops unnamed layout containers; interactive keeps controls only; all keeps everything.", "named", "interactive", "all");
        top["tree_format"] = OneOf("compact indented text (default) or json.", "compact", "json");
        top["max_text_chars"] = Integer(0, 50000, "Budget for selected_text/document_text (default 4000).");
        top["annotate_elements"] = Flag("Draw numbered element boxes on the screenshot (set-of-marks).");
        top["max_image_size"] = Integer(256, 4096, "Longest screenshot edge in pixels (default 1366).");
        top["image_format"] = OneOf("Screenshot encoding (default jpeg).", "jpeg", "png");
        top["image_quality"] = Integer(30, 95, "JPEG quality (default 75).");
        top["capture"] = OneOf("auto copies the screen when the window is uncovered (shows menus/popups) else renders it in the background; window or screen force one.", "auto", "window", "screen");
        top["activate"] = Flag("Bring the window to the front before observing (default false).");
        top["return_state"] = OneOf("Observation to return after input (default none).", "none", "accessibility", "screenshot", "full");
        top["settle_ms"] = Integer(0, 5000, "Max wait for the screen to settle before effect/state (default 300, or 800 with return_state).");
        top["effect"] = Flag("Report what changed after input (default true).");
        top["speed"] = OneOf("Pointer/typing pace (default fast).", "fast", "balanced", "deliberate");
        top["visualize"] = Flag("Flash each action on the user's screen.");
        top["stop_on_error"] = Flag("batch: stop at the first failed step (default true).");
        top["actions"] = new { type = "array", minItems = 1, maxItems = MaxSteps, items = Ref("step") };
        top["query"] = Text("find: text contained in an element name, value or automation id.", 200);
        top["max_results"] = Integer(1, 100, "find: maximum matches (default 20).");
        top["region"] = new { type = "array", minItems = 4, maxItems = 4, items = new { type = "number" }, description = "zoom [x,y,width,height] in screenshot pixels." };
        top["frames"] = Integer(2, 8, "watch: frames (default 4).");
        top["interval_ms"] = Integer(50, 3000, "watch: delay between frames (default 400).");

        var selector = new
        {
            type = "object",
            description = "Live UI Automation selector resolved at execution time.",
            properties = new
            {
                name = Text("Exact accessible name (case-insensitive)."),
                name_contains = Text("Substring of the accessible name."),
                role = Text("Control type, e.g. button, edit, checkbox, combobox, hyperlink, listitem, menuitem, tabitem, treeitem, text, document, window.", 40),
                automation_id = Text("AutomationId."),
                class_name = Text("Class name."),
                value_contains = Text("Substring of the element value."),
                index = Integer(0, 200, "0-based match index (visible matches first).")
            },
            additionalProperties = false
        };
        var condition = new
        {
            type = "object",
            properties = new
            {
                type = OneOf("What to wait for.", "element", "window", "title", "screen"),
                state = OneOf("element: appears|disappears|enabled|focused; window: appears|disappears; title: contains|not_contains; screen: stable|changed.",
                    "appears", "disappears", "enabled", "focused", "contains", "not_contains", "stable", "changed"),
                target = Ref("selector"),
                title_contains = Text("Window title text."),
                app = Text("Window process name."),
                stable_ms = Integer(50, 10000, "screen stable duration (default 400).")
            },
            required = new[] { "type" },
            additionalProperties = false
        };
        var shape = new
        {
            type = "object",
            properties = new
            {
                type = OneOf("Shape to draw.", "circle", "rect", "arrow", "point", "text", "path"),
                coordinate = Ref("point"),
                to = Ref("point"),
                box = new { type = "array", minItems = 4, maxItems = 4, items = new { type = "number" } },
                points = new { type = "array", minItems = 2, maxItems = 200, items = Ref("point") },
                element_index = Integer(0, 100000, "Element from observation_id."),
                target = Ref("selector"),
                text = Text("Label or note.", 300),
                color = Text("Name or #RRGGBB.", 16),
                background = Text("Note background color.", 16),
                text_color = Text("Note text color.", 16),
                radius = Integer(4, 600, "circle radius in screenshot pixels."),
                thickness = Integer(1, 12, "Stroke width."),
                font_size = Integer(10, 48, "Text size.")
            },
            required = new[] { "type" },
            additionalProperties = false
        };
        return WireJson.Element(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = top,
            ["required"] = new[] { "action" },
            ["additionalProperties"] = false,
            ["$defs"] = new Dictionary<string, object>
            {
                ["point"] = new { type = "array", minItems = 2, maxItems = 2, items = new { type = "number" }, description = "[x,y] in screenshot pixels of the observation." },
                ["selector"] = selector,
                ["condition"] = condition,
                ["shape"] = shape,
                ["step"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = step,
                    ["required"] = new[] { "action" },
                    ["additionalProperties"] = false
                }
            }
        });
    }
}
