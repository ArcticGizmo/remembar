using System.Text.Json;

namespace Remembar.Claude;

/// <summary>A name the user gave a Claude config dir (an account), keyed by the dir's real path so it sticks through
/// links. Remembar's own, and the shape perch uses for the same thing.</summary>
public sealed class ConfigDirLabel
{
    public string Path { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>
/// What perch knows about Claude config dirs, read from its files when it's installed: the dirs it was told about and
/// their labels (its <c>settings.json</c>, for Settings → Claude → "Import from perch"), and which account each session
/// ran under (<c>session-accounts.json</c>, which settles sessions a shared <c>projects/</c> can't). Read-only: Remembar
/// never writes perch's files. Every read is best-effort; a missing or unreadable file reads as nothing.
/// </summary>
public sealed class PerchClaudeConfig
{
    public IReadOnlyList<string> ConfigDirs { get; init; } = [];
    public IReadOnlyList<ConfigDirLabel> Labels { get; init; } = [];

    /// <summary>Session id → the config-dir root it last ran under.</summary>
    public IReadOnlyDictionary<string, string> Accounts { get; init; } = new Dictionary<string, string>();

    /// <summary>Perch's data folder (<c>%APPDATA%\Perch</c>) for <paramref name="appData"/>.</summary>
    public static string FolderIn(string appData) => System.IO.Path.Combine(appData, "Perch");

    /// <summary>Reads perch's files from <paramref name="perchFolder"/>, or null when perch has never run here.</summary>
    public static PerchClaudeConfig? Load(string perchFolder)
    {
        string settings = System.IO.Path.Combine(perchFolder, "settings.json");
        string accounts = System.IO.Path.Combine(perchFolder, "session-accounts.json");
        if (!File.Exists(settings) && !File.Exists(accounts)) return null;
        var (dirs, labels) = ParseSettings(ReadText(settings));
        return new PerchClaudeConfig { ConfigDirs = dirs, Labels = labels, Accounts = ParseAccounts(ReadText(accounts)) };
    }

    /// <summary>Perch's <c>DeclaredConfigDirs</c> and <c>ConfigDirLabels</c> from its settings JSON.</summary>
    internal static (List<string> Dirs, List<ConfigDirLabel> Labels) ParseSettings(string? json)
    {
        var dirs = new List<string>();
        var labels = new List<ConfigDirLabel>();
        if (string.IsNullOrWhiteSpace(json)) return (dirs, labels);
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (dirs, labels);
            if (root.TryGetProperty("DeclaredConfigDirs", out JsonElement d) && d.ValueKind == JsonValueKind.Array)
                foreach (JsonElement e in d.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())) dirs.Add(e.GetString()!.Trim());
            if (root.TryGetProperty("ConfigDirLabels", out JsonElement l) && l.ValueKind == JsonValueKind.Array)
                foreach (JsonElement e in l.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.Object && Str(e, "Path") is { } path && Str(e, "Label") is { } label)
                        labels.Add(new ConfigDirLabel { Path = path, Label = label });
        }
        catch (JsonException ex) { Diagnostics.Swallowed(ex, "PerchClaudeConfig.ParseSettings"); }
        return (dirs, labels);
    }

    /// <summary>Perch's <c>session-accounts.json</c>: <c>{ "&lt;id&gt;": { "Root": "…", "SeenUtc": "…" } }</c>.</summary>
    internal static Dictionary<string, string> ParseAccounts(string? json)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return map;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                if (ClaudeSessionReader.IsValidId(p.Name) && p.Value.ValueKind == JsonValueKind.Object && Str(p.Value, "Root") is { } root)
                    map[p.Name] = root;
        }
        catch (JsonException ex) { Diagnostics.Swallowed(ex, "PerchClaudeConfig.ParseAccounts"); }
        return map;
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim() : null;

    private static string? ReadText(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Swallowed(ex, "PerchClaudeConfig.ReadText");
            return null;
        }
    }
}

/// <summary>Merging perch's config dirs and labels into Remembar's settings: "Import from perch".</summary>
public static class ConfigDirImport
{
    /// <summary>Adds the dirs and labels from <paramref name="perch"/> that <paramref name="dirs"/> and
    /// <paramref name="labels"/> don't already have (compared by real path), leaving the user's own labels alone.
    /// Returns how many of each it added.</summary>
    public static (int Dirs, int Labels) Merge(List<string> dirs, List<ConfigDirLabel> labels, PerchClaudeConfig perch,
        string primaryRoot, Func<string, string>? resolveReal = null)
    {
        resolveReal ??= ClaudeConfigSet.ResolveRealPath;
        string Real(string p) => Clean(resolveReal(Clean(p)));
        var known = dirs.Select(Real).Append(Real(primaryRoot)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int addedDirs = 0, addedLabels = 0;
        foreach (string dir in perch.ConfigDirs)
        {
            if (!known.Add(Real(dir))) continue;
            dirs.Add(Clean(dir));
            addedDirs++;
        }
        var labelled = labels.Select(l => Real(l.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (ConfigDirLabel l in perch.Labels)
        {
            if (string.IsNullOrWhiteSpace(l.Label) || !labelled.Add(Real(l.Path))) continue;
            labels.Add(new ConfigDirLabel { Path = Real(l.Path), Label = l.Label.Trim() });
            addedLabels++;
        }
        return (addedDirs, addedLabels);
    }

    private static string Clean(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"'))); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }
}
