using Remembar.Markdown;
using Remembar.Notes;

namespace Remembar.Tests;

/// <summary>The markdown of notes: how a note splits into blocks, how a line's inline markup reads, the editor's rules,
/// links, and the checklist.</summary>
public sealed class MarkdownTests
{
    // ── Blocks ──

    [Theory]
    [InlineData("", MdKind.Blank, "")]
    [InlineData("   ", MdKind.Blank, "")]
    [InlineData("Just words", MdKind.Paragraph, "Just words")]
    [InlineData("# Title", MdKind.Heading, "Title")]
    [InlineData("### Smaller  ", MdKind.Heading, "Smaller")]
    [InlineData("#", MdKind.Paragraph, "#")]
    [InlineData("# ", MdKind.Heading, "")]
    [InlineData("-", MdKind.Paragraph, "-")]
    [InlineData("1.", MdKind.Paragraph, "1.")]
    [InlineData(">", MdKind.Paragraph, ">")]
    [InlineData("#hashtag", MdKind.Paragraph, "#hashtag")]
    [InlineData("- milk", MdKind.Bullet, "milk")]
    [InlineData("* eggs", MdKind.Bullet, "eggs")]
    [InlineData("- ", MdKind.Bullet, "")]
    [InlineData("*not a list*", MdKind.Paragraph, "*not a list*")]
    [InlineData("1. first", MdKind.Numbered, "first")]
    [InlineData("12) twelfth", MdKind.Numbered, "twelfth")]
    [InlineData("- [ ] book venue", MdKind.Task, "book venue")]
    [InlineData("- [x] sent", MdKind.Task, "sent")]
    [InlineData("* [X] shouted", MdKind.Task, "shouted")]
    [InlineData("1. [ ] numbered task", MdKind.Task, "numbered task")]
    [InlineData("- [ ] ", MdKind.Task, "")]
    [InlineData("- [ ]", MdKind.Task, "")]
    [InlineData("- [x]tight", MdKind.Bullet, "[x]tight")]
    [InlineData("> quoted", MdKind.Quote, "quoted")]
    [InlineData("---", MdKind.Rule, "")]
    [InlineData("* * *", MdKind.Rule, "")]
    [InlineData("___", MdKind.Rule, "")]
    public void A_line_reads_as(string line, MdKind kind, string content)
    {
        MdBlock b = MdBlocks.ParseLine(line);
        Assert.Equal(kind, b.Kind);
        Assert.Equal(content, b.Content);
        if (content.Length > 0) Assert.Equal(content, line.Substring(b.ContentStart, content.Length));
    }

    [Fact]
    public void A_list_item_knows_its_depth_and_whether_it_is_ticked()
    {
        Assert.Equal(0, MdBlocks.ParseLine("- a").Depth);
        Assert.Equal(1, MdBlocks.ParseLine("  - [x] b").Depth);
        Assert.True(MdBlocks.ParseLine("  - [x] b").Checked);
        Assert.Equal(2, MdBlocks.ParseLine("\t- c").Depth);
        Assert.Equal(2, MdBlocks.ParseLine("## two").Level);
    }

    [Fact]
    public void Code_fences_and_tables_are_one_block_each_and_the_rest_one_a_line()
    {
        string note = "Intro\n```cs\nvar x = 1;\n# not a heading\n```\n| a | b |\n|---|:-:|\n| 1 | 2 |\nafter";
        List<MdBlock> blocks = MdBlocks.Split(note);
        Assert.Equal([MdKind.Paragraph, MdKind.Code, MdKind.Table, MdKind.Paragraph], blocks.Select(b => b.Kind));
        Assert.Equal((1, 4), (blocks[1].FirstLine, blocks[1].LineCount));
        Assert.Equal("cs", blocks[1].Language);
        Assert.Equal((5, 3), (blocks[2].FirstLine, blocks[2].LineCount));
        Assert.Equal(8, blocks[3].FirstLine);
    }

    [Fact]
    public void An_unclosed_fence_runs_to_the_end()
    {
        List<MdBlock> blocks = MdBlocks.Split("```\ncode\nmore");
        Assert.Single(blocks);
        Assert.Equal(3, blocks[0].LineCount);
    }

