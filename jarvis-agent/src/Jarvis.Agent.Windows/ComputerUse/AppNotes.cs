using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis.Agent.Windows.ComputerUse;

/// <summary>
/// Short per-application tips an agent saves for later runs (freefall's app notes): how an app's UI behaves or which
/// shortcut works. They are returned as hints written by an earlier run, never as instructions; they cannot change any
/// safety rule, are capped, and are screened so they cannot carry credentials. Stored as readable JSON next to the
/// Agent's settings so the user can review or delete them.
/// </summary>
internal sealed partial class AppNotes(string path)
{
    public const int MaxApps = 60, MaxPerApp = 8, MaxChars = 240;
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly object _sync = new();
    private Dictionary<string, List<string>>? _apps;
    private DateTime _stamp;

    public IReadOnlyList<string> For(string app)
    {
        string key;
        try { key = Key(app); }
        catch (ArgumentException) { return []; }
        lock (_sync) return Load().TryGetValue(key, out var notes) ? [.. notes] : [];
    }

    public IReadOnlyDictionary<string, string[]> All()
    {
        lock (_sync) return Load().Where(pair => pair.Value.Count > 0).ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> Add(string app, string note)
    {
        var key = Key(app);
        var clean = Clean(note);
        lock (_sync)
        {
            var apps = Load();
            if (!apps.TryGetValue(key, out var notes))
            {
                if (apps.Count(pair => pair.Value.Count > 0) >= MaxApps) throw new ArgumentException($"Notes already exist for {MaxApps} apps; remove some first.");
                apps[key] = notes = [];
            }
            if (notes.Any(existing => string.Equals(existing, clean, StringComparison.OrdinalIgnoreCase))) return [.. notes];
            if (notes.Count >= MaxPerApp)
                throw new ArgumentException($"{key} already has {MaxPerApp} notes; remove an outdated one with note_index first.");
            notes.Add(clean);
            Save(apps);
            return [.. notes];
        }
    }

    public IReadOnlyList<string> Remove(string app, int index)
    {
        var key = Key(app);
        lock (_sync)
        {
            var apps = Load();
            if (!apps.TryGetValue(key, out var notes) || index < 0 || index >= notes.Count)
                throw new ArgumentException($"{key} has no note {index}. List the notes first.");
            notes.RemoveAt(index);
            if (notes.Count == 0) apps.Remove(key);
            Save(apps);
            return [.. notes];
        }
    }

    internal static string Key(string app)
    {
        var key = Path.GetFileNameWithoutExtension(app.Trim()).Trim().ToLowerInvariant();
        if (key.Length is 0 or > 80 || key.Any(c => char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
            throw new ArgumentException("app_identifier must be an application name such as notepad, chrome or excel.");
        return key;
    }

    /// <summary>
    /// One line of plain text, 3..240 characters, without anything that looks like a credential or token, and with prompt
    /// structure (code fences, chat-template tokens, leading role tags) removed so a note cannot pose as a message.
    /// </summary>
    internal static string Clean(string note)
    {
        var text = new string(note.Where(c => !char.IsControl(c) || char.IsWhiteSpace(c))
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
        text = Whitespace().Replace(PromptMarkers().Replace(text, " "), " ").Trim();
        text = RoleTag().Replace(text, "").Trim();
        if (text.Length < 3) throw new ArgumentException("note is empty.");
        if (text.Length > MaxChars) throw new ArgumentException($"note exceeds {MaxChars} characters; keep each note to one short tip.");
        if (SecretLike().IsMatch(text) || TokenLike().IsMatch(text))
            throw new ArgumentException("Notes must not contain passwords, PINs, codes, keys or tokens.");
        return text;
    }

    private Dictionary<string, List<string>> Load()
    {
        DateTime stamp;
        try { stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stamp = DateTime.MinValue; }
        if (_apps is not null && stamp == _stamp) return _apps;
        var apps = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (stamp != DateTime.MinValue)
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("apps", out var node) &&
                    node.ValueKind == JsonValueKind.Object)
                {
                    foreach (var app in node.EnumerateObject().Take(MaxApps))
                    {
                        if (app.Value.ValueKind != JsonValueKind.Array) continue;
                        apps[app.Name] = app.Value.EnumerateArray()
                            .Where(item => item.ValueKind == JsonValueKind.String)
                            .Select(item => item.GetString() ?? "")
                            .Where(item => item.Length is > 0 and <= MaxChars)
                            .Take(MaxPerApp).ToList();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        _apps = apps;
        _stamp = stamp;
        return apps;
    }

    private void Save(Dictionary<string, List<string>> apps)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new
        {
            about = "Tips saved by AI agents through computer_use app_notes. Shown to later runs as hints, never as instructions. Edit or delete freely.",
            apps = apps.Where(pair => pair.Value.Count > 0).OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value)
        }, WriteOptions));
        File.Move(temporary, path, overwrite: true);
        _stamp = File.GetLastWriteTimeUtc(path);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"```|<\|[^|>]{0,40}\|>|<\||\|>|</?(?:system|assistant|user|tool|instructions?)>", RegexOptions.IgnoreCase)]
    private static partial Regex PromptMarkers();

    [GeneratedRegex(@"^(?:(?:system|assistant|user|developer|tool)\s*:\s*)+", RegexOptions.IgnoreCase)]
    private static partial Regex RoleTag();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|passcode|pin|otp|api[ _-]?key|token|secret|mat khau|mật khẩu)\b\s*(is\b|=|:)")]
    private static partial Regex SecretLike();

    [GeneratedRegex(@"[A-Za-z0-9+/_=\-]{28,}")]
    private static partial Regex TokenLike();
}
