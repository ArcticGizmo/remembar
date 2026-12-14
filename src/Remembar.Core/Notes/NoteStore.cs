using System.Text.Json;
using System.Text.Json.Serialization;
using Remembar.Store;

namespace Remembar.Notes;

/// <summary>A note: free text jotted down, apart from any task. Its first line reads as its title.</summary>
public sealed class Note
{
    /// <summary>Stable 32-hex id.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("n");

    public string Text { get; set; } = "";

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>When its text last changed; the Notes list puts the most recently written first.</summary>
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// The notes, persisted as <c>notes.json</c> in the <see cref="StateDirectory"/>, beside the tasks and apart from
/// them. Like <see cref="Todos.TodoStore"/>, it's one shared instance per process, used on the UI thread; every
/// mutation saves and raises <see cref="Changed"/>, and a file that won't parse is copied aside to
/// <c>notes.unreadable.json</c> before the list starts over.
/// </summary>
public sealed class NoteStore
{
    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly List<Note> _notes;

    private NoteStore(string path, List<Note> notes, TimeProvider clock)
    {
        _path = path;
        _notes = notes;
        _clock = clock;
    }

    /// <summary>Raised after any change has been saved.</summary>
    public event Action? Changed;

    /// <summary>Every note, in creation order.</summary>
    public IReadOnlyList<Note> All => _notes;

    /// <summary>Every note, the most recently written first.</summary>
    public IEnumerable<Note> Newest => _notes.OrderByDescending(n => n.UpdatedUtc).ThenByDescending(n => n.CreatedUtc);

    public static string DefaultPath => StateDirectory.Combine("notes.json");

    public static NoteStore Load(TimeProvider? clock = null) => LoadFrom(DefaultPath, clock);

    public static NoteStore LoadFrom(string path, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        string? json = null;
        try
        {
            if (!File.Exists(path)) return new NoteStore(path, [], clock);
            json = File.ReadAllText(path);
            List<Note> notes = JsonSerializer.Deserialize(json, NoteJsonContext.Default.NoteFile)?.Notes ?? [];
            foreach (Note n in notes) n.Text ??= "";
            return new NoteStore(path, notes, clock);
        }
        catch (Exception ex)
        {
            Diagnostics.Swallowed(ex, "NoteStore.Load");
            if (!string.IsNullOrWhiteSpace(json))
            {
                try { StateDirectory.WriteAtomic(UnreadableCopyPath(path), json); }
                catch (Exception copyEx) { Diagnostics.Swallowed(copyEx, "NoteStore.Load.CopyUnreadable"); }
            }
            return new NoteStore(path, [], clock);
        }
    }

    internal static string UnreadableCopyPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", "notes.unreadable.json");

    public Note? Get(string id) => _notes.Find(n => n.Id == id);

    /// <summary>Adds a note and saves. Returns it.</summary>
    public Note Add(string text)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        var note = new Note { Text = text, CreatedUtc = now, UpdatedUtc = now };
        _notes.Add(note);
        Commit();
        return note;
    }

    /// <summary>Replaces a note's text, stamps it and saves. False when there's no such note; true (and nothing saved)
    /// when the text is unchanged.</summary>
    public bool Update(string id, string text)
    {
        if (Get(id) is not { } note) return false;
        if (note.Text == text) return true;
        note.Text = text;
        note.UpdatedUtc = _clock.GetUtcNow().UtcDateTime;
        Commit();
        return true;
    }

    public bool Delete(string id)
    {
        if (_notes.RemoveAll(n => n.Id == id) == 0) return false;
        Commit();
        return true;
    }

    /// <summary>Deletes every note matching <paramref name="match"/> in one save. Returns how many went.</summary>
    public int DeleteWhere(Func<Note, bool> match)
    {
        int removed = _notes.RemoveAll(n => match(n));
        if (removed > 0) Commit();
        return removed;
    }

    private void Commit()
    {
        try
        {
            var file = new NoteFile { Version = NoteFile.CurrentVersion, Notes = _notes };
            StateDirectory.WriteAtomic(_path, JsonSerializer.Serialize(file, NoteJsonContext.Default.NoteFile));
        }
        // Losing a write is better than crashing the tray; the log keeps the trace.
        catch (Exception ex) { Diagnostics.Swallowed(ex, "NoteStore.Save"); }
        Changed?.Invoke();
    }
}

/// <summary>How a note reads in a list, and whether it matches a search. Pure.</summary>
public static class NoteText
{
    private const int TitleMax = 80;
    private const int PreviewMax = 140;

    /// <summary>Its first line with any text on it, trimmed (and cut short if long); empty for a blank note.</summary>
    public static string Title(string text)
    {
        string line = Lines(text).FirstOrDefault() ?? "";
        return line.Length > TitleMax ? line[..(TitleMax - 1)].TrimEnd() + "…" : line;
    }

    /// <summary>The lines after the title, run together on one line (and cut short); empty when there are none.</summary>
    public static string Preview(string text)
    {
        string rest = string.Join(" ", Lines(text).Skip(1));
        return rest.Length > PreviewMax ? rest[..(PreviewMax - 1)].TrimEnd() + "…" : rest;
    }

    /// <summary>Every word of <paramref name="query"/> appears in the note, case ignored. An empty query matches all.</summary>
    public static bool Matches(Note note, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .All(word => note.Text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    // Each line as it reads: markdown's markers gone ("# Gift ideas" is "Gift ideas", "- [ ] seeds" is "seeds"), fences
    // and rules dropped, runs of spaces made one.
    private static IEnumerable<string> Lines(string text) =>
        (text ?? "").Split('\n').Select(Shown).Select(l => string.Join(" ", l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Where(l => l.Length > 0);

    private static string Shown(string line)
    {
        string t = line.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("~~~", StringComparison.Ordinal)) return "";
        if (t.StartsWith('|')) return string.Join("  ", Remembar.Markdown.MdBlocks.Cells(t).Where(c => !c.All(ch => ch is '-' or ':')).Select(Remembar.Markdown.MdInline.Plain));
        Remembar.Markdown.MdBlock b = Remembar.Markdown.MdBlocks.ParseLine(line);
        return b.Kind == Remembar.Markdown.MdKind.Rule ? "" : Remembar.Markdown.MdInline.Plain(b.Content);
    }
}

/// <summary>The on-disk shape of <c>notes.json</c>.</summary>
public sealed class NoteFile
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public List<Note> Notes { get; set; } = [];
}

/// <summary>Source-generated JSON (trim/AOT-safe).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(NoteFile))]
internal sealed partial class NoteJsonContext : JsonSerializerContext;