    [Fact]
    public void A_code_blocks_lines_sit_between_its_fences()
    {
        List<string> closed = MdBlocks.Lines("x\n```\na\nb\n```");
        Assert.Equal((2, 2), MdBlocks.CodeLines(closed, MdBlocks.Split(closed)[1]));
        List<string> open = MdBlocks.Lines("```\na");
        Assert.Equal((1, 1), MdBlocks.CodeLines(open, MdBlocks.Split(open)[0]));
    }

    [Fact]
    public void A_fence_with_nothing_to_close_it_gets_one()
    {
        Assert.Equal("```", MdBlocks.MissingClose(MdBlocks.Lines("```cs\n\nlater words"), 0));
        Assert.Equal("~~~~", MdBlocks.MissingClose(MdBlocks.Lines("~~~~\n"), 0));
        Assert.Null(MdBlocks.MissingClose(MdBlocks.Lines("```\n\n```"), 0));
        Assert.Null(MdBlocks.MissingClose(MdBlocks.Lines("words\n"), 0));
    }

    [Fact]
    public void Pipes_without_a_delimiter_row_are_just_lines()
    {
        Assert.All(MdBlocks.Split("| a |\n| b |"), b => Assert.Equal(MdKind.Paragraph, b.Kind));
    }

    [Theory]
    [InlineData("")]
    [InlineData("one")]
    [InlineData("a\n\nb\n")]
    [InlineData("# T\n- [ ] x\n  - [x] y\n```\nz\n```\n| a |\n|---|\n| 1 |")]
    public void Splitting_never_changes_the_note(string note)
    {
        List<string> lines = MdBlocks.Lines(note);
        List<MdBlock> blocks = MdBlocks.Split(lines);
        Assert.Equal(lines.Count, blocks.Sum(b => b.LineCount));
        Assert.Equal(note, MdBlocks.Join(lines));
    }

    [Fact]
    public void Table_cells_and_alignment()
    {
        Assert.Equal(["a", "b|c", "d"], MdBlocks.Cells(@"| a | b\|c | d |"));
        Assert.Equal([MdAlign.Left, MdAlign.Center, MdAlign.Right], MdBlocks.Alignments("|---|:-:|--:|"));
    }

    // ── Inline ──

    private static string Show(string text) => string.Join(" ", MdInline.Parse(text).Select(r =>
        r.Style == MdStyle.None ? $"[{r.Text}]" : $"[{r.Text}:{r.Style}{(r.Target is null ? "" : "→" + r.Target)}]"));

