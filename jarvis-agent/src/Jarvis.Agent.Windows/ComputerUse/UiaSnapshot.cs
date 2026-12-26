using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Jarvis.Agent.Windows.ComputerUse;

[Flags]
internal enum UiaCapabilities
{
    None = 0, Invoke = 1, Value = 2, Toggle = 4, Expand = 8, Select = 16, Scroll = 32, Range = 64
}

/// <summary>One accessibility element captured with cached properties.</summary>
internal sealed class UiaNode
{
    public int Index { get; set; } = -1;
    public int Depth { get; set; }
    public int Parent { get; set; } = -1;
    public required AutomationElement Element { get; init; }
    public required string Role { get; init; }
    public string Name { get; init; } = "";
    public string? AutomationId { get; init; }
    public string? ClassName { get; init; }
    public string? Value { get; init; }
    public Rectangle Bounds { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Offscreen { get; init; }
    public bool Focused { get; init; }
    public bool Selected { get; init; }
    public string? Toggle { get; init; }
    public string? Expand { get; init; }
    public UiaCapabilities Can { get; init; }
    /// <summary>A password field: listed by role and bounds only; its value is never read or returned.</summary>
    public bool Password { get; init; }
    /// <summary>The open layer the element sits in ("menu", "dialog" or "popup"); null for the window itself.</summary>
    public string? Layer { get; set; }

    private static readonly HashSet<string> InteractiveRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button", "Edit", "CheckBox", "RadioButton", "ComboBox", "Hyperlink", "ListItem", "MenuItem", "TabItem", "TreeItem",
        "Slider", "Spinner", "SplitButton", "DataItem", "HeaderItem"
    };

    public bool Interactive =>
        (Can & (UiaCapabilities.Invoke | UiaCapabilities.Toggle | UiaCapabilities.Expand | UiaCapabilities.Select |
                UiaCapabilities.Range | UiaCapabilities.Value)) != 0 || InteractiveRoles.Contains(Role);
}

/// <summary>Search criteria resolved against the live accessibility tree.</summary>
internal sealed record UiaSelector(string? Name, string? NameContains, string? Role, string? AutomationId, string? ClassName,
    string? ValueContains, int Index, string? Query = null, bool IndexGiven = false)
{
    public bool IsEmpty => Name is null && NameContains is null && Role is null && AutomationId is null && ClassName is null &&
        ValueContains is null && Query is null;

    public override string ToString()
    {
        var parts = new List<string>();
        if (Query is not null) parts.Add("query=\"" + Query + "\"");
        if (Role is not null) parts.Add("role=" + Role);
        if (Name is not null) parts.Add("name=\"" + Name + "\"");
        if (NameContains is not null) parts.Add("name~\"" + NameContains + "\"");
        if (AutomationId is not null) parts.Add("automation_id=" + AutomationId);
        if (ClassName is not null) parts.Add("class=" + ClassName);
        if (ValueContains is not null) parts.Add("value~\"" + ValueContains + "\"");
        if (Index > 0) parts.Add("index=" + Index);
        return string.Join(' ', parts);
    }
}

internal sealed record UiaTree(IReadOnlyList<UiaNode> Nodes, bool Truncated, int Visited, long ElapsedMs);

