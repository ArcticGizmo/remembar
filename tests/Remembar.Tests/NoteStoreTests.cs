using Remembar.Notes;

namespace Remembar.Tests;

public sealed class NoteStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remembar-tests-" + Guid.NewGuid().ToString("n"));
    private string FilePath => Path.Combine(_dir, "notes.json");

    public NoteStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Fact]
    public void Round_trips_notes_through_the_file()
    {
        NoteStore store = NoteStore.LoadFrom(FilePath);
        Note a = store.Add("Gift ideas", "A book for Sam");
        store.Add(null, "");

        NoteStore reloaded = NoteStore.LoadFrom(FilePath);
        Assert.Equal(2, reloaded.All.Count);
        Assert.Equal("Gift ideas", reloaded.Get(a.Id)!.Name);
        Assert.Equal("A book for Sam", reloaded.Get(a.Id)!.Text);
        Assert.Equal("Unnamed (1)", reloaded.All[1].Name);
        Assert.Equal("", reloaded.All[1].Text);
    }

    [Fact]
    public void Every_change_raises_Changed_but_an_unchanged_update_does_not()
    {
        NoteStore store = NoteStore.LoadFrom(FilePath);
        int changes = 0;
        store.Changed += () => changes++;
        Note n = store.Add("x", "x");
        store.Update(n.Id, "y");
        store.Update(n.Id, "y");
        store.Rename(n.Id, "z");
        store.Rename(n.Id, "z");
        store.Delete(n.Id);
        Assert.Equal(4, changes);
    }

    [Fact]
    public void Editing_stamps_the_note_but_keeps_when_it_was_made()
    {
        var clock = new SteppingClock(new DateTime(2026, 12, 13, 9, 0, 0));
        NoteStore store = NoteStore.LoadFrom(FilePath, clock);
        Note first = store.Add("first", "");
        clock.Advance(TimeSpan.FromMinutes(2));
        store.Update(first.Id, "first, edited");

        Assert.Equal(new DateTime(2026, 12, 13, 9, 0, 0), store.Get(first.Id)!.CreatedUtc);
        Assert.Equal(new DateTime(2026, 12, 13, 9, 2, 0), store.Get(first.Id)!.UpdatedUtc);
        Assert.True(NoteText.EditedSinceCreated(first));
    }

    [Fact]
    public void Words_typed_just_after_a_note_is_made_are_not_an_edit()
    {
        var clock = new SteppingClock(new DateTime(2026, 12, 13, 9, 0, 0));
        NoteStore store = NoteStore.LoadFrom(FilePath, clock);
        Note n = store.Add("first", "");
        clock.Advance(TimeSpan.FromSeconds(20));
        store.Update(n.Id, "a few words");
        Assert.False(NoteText.EditedSinceCreated(n));
    }

    [Theory]
    [InlineData(NoteSort.Created, "c,b,a")]          // newest made first; editing a doesn't move it
    [InlineData(NoteSort.CreatedOldest, "a,b,c")]
    [InlineData(NoteSort.Edited, "a,c,b")]           // a was written in last
    public void Orders_the_list_by_the_chosen_sort(NoteSort sort, string expected)
    {
        var clock = new SteppingClock(new DateTime(2026, 12, 13, 9, 0, 0));
        NoteStore store = NoteStore.LoadFrom(FilePath, clock);
        Note a = store.Add("a", "");
        clock.Advance(TimeSpan.FromMinutes(1));
        store.Add("b", "");
        clock.Advance(TimeSpan.FromMinutes(1));
        store.Add("c", "");
        clock.Advance(TimeSpan.FromMinutes(1));
        store.Update(a.Id, "a, edited");

        Assert.Equal(expected, string.Join(",", store.Ordered(sort).Select(n => n.Name)));
    }

    [Fact]
    public void Sorting_by_name_ignores_case_and_puts_unnamed_notes_last_by_number()
    {
        NoteStore store = NoteStore.LoadFrom(FilePath);
        foreach (string? name in (string?[])["zebra", null, "Apple", null, "mango"]) store.Add(name, "x");
        for (int i = 3; i <= 10; i++) store.Add(null, "x"); // up to "Unnamed (10)", which mustn't sort before (2)

        Assert.Equal(["Apple", "mango", "zebra", "Unnamed (1)", "Unnamed (2)", "Unnamed (3)"],
            store.Ordered(NoteSort.Name).Select(n => n.Name).Take(6));
        Assert.Equal("Unnamed (10)", store.Ordered(NoteSort.Name).Last().Name);
    }

    [Fact]
    public void Update_and_delete_say_when_there_is_no_such_note()
    {
        NoteStore store = NoteStore.LoadFrom(FilePath);
        Assert.False(store.Update("nope", "x"));
        Assert.False(store.Rename("nope", "x"));
        Assert.False(store.Delete("nope"));
    }

    [Fact]
    public void Notes_from_before_names_are_unnamed_oldest_first_and_saved_so()
    {
        File.WriteAllText(FilePath, """
            { "version": 1, "notes": [
              { "id": "b", "text": "Second", "createdUtc": "2026-12-12T09:00:00Z", "updatedUtc": "2026-12-12T09:00:00Z" },
              { "id": "a", "text": "First", "createdUtc": "2026-12-11T09:00:00Z", "updatedUtc": "2026-12-13T09:00:00Z" }
            ] }
            """);
        NoteStore store = NoteStore.LoadFrom(FilePath);
        Assert.Equal("Unnamed (1)", store.Get("a")!.Name);
        Assert.Equal("Unnamed (2)", store.Get("b")!.Name);
        Assert.Equal(new DateTime(2026, 12, 13, 9, 0, 0), store.Get("a")!.UpdatedUtc); // naming isn't an edit

        string saved = File.ReadAllText(FilePath);
        Assert.Contains("\"version\": 2", saved);
        Assert.Equal("Unnamed (2)", NoteStore.LoadFrom(FilePath).Get("b")!.Name);
    }

    [Fact]
    public void A_note_without_a_name_takes_the_next_free_number()
    {
        NoteStore store = NoteStore.LoadFrom(FilePath);
        Note one = store.Add("  ", "a");
        Note two = store.Add(null, "b");
        store.Rename(one.Id, "Groceries");
        Assert.Equal("Unnamed (3)", store.Add("", "c").Name); // one past the highest, not a gap filled
        Assert.Equal("Unnamed (2)", two.Name);
        Assert.Equal("Named", store.Add("  Named ", "").Name);
    }

    [Fact]
    public void A_rename_is_trimmed_stamped_and_never_blank()
    {
        var clock = new SteppingClock(new DateTime(2026, 12, 13, 9, 0, 0));
        NoteStore store = NoteStore.LoadFrom(FilePath, clock);
        Note n = store.Add(null, "x");
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(store.Rename(n.Id, "  Gift ideas "));
        Assert.Equal("Gift ideas", n.Name);
        Assert.Equal(new DateTime(2026, 12, 13, 9, 5, 0), n.UpdatedUtc);
        Assert.False(store.Rename(n.Id, "   "));
        Assert.Equal("Gift ideas", n.Name);
    }

    [Theory]
    [InlineData("Unnamed (1)", 1)]
    [InlineData("Unnamed (12)", 12)]
    [InlineData("Unnamed (0)", 0)]
    [InlineData("Unnamed (x)", 0)]
    [InlineData("Unnamed (-1)", 0)]
    [InlineData("unnamed (1)", 0)]
    [InlineData("Unnamed (1) ideas", 0)]
    [InlineData("Gift ideas", 0)]
    [InlineData(null, 0)]
    public void Only_a_made_up_name_counts_as_unnamed(string? name, int number)
    {
        Assert.Equal(number, NoteText.UnnamedNumber(name));
        Assert.Equal(number > 0, NoteText.IsUnnamed(name));
    }

    [Fact]
    public void An_unreadable_file_is_kept_aside_before_starting_over()
    {
        File.WriteAllText(FilePath, "{ not json");
        NoteStore store = NoteStore.LoadFrom(FilePath);
        Assert.Empty(store.All);
        Assert.Equal("{ not json", File.ReadAllText(NoteStore.UnreadableCopyPath(FilePath)));
    }

    [Theory]
    [InlineData("Gift ideas\nA book for Sam", "Gift ideas A book for Sam")]
    [InlineData("\n\n   Groceries  \n milk\n\n eggs ", "Groceries milk eggs")]
    [InlineData("one   line   only", "one line only")]
    [InlineData("   \n  ", "")]
    [InlineData("windows line\r\nendings\r\n", "windows line endings")]
    public void The_preview_runs_the_lines_together(string text, string preview) =>
        Assert.Equal(preview, NoteText.Preview(text));

    [Fact]
    public void A_long_preview_is_cut_short()
    {
        string preview = NoteText.Preview(new string('a', 200));
        Assert.Equal(140, preview.Length);
        Assert.EndsWith("…", preview);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("sam", true)]
    [InlineData("BOOK sam", true)]
    [InlineData("book bob", false)]
    [InlineData("gift", true)]
    [InlineData("gift sam", true)]
    public void Search_matches_every_word_in_the_name_or_the_text(string query, bool matches) =>
        Assert.Equal(matches, NoteText.Matches(new Note { Name = "Gift ideas", Text = "A book for Sam" }, query));

    /// <summary>A clock that moves only when told.</summary>
    private sealed class SteppingClock(DateTime utc) : TimeProvider
    {
        private DateTime _now = utc;
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(_now, DateTimeKind.Utc));
    }
}
