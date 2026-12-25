using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>
/// Heuristics for actions that are hard to undo (sending, deleting, paying). Matching actions get a short on-screen
/// review countdown that the user can cancel with Esc or by moving the mouse, mirroring Skydive's review pause.
/// </summary>
internal static partial class SensitiveActions
{
    private static readonly string[] Phrases =
    [
        "send", "submit", "post", "publish", "tweet", "reply all", "delete", "remove", "erase", "discard", "purge", "wipe",
        "format disk", "format drive", "uninstall", "permanently", "overwrite", "empty recycle bin", "empty trash", "purchase",
        "buy", "buy now", "pay", "pay now", "payment", "checkout", "check out", "place order", "order now", "complete order",
        "transfer", "withdraw", "donate", "confirm", "merge pull request", "squash and merge", "rebase and merge", "confirm merge",
        "deploy", "shut down", "shutdown", "restart", "reboot", "sign and send",
        "gui", "dang", "xoa", "go cai dat", "thanh toan", "mua", "mua ngay", "dat hang", "chuyen khoan", "chuyen tien",
        "xac nhan", "nap tien", "rut tien", "huy don"
    ];

    private static readonly HashSet<string> SensitiveChords = new(StringComparer.OrdinalIgnoreCase)
    {
        "shift+delete", "ctrl+enter", "ctrl+return", "alt+s", "ctrl+shift+enter"
    };

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
    private static partial Regex CamelBoundary();

    /// <summary>Returns a short reason when an element label looks irreversible; otherwise null.</summary>
    public static string? ForElement(string? name, string? automationId)
    {
        foreach (var label in new[] { name, automationId })
        {
            if (string.IsNullOrWhiteSpace(label) || label.Length > 80) continue;
            var normalized = " " + Normalize(label) + " ";
            foreach (var phrase in Phrases)
                if (normalized.Contains(" " + phrase + " ", StringComparison.Ordinal))
                    return $"'{label.Trim()}' looks irreversible ({phrase})";
        }
        return null;
    }

    public static string? ForChord(string chord) =>
        SensitiveChords.Contains(chord.Replace(" ", "", StringComparison.Ordinal)) ? $"'{chord}' may send or permanently delete" : null;

    /// <summary>Lower-case, accent-free, words separated by single spaces ("Gửi ngay!" -> "gui ngay", "SendButton" -> "send button").</summary>
    internal static string Normalize(string value)
    {
        var decomposed = value.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(c);
        var split = CamelBoundary().Replace(builder.ToString(), " ");
        return Separators().Replace(split.ToLowerInvariant(), " ").Trim();
    }
}
