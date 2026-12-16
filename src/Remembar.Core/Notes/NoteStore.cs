using System.Text.Json;
using System.Text.Json.Serialization;
using Remembar.Store;

namespace Remembar.Notes;

/// <summary>A note: free text jotted down, apart from any task, under a name of its own.</summary>
public sealed class Note
{
    /// <summary>Stable 32-hex id.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("n");

    /// <summary>What the note is called; never blank in the store. One not named by hand is "Unnamed (n)"
    /// (<see cref="NoteText.Unnamed"/>), and so is every note from before notes had names (file version 1).</summary>
    public string? Name { get; set; }

    public string Text { get; set; } = "";

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>When its name or text last changed.</summary>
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

    /// <summary>Every note, in the order the Notes list shows them (<see cref="NoteText.Order"/>).</summary>
    public IEnumerable<Note> Ordered(NoteSort sort) => NoteText.Order(_notes, sort);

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
            var store = new NoteStore(path, notes, clock);
            // Notes from before names (and any that lost theirs) are "Unnamed (n)", oldest first, for you to rename.
            // Saved at once, so the numbers don't shift if another note comes or goes first.
            List<Note> nameless = notes.Where(n => string.IsNullOrWhiteSpace(n.Name)).OrderBy(n => n.CreatedUtc).ToList();
            foreach (Note n in nameless) n.Name = store.NextUnnamed();
            if (nameless.Count > 0) store.Save();
            return store;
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

    /// <summary>The next free "Unnamed (n)": one past the highest in use.</summary>
    public string NextUnnamed() =>
        NoteText.Unnamed(_notes.Select(n => NoteText.UnnamedNumber(n.Name)).DefaultIfEmpty(0).Max() + 1);

    /// <summary>Adds a note and saves. Returns it. A blank <paramref name="name"/> makes it the next "Unnamed (n)".</summary>
    public Note Add(string? name, string text)
    {
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        name = name?.Trim();
        var note = new Note { Name = string.IsNullOrEmpty(name) ? NextUnnamed() : name, Text = text, CreatedUtc = now, UpdatedUtc = now };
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

    /// <summary>Renames a note (trimmed), stamps it and saves. False when there's no such note or the name is blank
    /// (a note always has one); true (and nothing saved) when it's unchanged.</summary>
    public bool Rename(string id, string name)
    {
        name = (name ?? "").Trim();
        if (Get(id) is not { } note || name.Length == 0) return false;
        if (note.Name == name) return true;
        note.Name = name;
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
        Save();
        Changed?.Invoke();
    }

    private void Save()
    {
        try
        {
            var file = new NoteFile { Version = NoteFile.CurrentVersion, Notes = _notes };
            StateDirectory.WriteAtomic(_path, JsonSerializer.Serialize(file, NoteJsonContext.Default.NoteFile));
        }
        // Losing a write is better than crashing the tray; the log keeps the trace.
        catch (Exception ex) { Diagnostics.Swallowed(ex, "NoteStore.Save"); }
    }
}

/// <summary>The order of the Notes list, chosen there and kept in the settings.</summary>
public enum NoteSort
{
    /// <summary>The newest note first, by when it was made: a note keeps its place while you write in it.</summary>
    Created,

    /// <summary>The oldest note first.</summary>
    CreatedOldest,

    /// <summary>The note written in most recently first.</summary>
    Edited,

    /// <summary>By name, A to Z; the "Unnamed (n)" ones last, in their number's order.</summary>
    Name,
}

/// <summary>How a note reads in a list, and whether it matches a search. Pure.</summary>
public static class NoteText
{
    private const int PreviewMax = 140;
    private const string UnnamedPrefix = "Unnamed (";

    /// <summary>The name a note gets when it isn't given one: "Unnamed (3)".</summary>
    public static string Unnamed(int number) => $"{UnnamedPrefix}{number})";

    /// <summary>The n of an "Unnamed (n)" name; 0 for any other name.</summary>
    public static int UnnamedNumber(string? name) =>
        name is not null && name.StartsWith(UnnamedPrefix, StringComparison.Ordinal) && name.EndsWith(')')
        && int.TryParse(name.AsSpan(UnnamedPrefix.Length, name.Length - UnnamedPrefix.Length - 1), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 0;

    /// <summary>The name is one the store gave it, not one you chose.</summary>
    public static bool IsUnnamed(string? name) => UnnamedNumber(name) > 0;

    /// <summary><paramref name="notes"/> in <paramref name="sort"/>'s order. Ties fall back to the newest made first, then
    /// the id, so the order never wobbles between rebuilds.</summary>
    public static IEnumerable<Note> Order(IEnumerable<Note> notes, NoteSort sort) => sort switch
    {
        NoteSort.CreatedOldest => notes.OrderBy(n => n.CreatedUtc).ThenBy(n => n.Id, StringComparer.Ordinal),
        NoteSort.Edited => notes.OrderByDescending(n => n.UpdatedUtc).ThenByDescending(n => n.CreatedUtc).ThenBy(n => n.Id, StringComparer.Ordinal),
        NoteSort.Name => notes.OrderBy(n => IsUnnamed(n.Name)).ThenBy(n => UnnamedNumber(n.Name))
                              .ThenBy(n => n.Name ?? "", StringComparer.CurrentCultureIgnoreCase)
                              .ThenByDescending(n => n.CreatedUtc).ThenBy(n => n.Id, StringComparer.Ordinal),
        _ => notes.OrderByDescending(n => n.CreatedUtc).ThenBy(n => n.Id, StringComparer.Ordinal),
    };

    /// <summary>Whether a note has been written in since it was made: anything more than a minute later counts (a new
    /// note's first words land a moment after it's made, and that's still its making).</summary>
    public static bool EditedSinceCreated(Note note) => note.UpdatedUtc - note.CreatedUtc > TimeSpan.FromMinutes(1);

    /// <summary>Its lines run together on one line as they read (and cut short); empty for a blank note.</summary>
    public static string Preview(string text)
    {
        string all = string.Join(" ", Lines(text));
        return all.Length > PreviewMax ? all[..(PreviewMax - 1)].TrimEnd() + "…" : all;
    }

    /// <summary>Every word of <paramref name="query"/> appears in the note's name or text, case ignored. An empty query
    /// matches all.</summary>
    public static bool Matches(Note note, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .All(word => (note.Name ?? "").Contains(word, StringComparison.OrdinalIgnoreCase)
                              || note.Text.Contains(word, StringComparison.OrdinalIgnoreCase));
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
    /// <summary>2: notes have names (version 1 notes are named "Unnamed (n)" on load).</summary>
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;
    public List<Note> Notes { get; set; } = [];
}

/// <summary>Source-generated JSON (trim/AOT-safe).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(NoteFile))]
internal sealed partial class NoteJsonContext : JsonSerializerContext;
