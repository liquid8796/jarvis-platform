using System.Diagnostics;
using System.Windows.Automation;
using Jarvis.Protocol;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>
/// Reads a text field back after Jarvis types into it, so silently dropped or scrambled keys are reported instead of
/// assumed. Only plain text controls are read (never a password field), and the typed text never appears in an error.
/// </summary>
internal static class TypingCheck
{
    /// <summary>Fields longer than this are not read back: polling a large document would cost more than it tells.</summary>
    public const int MaxChars = 20000;
    private const int ChangeWaitMs = 1000, SettleMs = 300, StableMs = 200, StepMs = 25;

    internal sealed record Field(AutomationElement Element, string Text, string? Selection, nint Window);

    /// <summary>The focused field before typing, or null when it cannot (or must not) be read back.</summary>
    public static Field? Before(UiaNode? focused, string text, nint focusWindow)
    {
        if (focused is null || focused.Password || focused.Role is not ("Edit" or "ComboBox" or "Document")) return null;
        if (text.Length == 0 || text.Length > MaxChars || text.Any(c => char.IsControl(c) && c is not '\n' and not '\r')) return null;
        var current = Read(focused.Element);
        return current is null ? null : new Field(focused.Element, current, Selection(focused.Element), focusWindow);
    }

    public static string? Read(AutomationElement element)
    {
        try
        {
            if (element.Current.IsPassword) return null;
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) && value is ValuePattern valuePattern)
            {
                var text = valuePattern.Current.Value ?? "";
                return text.Length > MaxChars ? null : text;
            }
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) && pattern is TextPattern textPattern)
            {
                var text = textPattern.DocumentRange.GetText(MaxChars + 1);
                return text.Length > MaxChars ? null : text;
            }
        }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex) || ex is UnauthorizedAccessException) { }
        return null;
    }

    private static string? Selection(AutomationElement element)
    {
        try
        {
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern text) return null;
            var ranges = text.GetSelection();
            return ranges.Length == 1 ? ranges[0].GetText(MaxChars) : null;
        }
        catch (Exception ex) when (UiaSnapshot.IsUiaFailure(ex)) { return null; }
    }

    internal static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>
    /// "exact" when the field now holds the typed text in place of the selection, "changed" when it changed some other way
    /// (autocomplete, autocorrect, an input mask, a length limit, or lost keys), "unverified" when it cannot be read.
    /// Throws TYPE_NOT_DELIVERED when the field did not change at all, even after its UI thread caught up.
    /// </summary>
    public static string Verify(Field field, string typed, CancellationToken ct) =>
        Verify(field.Text, field.Selection, typed, () => Read(field.Element), () => DesktopWindows.WaitForIdle(field.Window), ct);

    internal static string Verify(string beforeText, string? selection, string typed, Func<string?> read, Func<bool> settle, CancellationToken ct)
    {
        var before = Normalize(beforeText);
        var expected = Normalize(typed);
        var selected = selection is null ? null : Normalize(selection);
        bool Exact(string after) =>
            after.Contains(expected, StringComparison.Ordinal) && after.Length - before.Length == expected.Length - (selected?.Length ?? 0);
        // Typing over a selection of the same text, or text already present when the selection is unknown, may leave the field as it was.
        var unchangedPlausible = selected is not null ? selected == expected : before.Contains(expected, StringComparison.Ordinal);

        string? WaitForChange(int limitMs)
        {
            var timer = Stopwatch.StartNew();
            while (true)
            {
                var now = read();
                if (now is null) return null;
                var text = Normalize(now);
                if (text != before) return text;
                if (timer.ElapsedMilliseconds >= limitMs) return before;
                if (ct.WaitHandle.WaitOne(StepMs)) ct.ThrowIfCancellationRequested();
            }
        }

        var after = WaitForChange(ChangeWaitMs);
        if (after is null) return "unverified";
        if (after == before)
        {
            if (unchangedPlausible) return "exact";
            if (!settle()) return "unverified";
            after = WaitForChange(SettleMs);
            if (after is null) return "unverified";
            if (after == before)
                throw new AgentRequestException("TYPE_NOT_DELIVERED",
                    "The focused field's text did not change, so the keys did not arrive (another control may have focus). Observe again before typing it again.");
        }
        // A slow app may still be working through the keys: wait until the text stops changing or matches.
        var stable = Stopwatch.StartNew();
        var total = Stopwatch.StartNew();
        while (!Exact(after) && stable.ElapsedMilliseconds < StableMs && total.ElapsedMilliseconds < ChangeWaitMs)
        {
            if (ct.WaitHandle.WaitOne(StepMs)) ct.ThrowIfCancellationRequested();
            var now = read();
            if (now is null) break;
            var text = Normalize(now);
            if (text != after) { after = text; stable.Restart(); }
        }
        return Exact(after) ? "exact" : "changed";
    }
}
