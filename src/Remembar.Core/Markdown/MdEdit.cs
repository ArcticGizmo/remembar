using System.Globalization;
using System.Text.RegularExpressions;

namespace Remembar.Markdown;

/// <summary>
/// The editor's rules for changing lines of markdown: what Enter starts on the next line, ticking a box, indenting a
/// list item, and wrapping a selection in <c>**</c>. Pure, so the editor's behaviour is pinned by tests.
/// </summary>
public static partial class MdEdit
{
    /// <summary>
    /// What Enter at the end of <paramref name="line"/> starts the next line with: the same kind of item at the same
    /// depth (a task starts unticked, a number counts on), <c>&gt; </c> in a quote, else nothing.
    /// </summary>
    public static string Continuation(string line)
    {
        MdBlock b = MdBlocks.ParseLine(line);
        string indent = line[..(line.Length - line.TrimStart().Length)];
        return b.Kind switch
        {
            MdKind.Task => $"{indent}{NextMarker(b.Marker)} [ ] ",
            MdKind.Bullet => $"{indent}{b.Marker} ",
            MdKind.Numbered => $"{indent}{NextMarker(b.Marker)} ",
            MdKind.Quote => "> ",
            _ => "",
        };
    }

    /// <summary>A list item or quote line with nothing after its marker: Enter on it ends the list rather than adding
    /// another empty item.</summary>
    public static bool IsEmptyItem(string line)
    {
        MdBlock b = MdBlocks.ParseLine(line);
        return (b.IsListItem || b.Kind == MdKind.Quote) && b.Content.Trim().Length == 0;
    }

    /// <summary>Enter on an empty item: a nested one steps out a level; one at the margin stops being an item.</summary>
    public static string EndItem(string line)
    {
        MdBlock b = MdBlocks.ParseLine(line);
        return b.IsListItem && b.Indent > 0 ? Outdent(line) : "";
    }

    /// <summary>
    /// What typing turns a line into beyond its markdown: <c>[ ] </c> (or <c>[] </c>, <c>[x] </c>) at the start of a line
    /// or a bullet makes a box to tick, as in most editors. Null when the line stays as typed.
    /// </summary>
    public static string? InputRule(string line)
    {
        Match m = BoxShortcut().Match(line);
        if (!m.Success) return null;
        string tick = m.Groups[3].Value is "x" or "X" ? "x" : " ";
        string marker = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "-";
        string ruled = $"{m.Groups[1].Value}{marker} [{tick}] {line[m.Length..]}";
        return ruled == line ? null : ruled;
    }

    /// <summary>The markdown a line starts with: its indent and marker (<c>"  - [ ] "</c>, <c>"## "</c>), before its words.</summary>
    public static string Prefix(string line) => line[..MdBlocks.ParseLine(line).ContentStart];

    /// <summary>Ticks or unticks a task line (<c>[ ]</c> ⇄ <c>[x]</c>); any other line comes back as it was.</summary>
    public static string ToggleTask(string line)
    {
        Match m = TaskBox().Match(line);
        if (!m.Success) return line;
        int at = m.Groups[1].Index;
        char now = line[at] is 'x' or 'X' ? ' ' : 'x';
        return line[..at] + now + line[(at + 1)..];
    }

    /// <summary>
    /// Where Ctrl+Backspace (or Ctrl+Left) from <paramref name="at"/> stops: back over any spaces, then over one token, a
    /// run of word characters or a run of punctuation (so "foo.bar|" loses "bar", then ".", then "foo").
    /// </summary>
    public static int TokenLeft(string text, int at)
    {
        int i = Math.Clamp(at, 0, text.Length);
        while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
        if (i == 0) return 0;
        int kind = Kind(text[i - 1]);
        while (i > 0 && Kind(text[i - 1]) == kind) i--;
        return i;
    }

    /// <summary>Where Ctrl+Delete (or Ctrl+Right) from <paramref name="at"/> stops: over one token, then any spaces.</summary>
    public static int TokenRight(string text, int at)
    {
        int i = Math.Clamp(at, 0, text.Length);
        if (i < text.Length && !char.IsWhiteSpace(text[i]))
        {
            int kind = Kind(text[i]);
            while (i < text.Length && Kind(text[i]) == kind) i++;
        }
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        return i;
    }

    // 0 space, 1 word character, 2 anything else (punctuation, symbols).
    private static int Kind(char c) => char.IsWhiteSpace(c) ? 0 : char.IsLetterOrDigit(c) || c == '_' ? 1 : 2;

    /// <summary>Two more columns in front of a list item (nesting it under the one above).</summary>
    public static string Indent(string line) => "  " + line;

    /// <summary>Up to two columns (or a tab) less in front.</summary>
    public static string Outdent(string line)
    {
        if (line.StartsWith('\t')) return line[1..];
        int n = 0;
        while (n < 2 && n < line.Length && line[n] == ' ') n++;
        return line[n..];
    }