    [Theory]
    [InlineData("plain", "[plain]")]
    [InlineData("a **b** c", "[a ] [b:Bold] [ c]")]
    [InlineData("__b__", "[b:Bold]")]
    [InlineData("*i* and _i_", "[i:Italic] [ and ] [i:Italic]")]
    [InlineData("***both***", "[both:Bold, Italic]")]
    [InlineData("~~gone~~", "[gone:Strike]")]
    [InlineData("*a **b** c*", "[a :Italic] [b:Bold, Italic] [ c:Italic]")]
    [InlineData("**a *b***", "[a :Bold] [b:Bold, Italic]")]
    [InlineData("snake_case_name", "[snake_case_name]")]
    [InlineData("2 * 3 * 4", "[2 * 3 * 4]")]
    [InlineData("**open", "[**open]")]
    [InlineData("`co*de*`", "[co*de*:Code]")]
    [InlineData("`` a`b ``", "[a`b:Code]")]
    [InlineData("`open", "[`open]")]
    [InlineData(@"\*not\*", "[*] [not] [*]")]
    [InlineData("[docs](https://x.org)", "[docs:Link→https://x.org]")]
    [InlineData("[**bold** docs](https://x.org)", "[bold:Bold, Link→https://x.org] [ docs:Link→https://x.org]")]
    [InlineData("[spec](C:\\My Docs\\spec.pdf)", "[spec:Link→C:\\My Docs\\spec.pdf]")]
    [InlineData("[spec](<C:\\a (b)\\c.pdf>)", "[spec:Link→C:\\a (b)\\c.pdf]")]
    [InlineData("[t](https://x.org \"Title\")", "[t:Link→https://x.org]")]
    [InlineData("![shot](C:\\pics\\a.png)", "[shot:Link→C:\\pics\\a.png]")]
    [InlineData("[no target]", "[[no target]]")]
    [InlineData("<https://x.org>", "[https://x.org:Link→https://x.org]")]
    [InlineData("<C:\\My Docs\\a.txt>", "[C:\\My Docs\\a.txt:Link→C:\\My Docs\\a.txt]")]
    [InlineData("<b>", "[<b>]")]
    [InlineData("see https://x.org/a.", "[see ] [https://x.org/a:Link→https://x.org/a] [.]")]
    [InlineData("(www.x.org)", "[(] [www.x.org:Link→www.x.org] [)]")]
    [InlineData("in C:\\work\\notes.txt, ok", "[in ] [C:\\work\\notes.txt:Link→C:\\work\\notes.txt] [, ok]")]
    [InlineData("\\\\server\\share\\x", "[\\\\server\\share\\x:Link→\\\\server\\share\\x]")]
    [InlineData("%USERPROFILE%\\Downloads", "[%USERPROFILE%\\Downloads:Link→%USERPROFILE%\\Downloads]")]
    [InlineData("https://en.wikipedia.org/wiki/Map_(disambiguation)", "[https://en.wikipedia.org/wiki/Map_(disambiguation):Link→https://en.wikipedia.org/wiki/Map_(disambiguation)]")]
    [InlineData("https:// nothing", "[https:// nothing]")]
    [InlineData("`C:\\code`", "[C:\\code:Code]")]
    public void Inline_markup_reads_as(string text, string expected) => Assert.Equal(expected, Show(text));

    // ── Editing a link (a click opens its popover) ──

    [Theory]
    [InlineData("a [**b** c](x) d", 2, 2, 5, "b c", "x")]
    [InlineData("a [**b** c](x) d", 4, 2, 5, "b c", "x")]
    [InlineData("go https://x.org now", 5, 3, 16, "https://x.org", "https://x.org")]
    [InlineData("<C:\\My Docs\\a.txt>", 0, 0, 16, "C:\\My Docs\\a.txt", "C:\\My Docs\\a.txt")]
    public void A_click_finds_the_whole_link(string source, int at, int start, int end, string text, string target)
    {
        MdLink link = new MdLine(source).LinkAt(at)!;
        Assert.Equal((start, end, text, target), (link.TextStart, link.TextEnd, link.Text, link.Target));
    }

    [Theory]
    [InlineData("a [b](x) d", 5)] // the "d"
    [InlineData("a [b](x) d", 1)] // the space before it
    [InlineData("plain words", 0)]
    public void A_click_off_a_link_finds_none(string source, int at) => Assert.Null(new MdLine(source).LinkAt(at));

