using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>
/// Heuristics for actions that are hard to undo (sending, deleting, paying, signing in, running commands). Matching
/// actions get a short on-screen review countdown that the user can cancel with Esc or by moving the mouse, mirroring
/// Skydive's review pause. Rules distilled from the open-source Skydive alternatives (freefall, opensky, deskdive,
/// divemakeup): what an element is matters as much as its name, a dialog's text speaks for its buttons, and Enter means
/// "run" in a terminal and "send" in a messenger.
/// </summary>
internal static partial class SensitiveActions
{
    private static readonly string[] Phrases =
    [
        "send", "submit", "post", "publish", "tweet", "reply all", "delete", "remove", "erase", "discard", "purge", "wipe",
        "format disk", "format drive", "uninstall", "permanently", "overwrite", "empty recycle bin", "empty trash", "purchase",
        "buy", "buy now", "pay", "pay now", "payment", "checkout", "check out", "place order", "order now", "complete order",
        "transfer", "withdraw", "donate", "confirm", "merge pull request", "squash and merge", "rebase and merge", "confirm merge",
        "deploy", "shut down", "shutdown", "restart", "reboot", "sign and send", "don t save", "do not save", "discard changes",
        "sign in", "log in", "login", "log on", "subscribe", "top up", "close account", "delete account",
        "gui", "dang", "xoa", "go cai dat", "thanh toan", "mua", "mua ngay", "dat hang", "chuyen khoan", "chuyen tien",
        "xac nhan", "nap tien", "rut tien", "huy don", "khong luu", "dang nhap", "xoa vinh vien", "dang ky goi"
    ];

    // Words in a label that name a page or a setting rather than an action ("Forgot password?", "Show password").
    private static readonly string[] NotActions = ["forgot", "show password", "hide password", "check out branch", "checkout branch"];