    /// <summary>
    /// Wraps the selection (<paramref name="start"/>, <paramref name="length"/>) in <paramref name="marker"/>
    /// (<c>**</c> bold, <c>*</c> italic, <c>~~</c> struck, <c>`</c> code), or unwraps it when it's already wrapped. With
    /// nothing selected it puts a pair of markers at the caret, the caret between them. Returns the new line and the
    /// selection to show.
    /// </summary>
    public static (string Line, int Start, int Length) ToggleWrap(string line, int start, int length, string marker)
    {
        start = Math.Clamp(start, 0, line.Length);
        length = Math.Clamp(length, 0, line.Length - start);
        int m = marker.Length;
        // Already wrapped, inside or out: take the markers away.
        if (length >= 2 * m && line.Substring(start, m) == marker && line.Substring(start + length - m, m) == marker
            && !(marker == "*" && (line.Substring(start, length).StartsWith("**", StringComparison.Ordinal) && !line.Substring(start, length).StartsWith("***", StringComparison.Ordinal))))
            return (line[..start] + line.Substring(start + m, length - 2 * m) + line[(start + length)..], start, length - 2 * m);
        if (start >= m && start + length + m <= line.Length && line.Substring(start - m, m) == marker && line.Substring(start + length, m) == marker)
            return (line[..(start - m)] + line.Substring(start, length) + line[(start + length + m)..], start - m, length);
        return (line[..start] + marker + line.Substring(start, length) + marker + line[(start + length)..], start + m, length);
    }

    /// <summary>
    /// Pasting <paramref name="url"/> over selected words links them (<c>[words](url)</c>): what a pasted link means
    /// in most editors. Null when the paste isn't a single link or nothing is selected.
    /// </summary>
    public static string? LinkSelection(string selected, string pasted)
    {
        string p = pasted.Trim();
        if (selected.Length == 0 || selected.Contains('\n') || p.Contains('\n') || p.Contains(' ') && !LinkTargets.LooksLikePath(p)) return null;
        if (LinkTargets.Resolve(p).Kind == LinkKind.None) return null;
        string target = p.Contains(' ') || p.Contains(')') || p.Contains('(') ? $"<{p}>" : p;
        return $"[{selected.Replace("[", "\\[").Replace("]", "\\]")}]({target})";
    }

    private static string NextMarker(string marker)
    {
        if (marker.Length > 1 && char.IsAsciiDigit(marker[0])
            && long.TryParse(marker[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out long n))
            return (n + 1).ToString(CultureInfo.InvariantCulture) + marker[^1];
        return marker;
    }

    // "[ ] ", "[] " or "[x] " at the start of a line, or of a bullet's words (but not "[ ]" already a task's box).
    [GeneratedRegex(@"^([ \t]*)([-*+][ \t]+)?\[( |x|X)?\][ \t]")]
    private static partial Regex BoxShortcut();

    [GeneratedRegex(@"^[ \t]*(?:[-*+]|\d{1,9}[.)])[ \t]+\[([ xX])\]")]
    private static partial Regex TaskBox();
}

/// <summary>
/// The checklist in a task's notes: its <c>- [ ]</c> lines (not those inside a code block). The list and the board show
/// how far along it is, and the Activity says which item was ticked. Pure.
/// </summary>
public static class MdChecklist
{
    /// <summary>Each box: its line in the note, ticked or not, and its words (markup gone).</summary>
    public static IEnumerable<(int Line, bool Checked, string Text)> Items(string? text) =>
        MdBlocks.Split(text).Where(b => b.Kind == MdKind.Task).Select(b => (b.FirstLine, b.Checked, MdInline.Plain(b.Content).Trim()));

    /// <summary>How many boxes are ticked, out of how many.</summary>
    public static (int Done, int Total) Count(string? text)
    {
        int done = 0, total = 0;
        foreach ((_, bool ticked, _) in Items(text))
        {
            total++;
            if (ticked) done++;
        }
        return (done, total);
    }

    /// <summary>
    /// When the only change from <paramref name="before"/> to <paramref name="after"/> is boxes ticked or unticked, which
    /// ones (their words, and whether each is now ticked). Null when anything else changed too, or nothing did.
    /// </summary>
    public static List<(string Text, bool Checked)>? Toggles(string? before, string? after)
    {
        List<string> a = MdBlocks.Lines(before), b = MdBlocks.Lines(after);
        if (a.Count != b.Count) return null;
        var toggled = new List<(string, bool)>();
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] == b[i]) continue;
            if (MdEdit.ToggleTask(a[i]) != b[i]) return null;
            MdBlock now = MdBlocks.ParseLine(b[i]);
            toggled.Add((MdInline.Plain(now.Content).Trim(), now.Checked));
        }
        return toggled.Count > 0 ? toggled : null;
    }
}