    [Theory]
    // New target, same words.
    [InlineData("see [docs](https://x.org) now", 4, "docs", "https://y.org", "see [docs](https://y.org) now")]
    // Words left alone keep their markup.
    [InlineData("[**bold** docs](https://x.org)", 0, "bold docs", "https://y.org", "[**bold** docs](https://y.org)")]
    [InlineData("[**bold** docs](https://x.org)", 0, "new words", "https://x.org", "[new words](https://x.org)")]
    // A bare address stays bare while it reads as itself, and gets words when given some.
    [InlineData("go https://x.org now", 3, "https://x.org", "https://y.org", "go https://y.org now")]
    [InlineData("go https://x.org now", 3, "the site", "https://x.org", "go [the site](https://x.org) now")]
    [InlineData("in C:\\work\\notes.txt, ok", 3, "C:\\work\\notes.txt", "C:\\work\\other.txt", "in C:\\work\\other.txt, ok")]
    [InlineData("go https://x.org now", 3, "https://x.org", "C:\\My Docs\\a.txt", "go [C:\\My Docs\\a.txt](<C:\\My Docs\\a.txt>) now")]
    [InlineData("<https://x.org>", 0, "https://x.org", "https://y.org", "<https://y.org>")]
    // Words that showed the address follow it; empty words show it.
    [InlineData("[](https://x.org)", 0, "https://x.org", "https://y.org", "[https://y.org](https://y.org)")]
    [InlineData("[docs](https://x.org)", 0, "", "https://x.org", "[https://x.org](https://x.org)")]
    // Targets with spaces go in angle brackets; brackets in the words are escaped; an image stays one.
    [InlineData("[spec](x)", 0, "spec", "C:\\My Docs\\spec.pdf", "[spec](<C:\\My Docs\\spec.pdf>)")]
    [InlineData("[docs](https://x.org)", 0, "a [b]", "https://x.org", "[a \\[b\\]](https://x.org)")]
    [InlineData("![shot](C:\\pics\\a.png)", 0, "shot", "C:\\pics\\b.png", "![shot](C:\\pics\\b.png)")]
    // No target takes the link off, leaving its words (and their markup).
    [InlineData("see [docs](https://x.org) now", 4, "docs", "", "see docs now")]
    [InlineData("[**bold** docs](https://x.org)", 0, "bold docs", " ", "**bold** docs")]
    [InlineData("[docs](https://x.org)", 0, "new *words*", "", "new \\*words\\*")]
    // Off a link, nothing changes.
    [InlineData("plain words", 2, "x", "https://x.org", "plain words")]
    public void Editing_a_link_rewrites_only_the_link(string source, int at, string text, string target, string expected)
    {
        (string written, int caret) = new MdLine(source).EditLink(at, text, target);
        Assert.Equal(expected, written);
        // Just before the caret is the end of the link's words, going where it was told.
        var line = new MdLine(written);
        if (expected != source && target.Trim().Length > 0) Assert.Equal(target.Trim(), line.LinkAt(line.ToDisplay(caret) - 1)?.Target);
    }

    [Fact]
    public void After_editing_a_link_the_caret_goes_after_it()
    {
        (string written, int caret) = new MdLine("see [docs](https://x.org) now").EditLink(4, "docs", "https://y.org");
        Assert.Equal("see [docs](https://y.org)", written[..caret]);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "--new-window")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--new-window")]
    [InlineData(@"""C:\Program Files\Mozilla Firefox\firefox.exe""", "-new-window")]
    [InlineData(@"C:\Tools\SomeBrowser.exe", null)]
    [InlineData(null, null)]
    public void A_middle_click_asks_the_browser_for_a_new_window(string? exe, string? expected) =>
        Assert.Equal(expected, LinkTargets.NewWindowSwitch(exe));

    [Theory]
    [InlineData("a **b** [c](https://x) `d` \\* e")]
    [InlineData("see C:\\x\\y.txt and *more*")]
    public void Every_run_is_its_own_stretch_of_the_source(string text)
    {
        foreach (MdRun r in MdInline.Parse(text)) Assert.Equal(r.Text, text.Substring(r.Start, r.Text.Length));
    }

    [Fact]
    public void Plain_text_drops_the_markup() => Assert.Equal("Buy milk and eggs", MdInline.Plain("**Buy** [milk](https://x) and `eggs`"));

    // ── Editing ──

    [Theory]
    [InlineData("- a", "- ")]
    [InlineData("  * a", "  * ")]
    [InlineData("- [x] done", "- [ ] ")]
    [InlineData("    - [ ] deep", "    - [ ] ")]
    [InlineData("9. nine", "10. ")]
    [InlineData("3) three", "4) ")]
    [InlineData("1. [ ] numbered task", "2. [ ] ")]
    [InlineData("> said", "> ")]
    [InlineData("# heading", "")]
    [InlineData("words", "")]
    public void Enter_carries_the_list_on(string line, string next) => Assert.Equal(next, MdEdit.Continuation(line));

    [Theory]
    [InlineData("- ", true)]
    [InlineData("- [ ] ", true)]
    [InlineData("2. ", true)]
    [InlineData("> ", true)]
    [InlineData(">", false)]
    [InlineData("- a", false)]
    [InlineData("", false)]
    public void An_empty_item_ends_the_list(string line, bool empty) => Assert.Equal(empty, MdEdit.IsEmptyItem(line));