    // Elements whose names are content (a mail subject, a cell, a file in a tree), not what pressing them does. Plain
    // Text and Image are judged by name: a hit test lands on the label inside a button, and web "buttons" are often text.
    private static readonly HashSet<string> ContentRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "ListItem", "DataItem", "TreeItem", "Edit", "Document", "ComboBox", "Header", "HeaderItem", "Table", "List", "Tree"
    };

    // Buttons that leave a dialog as it is.
    private static readonly HashSet<string> BackOutNames = new(StringComparer.Ordinal)
    {
        "cancel", "no", "close", "not now", "later", "maybe later", "remind me later", "skip", "skip for now", "back", "previous",
        "learn more", "more info", "details", "help", "got it", "keep", "keep editing", "go back", "khong", "huy", "huy bo", "dong",
        "de sau", "bo qua", "quay lai", "tro lai"
    };

    private static readonly HashSet<string> SensitiveChords = new(StringComparer.OrdinalIgnoreCase)
    {
        "shift+delete", "ctrl+enter", "ctrl+return", "alt+s", "ctrl+shift+enter"
    };

    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "wt", "OpenConsole", "conhost", "cmd", "powershell", "pwsh", "powershell_ise", "wsl", "wslhost", "bash",
        "mintty", "alacritty", "wezterm", "wezterm-gui", "Hyper", "Tabby", "putty", "kitty", "ubuntu", "MobaXterm", "Termius", "Warp"
    };

    private static readonly HashSet<string> Messengers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms-teams", "Teams", "msteams", "slack", "Zalo", "WhatsApp", "Telegram", "Discord", "Messenger", "Signal", "Skype", "Viber",
        "LINE", "WeChat", "Weixin", "Zoom", "Lark", "Feishu", "KakaoTalk", "Element", "Mattermost", "Rocket.Chat"
    };

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
    private static partial Regex CamelBoundary();

    // A money amount: "$4.99", "4,99 €", "USD 20", "45.000 đ", "120k VND".
    private const string Amount =
        @"(?:(?:us|ca|au|nz|hk|s)?[$€£¥₹₽₩₺₫]|\b(?:usd|eur|gbp|jpy|inr|rub|chf|cad|aud|vnd)\b)\s*\d[\d.,\s]*k?" +
        @"|\d[\d.,\s]*k?\s*(?:[$€£¥₹₽₩₺₫]|\b(?:usd|eur|gbp|jpy|inr|rub|chf|cad|aud|vnd|vnđ|dollars?|euros?|đồng|dong)\b|đ(?!\w))";

    // A button that is only a price ("$4.99", "49.000 ₫ / tháng"), or one that pays, sends or buys an amount.
    [GeneratedRegex(@"^\s*(?:" + Amount + @")\s*(?:/\s*(?:mo|month|yr|year|week|tháng|năm)\.?|(?:per|a) (?:month|year|week))?\s*$" +
        @"|\b(?:for|buy|pay|send|tip|donate|transfer|top ?up|subscribe|upgrade|unlock|install|get|mua|nạp|chuyển|thanh toán)\b.*(?:" + Amount + ")",
        RegexOptions.IgnoreCase)]
    private static partial Regex Price();

    /// <summary>Returns a short reason when acting on an element looks irreversible; otherwise null.</summary>
    public static string? ForElement(string? name, string? automationId, string? role = null)
    {
        if (role is not null && ContentRoles.Contains(role)) return null;
        if (name is { Length: > 0 and <= 80 } && Price().IsMatch(name)) return $"'{name.Trim()}' looks like a payment";
        foreach (var label in new[] { name, automationId })
        {
            if (string.IsNullOrWhiteSpace(label) || label.Length > 80) continue;
            var normalized = " " + Normalize(label) + " ";
            if (NotActions.Any(phrase => normalized.Contains(" " + phrase, StringComparison.Ordinal))) continue;
            if (Phrase(normalized) is { } phrase) return $"'{label.Trim()}' looks irreversible ({phrase})";
        }
        return null;
    }

    /// <summary>
    /// A button in a dialog whose text is risky ("Permanently delete 3 items?") asks even when it is only "OK" or "Yes",
    /// unless it backs out (Cancel, No, Later).
    /// </summary>
    public static string? ForDialogButton(string? name, string? dialogText)
    {
        if (string.IsNullOrWhiteSpace(dialogText) || BacksOut(name)) return null;
        var normalized = " " + Normalize(dialogText.Length > 400 ? dialogText[..400] : dialogText) + " ";
        if (Price().IsMatch(dialogText)) return $"'{name?.Trim()}' in a dialog that mentions a payment";
        return Phrase(normalized) is { } phrase ? $"'{name?.Trim()}' in a dialog about '{phrase}'" : null;
    }

    public static bool BacksOut(string? name) => name is not null && BackOutNames.Contains(Normalize(name));

    private static string? Phrase(string normalized)
    {
        foreach (var phrase in Phrases)
            if (normalized.Contains(" " + phrase + " ", StringComparison.Ordinal)) return phrase;
        return null;
    }

    public static string? ForChord(string chord)
    {
        var key = chord.Replace(" ", "", StringComparison.Ordinal);
        return SensitiveChords.Contains(key) ? $"'{chord}' may send or permanently delete" : null;
    }

    /// <summary>Keys whose meaning depends on the app in front: Enter runs a command in a terminal and sends in a messenger.</summary>
    public static string? ForKeyInApp(string chord, string? app)
    {
        var key = chord.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        if (IsTerminal(app))
        {
            if (key is "enter" or "ctrl+m" or "ctrl+j") return $"Enter runs the command line in {app}";
            if (key is "ctrl+v" or "shift+insert" or "ctrl+shift+v") return $"pasting into {app} runs any line breaks as commands";
        }
        return IsMessenger(app) && key == "enter" ? $"Enter sends the message in {app}" : null;
    }

    public static bool IsTerminal(string? app) => app is not null && Terminals.Contains(Stem(app));

    public static bool IsMessenger(string? app) => app is not null && Messengers.Contains(Stem(app));

    private static string Stem(string app) => app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;

    /// <summary>
    /// Lower-case, accent-free, words separated by single spaces ("Gửi ngay!" -> "gui ngay", "SendButton" -> "send button").
    /// Invisible format characters (zero-width spaces and joiners, soft hyphens, direction marks) are removed, not spaced,
    /// so "Se\u200Bnd" still reads "send".
    /// </summary>
    internal static string Normalize(string value)
    {
        var visible = new StringBuilder(value.Length);
        foreach (var c in value)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format) visible.Append(c);
        var decomposed = visible.ToString().Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(c);
        var split = CamelBoundary().Replace(builder.ToString(), " ");
        return Separators().Replace(split.ToLowerInvariant(), " ").Trim();
    }
}