internal static class UiaSnapshot
{
    private static readonly HashSet<string> LeafRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Text", "Image", "Separator", "Thumb", "ScrollBar", "ProgressBar"
    };

    private static readonly Dictionary<string, string> RoleAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["textbox"] = "edit", ["textfield"] = "edit", ["input"] = "edit", ["field"] = "edit", ["searchbox"] = "edit",
        ["link"] = "hyperlink", ["checkbox"] = "checkbox", ["check"] = "checkbox", ["radio"] = "radiobutton",
        ["dropdown"] = "combobox", ["select"] = "combobox", ["combo"] = "combobox", ["tab"] = "tabitem",
        ["label"] = "text", ["statictext"] = "text", ["dialog"] = "window", ["cell"] = "dataitem", ["row"] = "dataitem",
        ["table"] = "datagrid", ["grid"] = "datagrid", ["option"] = "listitem", ["item"] = "listitem", ["heading"] = "text",
        ["icon"] = "image", ["picture"] = "image", ["scrollable"] = "pane", ["webpage"] = "document"
    };

    // Only what the model-facing output, selectors and interactivity rules use: every extra property is
    // computed by the provider for every element in the subtree.
    private static readonly AutomationProperty[] CachedProperties =
    [
        AutomationElement.NameProperty, AutomationElement.ControlTypeProperty, AutomationElement.AutomationIdProperty,
        AutomationElement.BoundingRectangleProperty, AutomationElement.IsEnabledProperty, AutomationElement.IsOffscreenProperty,
        AutomationElement.HasKeyboardFocusProperty, AutomationElement.IsInvokePatternAvailableProperty,
        AutomationElement.IsValuePatternAvailableProperty, AutomationElement.IsTogglePatternAvailableProperty,
        AutomationElement.IsExpandCollapsePatternAvailableProperty, AutomationElement.IsSelectionItemPatternAvailableProperty,
        AutomationElement.IsRangeValuePatternAvailableProperty, AutomationElement.IsScrollPatternAvailableProperty,
        ValuePattern.ValueProperty, TogglePattern.ToggleStateProperty, ExpandCollapsePattern.ExpandCollapseStateProperty,
        SelectionItemPattern.IsSelectedProperty, AutomationElement.IsPasswordProperty
    ];

    private static int _abandonedSubtreeReads;

    private static CacheRequest CreateRequest(TreeScope scope = TreeScope.Element)
    {
        var request = new CacheRequest
        {
            AutomationElementMode = AutomationElementMode.Full,
            TreeFilter = Automation.ControlViewCondition,
            TreeScope = scope
        };
        foreach (var property in CachedProperties) request.Add(property);
        return request;
    }

    /// <summary>
    /// Reads accessibility trees. Each root is fetched with one subtree-cached UI Automation call (the provider batches
    /// every element and property), which is several times faster than per-node traversal. A root whose subtree does
    /// not arrive in time (huge web documents) falls back to a bounded breadth-first walk. Open layers (menus, dialogs,
    /// popups) are read before <paramref name="main"/>, so a large window can never crowd out what is on top.
    /// </summary>
    public static UiaTree Read(IReadOnlyList<nint> roots, int maxNodes, string filter, TimeSpan budget, nint main = 0)
    {
        using var dpi = DpiScope.Enter();
        var timer = Stopwatch.StartNew();
        var walk = new Walk(maxNodes, filter);
        foreach (var handle in roots.OrderBy(handle => handle == main ? 1 : 0))
        {
            var remaining = budget - timer.Elapsed;
            if (remaining <= TimeSpan.Zero || walk.Nodes.Count >= maxNodes) { walk.Truncated = true; break; }
            var layer = main == 0 || handle == main ? null : LayerOf(handle);
            var cached = SubtreeWithTimeout(handle, remaining < TimeSpan.FromSeconds(3.5) ? remaining : TimeSpan.FromSeconds(3.5));
            if (cached is not null) walk.Cached(cached, layer);
            else walk.Live(handle, timer, budget, layer);
        }
        return new UiaTree(DocumentOrder(walk.Nodes), walk.Truncated, walk.Visited, timer.ElapsedMilliseconds);
    }

    /// <summary>What kind of open layer a related popup window is: a Win32 menu, a dialog (owned, captioned) or another popup.</summary>
    internal static string LayerOf(nint handle)
    {
        var className = DesktopWindows.ClassName(handle);
        if (className is "#32768" or "Net UI Tool Window" || className.Contains("Menu", StringComparison.OrdinalIgnoreCase)) return "menu";
        if (className == "#32770") return "dialog";
        var style = (long)CuNative.GetWindowLongPtr(handle, CuNative.GwlStyle);
        return (style & 0x00C00000L) == 0x00C00000L ? "dialog" : "popup";
    }

    private static AutomationElement? SubtreeWithTimeout(nint handle, TimeSpan timeout)
    {
        if (Volatile.Read(ref _abandonedSubtreeReads) > 0 || timeout <= TimeSpan.Zero) return null;
        AutomationElement? result = null;
        var gate = new object();
        var abandoned = false;
        var worker = new Thread(() =>
        {
            try
            {
                using var scope = DpiScope.Enter();
                using (CreateRequest(TreeScope.Subtree).Activate()) result = AutomationElement.FromHandle(handle);
            }
            catch (Exception ex) when (IsUiaFailure(ex)) { result = null; }
            finally
            {
                lock (gate) if (abandoned) Interlocked.Decrement(ref _abandonedSubtreeReads);
            }
        }) { IsBackground = true, Name = "Jarvis UIA subtree read" };
        worker.Start();
        if (worker.Join(timeout)) return result;
        lock (gate)
        {
            if (!worker.IsAlive) return result;
            abandoned = true;
            Interlocked.Increment(ref _abandonedSubtreeReads);
        }
        return null;
    }

    /// <summary>Breadth-first selection of the nodes worth showing, shared by the cached and live walks.</summary>
    private sealed class Walk(int maxNodes, string filter)
    {
        private readonly HashSet<(string Role, string Name, Rectangle Bounds)> _seen = [];
        public List<UiaNode> Nodes { get; } = [];
        public int Visited { get; private set; }
        public bool Truncated { get; set; }

        public void Cached(AutomationElement root, string? layer)
        {
            var queue = new Queue<(AutomationElement Element, int Depth, int Parent, string ParentName)>();
            queue.Enqueue((root, 0, -1, ""));
            while (queue.Count > 0)
            {
                if (Nodes.Count >= maxNodes) { Truncated = true; return; }
                var (element, depth, parent, parentName) = queue.Dequeue();
                if (Visit(element, depth, parent, parentName, layer) is not { } next) continue;
                AutomationElementCollection children;
                try { children = element.CachedChildren; }
                catch (Exception ex) when (IsUiaFailure(ex)) { continue; }
                foreach (AutomationElement child in children) queue.Enqueue((child, depth + 1, next.Parent, next.Name));
            }
        }

        public void Live(nint handle, Stopwatch timer, TimeSpan budget, string? layer)
        {
            var queue = new Queue<(AutomationElement Element, int Depth, int Parent, string ParentName)>();
            using (CreateRequest().Activate())
            {
                try { queue.Enqueue((AutomationElement.FromHandle(handle), 0, -1, "")); }
                catch (Exception ex) when (IsUiaFailure(ex)) { return; }
                while (queue.Count > 0)
                {
                    if (Nodes.Count >= maxNodes || timer.Elapsed > budget) { Truncated = true; return; }
                    var (element, depth, parent, parentName) = queue.Dequeue();
                    if (Visit(element, depth, parent, parentName, layer) is not { } next) continue;
                    AutomationElementCollection children;
                    try { children = element.FindAll(TreeScope.Children, Automation.ControlViewCondition); }
                    catch (Exception ex) when (IsUiaFailure(ex)) { continue; }
                    foreach (AutomationElement child in children) queue.Enqueue((child, depth + 1, next.Parent, next.Name));
                }
            }
        }

        /// <summary>Records one element; returns the parent index and name for its children, or null to skip them.</summary>
        private (int Parent, string Name)? Visit(AutomationElement element, int depth, int parent, string parentName, string? layer)
        {
            Visited++;
            UiaNode node;
            try { node = FromCached(element); }
            catch (Exception ex) when (IsUiaFailure(ex)) { return null; }
            if (!_seen.Add((node.Role, node.Name, node.Bounds)) && depth == 0) return null;
            node.Layer = layer;
            // A Text child that only repeats its parent's label ("Save" inside button "Save") adds tokens, not meaning.
            var redundant = node.Role == "Text" && node.Name.Length > 0 && node.Name == parentName;
            var keep = depth == 0 || (!redundant && Keep(node, filter));
            var childParent = parent;
            if (keep)
            {
                node.Index = Nodes.Count;
                node.Parent = parent;
                node.Depth = parent < 0 ? 0 : Nodes[parent].Depth + 1;
                Nodes.Add(node);
                childParent = node.Index;
            }
            // Nothing under a password field is read.
            if (node.Password || LeafRoles.Contains(node.Role) || depth >= 48) return null;
            return (childParent, node.Name.Length > 0 ? node.Name : parentName);
        }
    }
    private static List<UiaNode> DocumentOrder(List<UiaNode> nodes)
    {
        var children = new Dictionary<int, List<UiaNode>>();
        var roots = new List<UiaNode>();
        foreach (var node in nodes)
        {
            if (node.Parent < 0) roots.Add(node);
            else
            {
                if (!children.TryGetValue(node.Parent, out var list)) children[node.Parent] = list = [];
                list.Add(node);
            }
        }
        var ordered = new List<UiaNode>(nodes.Count);
        var remap = new Dictionary<int, int>();
        void Visit(UiaNode node)
        {
            remap[node.Index] = ordered.Count;
            ordered.Add(node);
            if (children.TryGetValue(node.Index, out var list)) foreach (var child in list) Visit(child);
        }
        foreach (var root in roots) Visit(root);
        foreach (var node in ordered)
        {
            node.Index = remap[node.Index];
            node.Parent = node.Parent < 0 ? -1 : remap[node.Parent];
        }
        return ordered;
    }

    private static bool Keep(UiaNode node, string filter)
    {
        if (filter == "all") return true;
        if (node.Interactive) return true;
        if (filter == "interactive") return false;
        if (node.Offscreen) return false;
        return node.Name.Length > 0 || !string.IsNullOrEmpty(node.Value) || node.Role is "Document" or "Window";
    }

    public static UiaNode FromCached(AutomationElement element)
    {
        var info = element.Cached;
        var rect = info.BoundingRectangle;
        string? Text(AutomationProperty property)
        {
            var value = element.GetCachedPropertyValue(property, true);
            return value == AutomationElement.NotSupported || value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        bool Flag(AutomationProperty property) => element.GetCachedPropertyValue(property, true) is true;
        var can = UiaCapabilities.None;
        if (Flag(AutomationElement.IsInvokePatternAvailableProperty)) can |= UiaCapabilities.Invoke;
        if (Flag(AutomationElement.IsValuePatternAvailableProperty)) can |= UiaCapabilities.Value;
        if (Flag(AutomationElement.IsTogglePatternAvailableProperty)) can |= UiaCapabilities.Toggle;
        if (Flag(AutomationElement.IsExpandCollapsePatternAvailableProperty)) can |= UiaCapabilities.Expand;
        if (Flag(AutomationElement.IsSelectionItemPatternAvailableProperty)) can |= UiaCapabilities.Select;
        if (Flag(AutomationElement.IsScrollPatternAvailableProperty)) can |= UiaCapabilities.Scroll;
        if (Flag(AutomationElement.IsRangeValuePatternAvailableProperty)) can |= UiaCapabilities.Range;
        var password = Flag(AutomationElement.IsPasswordProperty);
        return new UiaNode
        {
            Element = element,
            Role = info.ControlType?.ProgrammaticName?.Replace("ControlType.", "", StringComparison.Ordinal) ?? "Unknown",
            Name = info.Name ?? "",
            AutomationId = string.IsNullOrEmpty(info.AutomationId) ? null : info.AutomationId,
            Value = (can & UiaCapabilities.Value) != 0 && !password ? Text(ValuePattern.ValueProperty) : null,
            Password = password,
            Bounds = rect.IsEmpty || double.IsInfinity(rect.Width) ? Rectangle.Empty
                : Rectangle.FromLTRB((int)Math.Round(rect.Left), (int)Math.Round(rect.Top), (int)Math.Round(rect.Right), (int)Math.Round(rect.Bottom)),
            Enabled = info.IsEnabled,
            Offscreen = info.IsOffscreen,
            Focused = info.HasKeyboardFocus,
            Selected = Flag(SelectionItemPattern.IsSelectedProperty),
            Toggle = (can & UiaCapabilities.Toggle) != 0 ? Text(TogglePattern.ToggleStateProperty)?.ToLowerInvariant() : null,
            Expand = (can & UiaCapabilities.Expand) != 0 ? Text(ExpandCollapsePattern.ExpandCollapseStateProperty)?.ToLowerInvariant() : null,
            Can = can
        };
    }

    public static bool IsUiaFailure(Exception ex) =>
        ex is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException or TimeoutException;

    /// <summary>
    /// Finds elements matching a selector. Exact automation IDs, names and class names are evaluated provider-side in
    /// one call (then ranked by <c>query</c> when one is given); other selectors filter a cached tree read. Matches in
    /// open layers (menus, dialogs, popups) come first: they are on top of <paramref name="main"/>.
    /// </summary>
    public static IReadOnlyList<UiaNode> Find(IReadOnlyList<nint> roots, UiaSelector selector, int max, TimeSpan budget, nint main = 0)
    {
        if (selector.IsEmpty) throw new ArgumentException("target needs at least one of name, name_contains, role, automation_id, class_name, value_contains, query.");
        using var dpi = DpiScope.Enter();
        var matches = new List<UiaNode>();
        if (selector.AutomationId is not null || selector.Name is not null || selector.ClassName is not null)
        {
            var conditions = new List<Condition> { Automation.ControlViewCondition };
            if (selector.AutomationId is not null) conditions.Add(new PropertyCondition(AutomationElement.AutomationIdProperty, selector.AutomationId));
            if (selector.Name is not null) conditions.Add(new PropertyCondition(AutomationElement.NameProperty, selector.Name, PropertyConditionFlags.IgnoreCase));
            if (selector.ClassName is not null) conditions.Add(new PropertyCondition(AutomationElement.ClassNameProperty, selector.ClassName, PropertyConditionFlags.IgnoreCase));
            var condition = new AndCondition([.. conditions]);
            using (CreateRequest().Activate())
            {
                foreach (var handle in roots.OrderBy(handle => handle == main ? 1 : 0))
                {
                    var layer = main == 0 || handle == main ? null : LayerOf(handle);
                    try
                    {
                        var root = AutomationElement.FromHandle(handle);
                        foreach (AutomationElement element in root.FindAll(TreeScope.Subtree, condition))
                        {
                            try
                            {
                                var node = FromCached(element);
                                node.Layer = layer;
                                // The class name was matched provider-side; tree nodes do not carry it.
                                if (Matches(node, selector with { ClassName = null })) matches.Add(node);
                            }
                            catch (Exception ex) when (IsUiaFailure(ex)) { }
                        }
                    }
                    catch (Exception ex) when (IsUiaFailure(ex)) { }
                }
            }
            // The exact criteria already hold; the description only orders them (and picks "second", "last").
            if (selector.Query is not null && TargetQuery.Rank(selector.Query, matches) is { Count: > 0 } ranked) return ranked.Take(max).ToArray();
        }
        else if (selector.Query is not null)
        {
            // Ranked by how well each element answers the description; the ranking already prefers on-screen, enabled
            // elements in open layers.
            var tree = Read(roots, 5000, "all", budget, main);
            return TargetQuery.Rank(selector.Query, tree.Nodes.Where(node => Matches(node, selector))).Take(max).ToArray();
        }
        else
        {
            var tree = Read(roots, 5000, "all", budget, main);
            matches.AddRange(tree.Nodes.Where(node => Matches(node, selector)));
        }
        return matches
            .OrderBy(node => node.Offscreen || node.Bounds.IsEmpty ? 1 : 0)
            .ThenBy(node => node.Enabled ? 0 : 1)
            .ThenBy(node => node.Layer is null ? 1 : 0)
            .Take(max)
            .ToArray();
    }

    public static bool Matches(UiaNode node, UiaSelector selector)
    {
        if (selector.Role is not null && !RoleMatches(node.Role, selector.Role)) return false;
        if (selector.Name is not null && !node.Name.Trim().Equals(selector.Name.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        if (selector.NameContains is not null && !node.Name.Contains(selector.NameContains, StringComparison.OrdinalIgnoreCase)) return false;
        if (selector.AutomationId is not null && !string.Equals(node.AutomationId, selector.AutomationId, StringComparison.Ordinal)) return false;
        if (selector.ClassName is not null && !string.Equals(node.ClassName, selector.ClassName, StringComparison.OrdinalIgnoreCase)) return false;
        if (selector.ValueContains is not null && (node.Value is null || !node.Value.Contains(selector.ValueContains, StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }

    public static bool RoleMatches(string actual, string requested)
    {
        var normalized = requested.Replace("_", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (RoleAliases.TryGetValue(normalized, out var alias)) normalized = alias;
        return actual.Equals(normalized, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Closest names for a failed selector, so the model can correct itself without another observation.</summary>
    public static IReadOnlyList<string> Suggestions(IReadOnlyList<nint> roots, UiaSelector selector)
    {
        var wanted = (selector.Name ?? selector.NameContains ?? selector.AutomationId ?? "").ToLowerInvariant();
        var tree = Read(roots, 1500, "interactive", TimeSpan.FromMilliseconds(800));
        return tree.Nodes
            .Where(node => node.Name.Length > 0 && (selector.Role is null || RoleMatches(node.Role, selector.Role) || wanted.Length > 0))
            .Select(node => (node, score: wanted.Length == 0 ? 0 : Similarity(wanted, node.Name.ToLowerInvariant())))
            .OrderByDescending(pair => pair.score)
            .Take(6)
            .Select(pair => $"{pair.node.Role} \"{Clip(pair.node.Name, 60)}\"" + (pair.node.AutomationId is null ? "" : $" id={pair.node.AutomationId}"))
            .ToArray();
    }

    private static double Similarity(string a, string b)
    {
        if (b.Contains(a, StringComparison.Ordinal) || a.Contains(b, StringComparison.Ordinal)) return 1;
        var grams = new HashSet<string>();
        for (var i = 0; i + 1 < a.Length; i++) grams.Add(a.Substring(i, 2));
        if (grams.Count == 0) return 0;
        var hits = 0;
        for (var i = 0; i + 1 < b.Length; i++) if (grams.Contains(b.Substring(i, 2))) hits++;
        return hits / (double)Math.Max(grams.Count, b.Length - 1);
    }

    /// <summary>Token-efficient indented listing. Bounds use the observation's image pixels.</summary>
    public static string Compact(IReadOnlyList<UiaNode> nodes, Func<Rectangle, Rectangle?> toImage, int maxChars)
    {
        var builder = new StringBuilder(nodes.Count * 48);
        foreach (var node in nodes)
        {
            var line = new StringBuilder();
            line.Append(' ', Math.Min(node.Depth, 12) * 2);
            line.Append('[').Append(node.Index).Append("] ").Append(node.Role);
            if (node.Name.Length > 0) line.Append(" \"").Append(Escape(Clip(node.Name, 120))).Append('"');
            if (!string.IsNullOrEmpty(node.Value) && node.Value != node.Name) line.Append(" value=\"").Append(Escape(Clip(node.Value, 120))).Append('"');
            if (node.AutomationId is { Length: <= 48 } id && !LooksGenerated(id)) line.Append(" id=").Append(id);
            if (toImage(node.Bounds) is { } box) line.Append(" @").Append(box.X).Append(',').Append(box.Y).Append(',').Append(box.Width).Append(',').Append(box.Height);
            if (node.Focused) line.Append(" focused");
            if (node.Password) line.Append(" password");
            if (!node.Enabled) line.Append(" disabled");
            if (node.Selected) line.Append(" selected");
            if (node.Toggle is { } toggle) line.Append(toggle switch { "on" => " checked", "off" => " unchecked", _ => " mixed" });
            if (node.Expand is "expanded" or "collapsed") line.Append(' ').Append(node.Expand);
            if (node.Offscreen) line.Append(" offscreen");
            var verbs = Verbs(node);
            if (verbs.Length > 0) line.Append(" can=").Append(verbs);
            // Open menus, dialogs and popups are listed first; a same-named control behind them may be covered.
            if (node.Layer is not null && node.Parent < 0) line.Append(" (open ").Append(node.Layer).Append(", on top)");
            if (builder.Length + line.Length + 1 > maxChars)
            {
                builder.Append("… (").Append(nodes.Count - node.Index).Append(" more elements; raise max_text_chars or use find)");
                break;
            }
            builder.Append(line).Append('\n');
        }
        return builder.ToString();
    }

    private static string Verbs(UiaNode node)
    {
        var verbs = new List<string>(4);
        if ((node.Can & UiaCapabilities.Invoke) != 0 && node.Role is not ("Button" or "Hyperlink" or "MenuItem")) verbs.Add("invoke");
        if ((node.Can & UiaCapabilities.Toggle) != 0 && node.Role != "CheckBox") verbs.Add("toggle");
        if ((node.Can & UiaCapabilities.Expand) != 0 && node.Expand is null) verbs.Add("expand");
        if ((node.Can & UiaCapabilities.Value) != 0 && node.Role is not ("Edit" or "Document" or "ComboBox")) verbs.Add("set_value");
        if ((node.Can & UiaCapabilities.Range) != 0) verbs.Add("set_value");
        if ((node.Can & UiaCapabilities.Scroll) != 0) verbs.Add("scroll");
        return string.Join(',', verbs);
    }

    private static bool LooksGenerated(string id) =>
        id.Length > 24 && id.Count(char.IsAsciiHexDigit) > id.Length * 3 / 4;

    public static object Json(UiaNode node, Func<Rectangle, Rectangle?> toImage) => new
    {
        element_index = node.Index,
        depth = node.Depth,
        parent = node.Parent < 0 ? (int?)null : node.Parent,
        role = node.Role,
        name = node.Name,
        value = node.Value,
        automation_id = node.AutomationId,
        bounds = toImage(node.Bounds) is { } box ? new[] { box.X, box.Y, box.Width, box.Height } : null,
        enabled = node.Enabled,
        offscreen = node.Offscreen,
        focused = node.Focused,
        selected = node.Selected,
        toggle = node.Toggle,
        expand = node.Expand,
        interactive = node.Interactive,
        password = node.Password ? true : (bool?)null,
        layer = node.Layer
    };

    public static string? ReadSelectedText(UiaNode? focused, AutomationElement root, int limit)
    {
        if (limit <= 0) return null;
        foreach (var element in new[] { focused?.Element, root })
        {
            if (element is null) continue;
            try
            {
                if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern text) continue;
                var selected = string.Join(Environment.NewLine, text.GetSelection().Select(range => range.GetText(limit)));
                if (!string.IsNullOrEmpty(selected)) return Clip(selected, limit);
            }
            catch (Exception ex) when (IsUiaFailure(ex)) { }
        }
        return null;
    }

    public static string? ReadDocumentText(UiaNode? focused, AutomationElement root, int limit)
    {
        if (limit <= 0) return null;
        foreach (var element in new[] { focused?.Element, root })
        {
            if (element is null) continue;
            try
            {
                if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern text) continue;
                var value = text.DocumentRange.GetText(limit + 1);
                if (!string.IsNullOrWhiteSpace(value)) return value.Length > limit ? value[..limit] + "…" : value;
            }
            catch (Exception ex) when (IsUiaFailure(ex)) { }
        }
        return null;
    }

    /// <summary>The live focused element, read with one cached request.</summary>
    public static UiaNode? Focused()
    {
        using var dpi = DpiScope.Enter();
        try
        {
            using (CreateRequest().Activate())
            {
                var element = AutomationElement.FocusedElement;
                return element is null ? null : FromCached(element);
            }
        }
        catch (Exception ex) when (IsUiaFailure(ex)) { return null; }
    }

    /// <summary>Live element at a screen point; used to classify what a coordinate click would hit.</summary>
    public static UiaNode? At(Point screen)
    {
        using var dpi = DpiScope.Enter();
        try
        {
            using (CreateRequest().Activate())
            {
                var element = AutomationElement.FromPoint(new System.Windows.Point(screen.X, screen.Y));
                return element is null ? null : FromCached(element);
            }
        }
        catch (Exception ex) when (IsUiaFailure(ex)) { return null; }
    }

    /// <summary>
    /// The control a click on <paramref name="node"/> actually operates: the node itself when it is interactive, otherwise
    /// its nearest interactive ancestor within a few levels (a hit test returns the label text inside a button or link).
    /// </summary>
    public static UiaNode ActingControl(UiaNode node, int levels = 4)
    {
        if (node.Interactive) return node;
        using var dpi = DpiScope.Enter();
        try
        {
            using (CreateRequest().Activate())
            {
                var element = node.Element;
                for (var i = 0; i < levels; i++)
                {
                    element = TreeWalker.ControlViewWalker.GetParent(element, CacheRequest.Current);
                    if (element is null || element == AutomationElement.RootElement) break;
                    var parent = FromCached(element);
                    if (parent.Role == "Window") break;
                    if (parent.Interactive) return parent;
                }
            }
        }
        catch (Exception ex) when (IsUiaFailure(ex)) { }
        return node;
    }

    public static string Clip(string value, int limit) => value.Length <= limit ? value : value[..limit] + "…";

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