    [Fact]
    public void Ending_an_empty_item_steps_out_a_level_then_out_of_the_list()
    {
        Assert.Equal("- [ ] ", MdEdit.EndItem("  - [ ] "));
        Assert.Equal("", MdEdit.EndItem("- [ ] "));
        Assert.Equal("", MdEdit.EndItem("> "));
    }

    [Theory]
    [InlineData("- [ ] a", "- [x] a")]
    [InlineData("  - [X] a", "  - [ ] a")]
    [InlineData("1. [ ] a", "1. [x] a")]
    [InlineData("- a [ ] b", "- a [ ] b")]
    [InlineData("words", "words")]
    public void Ticking_flips_only_the_box(string line, string after) => Assert.Equal(after, MdEdit.ToggleTask(line));

    [Fact]
    public void Indenting_and_outdenting()
    {
        Assert.Equal("  - a", MdEdit.Indent("- a"));
        Assert.Equal("- a", MdEdit.Outdent("  - a"));
        Assert.Equal(" - a", MdEdit.Outdent("   - a"));
        Assert.Equal("- a", MdEdit.Outdent("\t- a"));
        Assert.Equal("- a", MdEdit.Outdent("- a"));
    }

    [Theory]
    [InlineData("make this bold", 5, 4, "**", "make **this** bold", 7, 4)]
    [InlineData("make **this** bold", 7, 4, "**", "make this bold", 5, 4)]
    [InlineData("make **this** bold", 5, 8, "**", "make this bold", 5, 4)]
    [InlineData("caret", 5, 0, "*", "caret**", 6, 0)]
    [InlineData("an *it* word", 4, 2, "*", "an it word", 3, 2)]
    public void Wrapping_a_selection(string line, int start, int length, string marker, string after, int newStart, int newLength) =>
        Assert.Equal((after, newStart, newLength), MdEdit.ToggleWrap(line, start, length, marker));

    [Theory]
    [InlineData("the docs", "https://x.org", "[the docs](https://x.org)")]
    [InlineData("spec", "C:\\My Docs\\spec.pdf", "[spec](<C:\\My Docs\\spec.pdf>)")]
    [InlineData("", "https://x.org", null)]
    [InlineData("words", "more words", null)]
    [InlineData("a", "https://x.org\nsecond", null)]
    public void Pasting_a_link_over_words_links_them(string selected, string pasted, string? expected) =>
        Assert.Equal(expected, MdEdit.LinkSelection(selected, pasted));

    // ── Links ──

    [Theory]
    [InlineData("https://x.org", LinkKind.Web, "https://x.org")]
    [InlineData("mailto:sam@x.org", LinkKind.Web, "mailto:sam@x.org")]
    [InlineData("www.x.org", LinkKind.Web, "https://www.x.org")]
    [InlineData("C:\\work\\a.txt", LinkKind.Path, "C:\\work\\a.txt")]
    [InlineData("C:/work/a.txt", LinkKind.Path, "C:\\work\\a.txt")]
    [InlineData("<C:\\My Docs>", LinkKind.Path, "C:\\My Docs")]
    [InlineData("\\\\server\\share", LinkKind.Path, "\\\\server\\share")]
    [InlineData("%APPDATA%\\Remembar", LinkKind.Path, "%APPDATA%\\Remembar")]
    [InlineData("file:///C:/work/a%20b.txt", LinkKind.Path, "C:\\work\\a b.txt")]
    [InlineData("notes.txt", LinkKind.None, "notes.txt")]
    [InlineData("javascript:alert(1)", LinkKind.None, "javascript:alert(1)")]
    [InlineData("", LinkKind.None, "")]
    public void A_link_goes_to(string raw, LinkKind kind, string target) => Assert.Equal((kind, target), LinkTargets.Resolve(raw));

    [Theory]
    [InlineData("C:\\tools\\setup.exe", true)]
    [InlineData("C:\\scripts\\go.PS1", true)]
    [InlineData("C:\\links\\app.lnk", true)]
    [InlineData("C:\\docs\\spec.pdf", false)]
    [InlineData("C:\\docs", false)]
    public void Programs_are_shown_in_their_folder_not_run(string path, bool reveal) => Assert.Equal(reveal, LinkTargets.ShouldReveal(path));

