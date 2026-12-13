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
        Note a = store.Add("Gift ideas\nA book for Sam");
        store.Add("");

        NoteStore reloaded = NoteStore.LoadFrom(FilePath);
        Assert.Equal(2, reloaded.All.Count);
        Assert.Equal("Gift ideas\nA book for Sam", reloaded.Get(a.Id)!.Text);
        Assert.Equal("", reloaded.All[1].Text);
    }

    [Fact]
    public void Every_change_raises_Changed_but_an_unchanged_update_does_not()
    {
        NoteStore store = NoteStore.LoadFrom(FilePath);
        int changes = 0;
        store.Changed += () => changes++;
        Note n = store.Add("x");
        store.Update(n.Id, "y");
        store.Update(n.Id, "y");
        store.Delete(n.Id);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Newest_puts_the_most_recently_written_first()
    {
        var clock = new SteppingClock(new DateTime(2026, 12, 13, 9, 0, 0));
        NoteStore store = NoteStore.LoadFrom(FilePath, clock);
        Note first = store.Add("first");
        clock.Advance(TimeSpan.FromMinutes(1));
        Note second = store.Add("second");
        clock.Advance(TimeSpan.FromMinutes(1));
        store.Update(first.Id, "first, edited");

        Assert.Equal([first.Id, second.Id], store.Newest.Select(n => n.Id));
        Assert.Equal(new DateTime(2026, 12, 13, 9, 0, 0), store.Get(first.Id)!.CreatedUtc);
        Assert.Equal(new DateTime(2026, 12, 13, 9, 2, 0), store.Get(first.Id)!.UpdatedUtc);
    }

    [Fact]
    public void Update_and_delete_say_when_there_is_no_such_note()
    {
        NoteStore store = NoteStore.LoadFrom(FilePath);
        Assert.False(store.Update("nope", "x"));
        Assert.False(store.Delete("nope"));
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
    [InlineData("Gift ideas\nA book for Sam", "Gift ideas", "A book for Sam")]
    [InlineData("\n\n   Groceries  \n milk\n\n eggs ", "Groceries", "milk eggs")]
    [InlineData("one   line   only", "one line only", "")]
    [InlineData("   \n  ", "", "")]
    [InlineData("windows line\r\nendings\r\n", "windows line", "endings")]
    public void Title_and_preview_come_from_the_lines(string text, string title, string preview)
    {
        Assert.Equal(title, NoteText.Title(text));
        Assert.Equal(preview, NoteText.Preview(text));
    }

    [Fact]
    public void A_long_first_line_is_cut_short()
    {
        string title = NoteText.Title(new string('a', 200));
        Assert.Equal(80, title.Length);
        Assert.EndsWith("…", title);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("sam", true)]
    [InlineData("BOOK sam", true)]
    [InlineData("book bob", false)]
    public void Search_matches_every_word_anywhere(string query, bool matches) =>
        Assert.Equal(matches, NoteText.Matches(new Note { Text = "Gift ideas\nA book for Sam" }, query));

    /// <summary>A clock that moves only when told.</summary>
    private sealed class SteppingClock(DateTime utc) : TimeProvider
    {
        private DateTime _now = utc;
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(_now, DateTimeKind.Utc));
    }
}
