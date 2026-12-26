namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>
/// Resolves a described target ("the Save button", "second search result", "ô tìm kiếm") against accessibility elements
/// without a model: words are compared accent- and case-insensitively (prefixes count), role words narrow the kind of
/// control, ordinals count matches of the most common role in reading order, and elements in open menus or dialogs win
/// ties because they are on top.
/// </summary>
internal static class TargetQuery
{
    public const double Threshold = 0.5;

    private static readonly string[] TextRoles = ["Edit", "ComboBox", "Document"];
    private static readonly string[] ButtonRoles = ["Button", "SplitButton", "Hyperlink", "CheckBox", "RadioButton", "TabItem", "MenuItem"];

    private static readonly Dictionary<string, string[]> RoleWords = new(StringComparer.Ordinal)
    {
        ["field"] = TextRoles, ["box"] = TextRoles, ["input"] = TextRoles, ["textbox"] = TextRoles, ["searchbox"] = TextRoles,
        ["textfield"] = TextRoles, ["editor"] = TextRoles, ["button"] = ButtonRoles, ["btn"] = ButtonRoles, ["link"] = ["Hyperlink"],
        ["checkbox"] = ["CheckBox"], ["tab"] = ["TabItem"], ["menu"] = ["MenuItem", "Menu", "MenuBar"], ["radio"] = ["RadioButton"],
        ["dropdown"] = ["ComboBox"], ["combobox"] = ["ComboBox"], ["slider"] = ["Slider"], ["row"] = ["DataItem", "ListItem", "TreeItem"],
        ["result"] = ["ListItem", "DataItem", "Hyperlink", "TreeItem"], ["option"] = ["ListItem", "MenuItem", "RadioButton"],
        ["cell"] = ["DataItem"], ["password"] = TextRoles, ["nut"] = ButtonRoles, ["lien"] = ["Hyperlink"]
    };

    private static readonly Dictionary<string, int> Ordinals = new(StringComparer.Ordinal)
    {
        ["first"] = 1, ["1st"] = 1, ["second"] = 2, ["2nd"] = 2, ["third"] = 3, ["3rd"] = 3, ["fourth"] = 4, ["4th"] = 4,
        ["fifth"] = 5, ["5th"] = 5, ["sixth"] = 6, ["6th"] = 6, ["seventh"] = 7, ["7th"] = 7, ["eighth"] = 8, ["8th"] = 8,
        ["ninth"] = 9, ["9th"] = 9, ["tenth"] = 10, ["10th"] = 10, ["last"] = -1
    };

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "on", "in", "of", "to", "at", "for", "please", "that", "this", "it", "one", "item", "element", "named",
        "called", "labeled", "labelled", "with", "page", "screen", "window"
    };

    // Verbs that describe the action, not the target, unless they are all there is ("Open", "Select all").
    private static readonly HashSet<string> Verbs = new(StringComparer.Ordinal) { "click", "open", "press", "tap", "select", "choose" };

    private static readonly HashSet<string> Interactive = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button", "SplitButton", "Hyperlink", "CheckBox", "RadioButton", "TabItem", "MenuItem", "Edit", "ComboBox", "Document",
        "ListItem", "DataItem", "TreeItem", "Slider", "Spinner", "HeaderItem", "MenuBar"
    };

    internal sealed record Parsed(IReadOnlyList<string> Words, IReadOnlySet<string>? Roles, int? Ordinal, IReadOnlyList<string> RoleTokens);

    internal static Parsed Parse(string query)
    {
        var tokens = Words(query);
        int? ordinal = null;
        HashSet<string>? roles = null;
        var roleTokens = new List<string>();
        var content = new List<string>();
        var plain = new List<string>();
        foreach (var token in tokens)
        {
            if (ordinal is null && Ordinals.TryGetValue(token, out var value)) { ordinal = value; continue; }
            if (RoleWords.TryGetValue(token, out var kinds))
            {
                roles ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                roles.UnionWith(kinds);
                roleTokens.Add(token);
                continue;
            }
            plain.Add(token);
            if (!Stop.Contains(token)) content.Add(token);
        }
        if (content.Any(word => !Verbs.Contains(word))) content.RemoveAll(Verbs.Contains);
        // A query made only of filler words ("item", "Open") is still a name to look for.
        if (content.Count == 0 && roles is null) content = plain;
        return new Parsed(content, roles, ordinal, roleTokens);
    }

    /// <summary>Accent-free, lower-case words; a plural "s" is dropped from longer words so "results" finds "Result".</summary>
    internal static List<string> Words(string text)
    {
        var words = new List<string>();
        foreach (var word in SensitiveActions.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            words.Add(word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) ? word[..^1] : word);
        return words;
    }

    internal static double Score(Parsed query, UiaNode node)
    {
        if (node.Bounds.Width <= 0 || node.Bounds.Height <= 0) return 0;
        var candidate = new HashSet<string>(Words(string.Join(' ', node.Name, node.AutomationId ?? "", node.Password ? "" : node.Value ?? "")),
            StringComparer.Ordinal);
        double score;
        if (query.Words.Count == 0) score = query.Roles is null ? 0 : 0.6;
        else
        {
            var hits = query.Words.Count(word => candidate.Contains(word) ||
                candidate.Any(other => other.Length > 2 && word.Length > 2 && (other.StartsWith(word, StringComparison.Ordinal) || word.StartsWith(other, StringComparison.Ordinal))));
            score = hits / (double)query.Words.Count;
        }
        // "New tab" may be a button: a role word that is also part of the label is not a mismatch.
        if (query.Roles is { } roles)
            score = roles.Contains(node.Role) ? score + 0.3 : query.RoleTokens.Any(candidate.Contains) ? score + 0.15 : score * 0.5;
        if (node.Role == "Text") score *= 0.8;
        else if (!Interactive.Contains(node.Role)) score *= 0.6;
        if (node.Offscreen) score *= 0.7;
        if (!node.Enabled) score *= 0.9;
        return score;
    }

    /// <summary>Candidates at or above <see cref="Threshold"/>, best first; with an ordinal, the counted one first.</summary>
    public static IReadOnlyList<UiaNode> Rank(string query, IEnumerable<UiaNode> nodes)
    {
        var parsed = Parse(query);
        var scored = nodes.Select(node => (Node: node, Score: Score(parsed, node))).Where(item => item.Score >= Threshold).ToList();
        if (scored.Count == 0) return [];
        var ranked = scored
            .OrderByDescending(item => Math.Round(item.Score, 3))
            .ThenBy(item => item.Node.Layer is null ? 1 : 0)
            .ThenBy(item => item.Node.Bounds.Top)
            .ThenBy(item => item.Node.Bounds.Left)
            .Select(item => item.Node)
            .ToList();
        if (parsed.Ordinal is not { } ordinal) return ranked;
        var best = scored.Max(item => item.Score);
        var group = scored.Where(item => item.Score >= best - 0.15).Select(item => item.Node).ToList();
        var role = group.GroupBy(node => node.Role)
            .OrderByDescending(kind => kind.Count())
            .ThenBy(kind => kind.Key == "Text" ? 1 : 0)
            .First().Key;
        var reading = group.Where(node => node.Role == role)
            .OrderBy(node => node.Bounds.Top / 8)
            .ThenBy(node => node.Bounds.Left)
            .ToList();
        var index = ordinal == -1 ? reading.Count - 1 : ordinal - 1;
        if (index < 0 || index >= reading.Count) return [];
        var chosen = reading[index];
        return [chosen, .. ranked.Where(node => !ReferenceEquals(node, chosen))];
    }
}