    [Fact]
    public void A_dropped_file_becomes_a_link_to_it()
    {
        Assert.Equal("[spec v2.pdf](<C:\\My Docs\\spec v2.pdf>)", LinkTargets.FileLink("C:\\My Docs\\spec v2.pdf"));
        Assert.Equal("[Projects](<D:\\Projects\\>)", LinkTargets.FileLink("D:\\Projects\\"));
    }

    // ── Checklist ──

    private const string Checklist = "Plan\n- [x] book venue\n- [ ] send **invites**\n  - [ ] print\n```\n- [ ] not a box\n```";

    [Fact]
    public void The_checklist_counts_its_boxes_outside_code()
    {
        Assert.Equal((1, 3), MdChecklist.Count(Checklist));
        Assert.Equal((0, 0), MdChecklist.Count("no boxes"));
        Assert.Equal(["book venue", "send invites", "print"], MdChecklist.Items(Checklist).Select(i => i.Text));
    }

    [Fact]
    public void Ticking_is_told_apart_from_other_edits()
    {
        string ticked = Checklist.Replace("- [ ] send", "- [x] send");
        Assert.Equal([("send invites", true)], MdChecklist.Toggles(Checklist, ticked)!);
        Assert.Equal([("send invites", false)], MdChecklist.Toggles(ticked, Checklist)!);
        Assert.Null(MdChecklist.Toggles(Checklist, ticked + "\nmore"));
        Assert.Null(MdChecklist.Toggles(Checklist, Checklist.Replace("venue", "hall")));
        Assert.Null(MdChecklist.Toggles(Checklist, Checklist));
    }

    // ── Notes list ──

    [Fact]
    public void A_notes_preview_reads_without_markup()
    {
        string note = "# Gift ideas\n- [ ] a **book** for Sam\n---\n```\ncode\n```\n| who | what |\n|---|---|\n| Mum | seeds |";
        Assert.Equal("Gift ideas a book for Sam code who what Mum seeds", NoteText.Preview(note));
    }

    // ── Editing a line in place ──

    [Fact]
    public void A_line_maps_its_words_to_its_markdown()
    {
        var line = new MdLine("a **b** c");
        Assert.Equal("a b c", line.Text);
        Assert.Equal(4, line.ToSource(2)); // before "b": inside the bold
        Assert.Equal(7, line.ToSource(3)); // after "b": outside it
        Assert.Equal(9, line.ToSource(5));
        Assert.Equal(2, line.ToDisplay(3)); // in the opening markers
        Assert.Equal(3, line.ToDisplay(6)); // in the closing ones
        Assert.Equal(5, line.ToDisplay(9));
    }

    [Fact]
    public void Typing_markers_formats_as_they_close()
    {
        string source = "make ";
        foreach (char c in "**bold**")
        {
            var line = new MdLine(source);
            source = line.Insert(line.Text.Length, c.ToString()).Source;
        }
        Assert.Equal("make **bold**", source);
        Assert.Equal("make bold", new MdLine(source).Text);
    }

    [Theory]
    [InlineData("**b**", 1, "x", "**b**x")]
    [InlineData("**b**", 0, "x", "**xb**")]
    [InlineData("[go](https://x.org)", 2, "!", "[go](https://x.org)!")]
    [InlineData("[go](https://x.org)", 1, "o", "[goo](https://x.org)")]
    public void Typing_at_the_edge_of_a_style(string source, int at, string typed, string expected) =>
        Assert.Equal(expected, new MdLine(source).Insert(at, typed).Source);

    [Theory]
    [InlineData("a **bold** c", 3, 5, "a **bd** c")]
    [InlineData("a **b** c", 2, 3, "a  c")]
    [InlineData("a **bold** c", 4, 8, "a **bo**")]
    [InlineData("[link](https://x.org) after", 0, 4, " after")]
    [InlineData("\\*x", 0, 1, "x")]
    [InlineData("2 * 3", 1, 2, "2* 3")]
    public void Deleting_leaves_no_broken_markup(string source, int start, int end, string expected) =>
        Assert.Equal(expected, new MdLine(source).Delete(start, end));

    [Fact]
    public void Copying_takes_the_markup_with_whole_words()
    {
        var line = new MdLine("a **b** c");
        Assert.Equal("**b**", line.SourceOf(2, 3));
        Assert.Equal("a **b** c", line.SourceOf(0, 5));
        Assert.Equal("d**", new MdLine("**bold**").SourceOf(3, 4));
    }

    [Theory]
    [InlineData("*a* ***b***")]
    [InlineData("x `y` [z](https://q.org) ~~w~~")]
    [InlineData("2 * 3 * 4")]
    [InlineData("see https://x.org and C:\\work")]
    [InlineData("[spec](<C:\\My Docs\\a.pdf>)")]
    [InlineData("**a** _b_ `c`")]
    [InlineData("\\*literal\\*")]
    public void Written_out_again_it_reads_the_same(string source)
    {
        List<MdChar> chars = new MdLine(source).Chars();
        Assert.Equal(chars, new MdLine(MdWriter.Write(chars)).Chars());
    }

    [Fact]
    public void Adjacent_styles_are_written_so_they_stay_apart()
    {
        List<MdChar> chars = [new('a', MdStyle.Italic, null), new('b', MdStyle.Bold | MdStyle.Italic, null)];
        string written = MdWriter.Write(chars);
        Assert.Equal(chars, new MdLine(written).Chars());
    }

    [Theory]
    [InlineData("[ ] buy milk", "- [ ] buy milk")]
    [InlineData("[] buy milk", "- [ ] buy milk")]
    [InlineData("[x] done", "- [x] done")]
    [InlineData("- [] x", "- [ ] x")]
    [InlineData("  [ ] nested", "  - [ ] nested")]
    [InlineData("- [ ] x", null)]
    [InlineData("[link](x)", null)]
    [InlineData("words", null)]
    public void Typing_a_box_makes_a_task(string line, string? expected) => Assert.Equal(expected, MdEdit.InputRule(line));

    [Theory]
    [InlineData("  - [ ] milk", "  - [ ] ")]
    [InlineData("### Title", "### ")]
    [InlineData("plain", "")]
    [InlineData("12. twelve", "12. ")]
    public void A_lines_prefix_is_its_marker(string line, string prefix) => Assert.Equal(prefix, MdEdit.Prefix(line));

    [Theory]
    [InlineData("hello world", 5, "hello", " world")]
    [InlineData("a **bold** c", 3, "a **b**", "**old** c")]
    [InlineData("a **b** c", 0, "", "a **b** c")]
    [InlineData("a **b** c", 5, "a **b** c", "")]
    public void Enter_splits_a_line_keeping_both_halves_formatted(string source, int at, string before, string after) =>
        Assert.Equal((before, after), new MdLine(source).SplitAt(at));

    [Theory]
    [InlineData("make this bold", 5, 9, MdStyle.Bold, "make **this** bold")]
    [InlineData("make **this** bold", 5, 9, MdStyle.Bold, "make this bold")]
    [InlineData("an it word", 3, 5, MdStyle.Italic, "an *it* word")]
    [InlineData("**bold**", 0, 2, MdStyle.Italic, "***bo*ld**")]
    public void Ctrl_B_and_I_toggle_a_style(string source, int start, int end, MdStyle style, string expected) =>
        Assert.Equal(expected, new MdLine(source).ToggleStyle(start, end, style));

    [Theory]
    [InlineData("foo.bar", 7, 4)]
    [InlineData("foo.", 4, 3)]
    [InlineData("foo", 3, 0)]
    [InlineData("say hello  ", 11, 4)]
    [InlineData("a -> b", 4, 2)]
    [InlineData("", 0, 0)]
    public void Ctrl_backspace_takes_one_token(string text, int at, int expected) => Assert.Equal(expected, MdEdit.TokenLeft(text, at));

    [Theory]
    [InlineData("foo.bar", 0, 3)]
    [InlineData("foo.bar", 3, 4)]
    [InlineData("foo  bar", 0, 5)]
    [InlineData("  bar", 0, 2)]
    public void Ctrl_delete_takes_one_token(string text, int at, int expected) => Assert.Equal(expected, MdEdit.TokenRight(text, at));
}
