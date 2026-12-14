using System.Text.RegularExpressions;

namespace Remembar.Markdown;

/// <summary>What a block of a note is.</summary>
public enum MdKind
{
    /// <summary>An empty line: a gap between paragraphs.</summary>
    Blank,
    Paragraph,
    /// <summary><c># Title</c> to <c>###### Title</c>.</summary>
    Heading,
    /// <summary><c>- item</c>, <c>* item</c> or <c>+ item</c>.</summary>
    Bullet,
    /// <summary><c>1. item</c> or <c>1) item</c>.</summary>
    Numbered,
    /// <summary><c>- [ ] item</c> or <c>- [x] item</c>: a box to tick.</summary>
    Task,
    /// <summary><c>&gt; quoted</c>.</summary>
    Quote,
    /// <summary><c>---</c>, <c>***</c> or <c>___</c>: a line across.</summary>
    Rule,
    /// <summary>A fenced code block, from its opening <c>```</c> to its closing one (or the end of the note).</summary>
    Code,
    /// <summary>A pipe table: a header row, a <c>|---|</c> row, then its rows.</summary>
    Table,
}

/// <summary>
/// One block of a note. Most are one line; a fenced code block and a table span several. The note is the text: a
/// block only says how to show its lines, so splitting and joining a note never changes a character of it.
/// </summary>
public sealed record MdBlock
{
    public MdKind Kind { get; init; }

    /// <summary>The index of its first line in the note.</summary>
    public int FirstLine { get; init; }

    public int LineCount { get; init; } = 1;

    /// <summary>Columns of leading whitespace (a tab counts four): how deep a list item is nested.</summary>
    public int Indent { get; init; }

    /// <summary>A heading's level, 1 to 6.</summary>
    public int Level { get; init; }

    /// <summary>A list item's marker as written: <c>-</c>, <c>*</c>, <c>+</c>, <c>3.</c> or <c>3)</c>.</summary>
    public string Marker { get; init; } = "";

    /// <summary>A task's box is ticked.</summary>
    public bool Checked { get; init; }

    /// <summary>For a one-line block, its text after any marker: what's shown.</summary>
    public string Content { get; init; } = "";

    /// <summary>Where <see cref="Content"/> starts in the line.</summary>
    public int ContentStart { get; init; }

    /// <summary>A code block's language (the first word after its opening fence), or empty.</summary>
    public string Language { get; init; } = "";

    /// <summary>How deep a list item is nested: 0 at the margin, one more for every two columns in.</summary>
    public int Depth => Math.Min(Indent / 2, 8);

    /// <summary>The line after its last.</summary>
    public int EndLine => FirstLine + LineCount;

    /// <summary>A bulleted, numbered or task list item.</summary>
    public bool IsListItem => Kind is MdKind.Bullet or MdKind.Numbered or MdKind.Task;

    /// <summary>Spans several lines and is edited as a whole (code, tables).</summary>
    public bool IsMultiLine => Kind is MdKind.Code or MdKind.Table;
}

/// <summary>
/// Splits a note into blocks, line by line, as the editor shows it. Every line is a block of its own (a line break is a
/// line break, as in a chat), except that a fenced code block and a pipe table each make one. Pure.
/// </summary>
public static partial class MdBlocks
{
    /// <summary>The note's lines. A note is stored with <c>\n</c> between lines; a stray <c>\r</c> is dropped.</summary>
    public static List<string> Lines(string? text) =>
        (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).ToList();

    /// <summary>The note from its lines.</summary>
    public static string Join(IEnumerable<string> lines) => string.Join("\n", lines);

    public static List<MdBlock> Split(string? text) => Split(Lines(text));

    public static List<MdBlock> Split(IReadOnlyList<string> lines)
    {
        var blocks = new List<MdBlock>();
        int i = 0;
        while (i < lines.Count)
        {
            string line = lines[i];
            if (FenceOpen().Match(line) is { Success: true } open)
            {
                string fence = open.Groups[2].Value;
                if (fence[0] != '`' || !open.Groups[3].Value.Contains('`'))
                {
                    int end = i + 1;
                    while (end < lines.Count && !Closes(lines[end], fence)) end++;
                    int count = Math.Min(end + 1, lines.Count) - i;
                    string info = open.Groups[3].Value.Trim();
                    blocks.Add(new MdBlock
                    {
                        Kind = MdKind.Code,
                        FirstLine = i,
                        LineCount = count,
                        Language = info.Split(' ', 2)[0],
                    });
                    i += count;
                    continue;
                }
            }
            if (IsTableRow(line) && i + 1 < lines.Count && TableDelimiter().IsMatch(lines[i + 1]))
            {
                int end = i + 2;
                while (end < lines.Count && IsTableRow(lines[end])) end++;
                blocks.Add(new MdBlock { Kind = MdKind.Table, FirstLine = i, LineCount = end - i });
                i = end;
                continue;
            }
            blocks.Add(ParseLine(line) with { FirstLine = i });
            i++;
        }
        if (blocks.Count == 0) blocks.Add(new MdBlock { Kind = MdKind.Blank });
        return blocks;
    }

    /// <summary>What one line is, taken on its own (no fences or tables: those need the lines around it).</summary>
    public static MdBlock ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return new MdBlock { Kind = MdKind.Blank, ContentStart = line.Length };

        if (Heading().Match(line) is { Success: true } h)
        {
            Group text = h.Groups[2];
            return new MdBlock
            {
                Kind = MdKind.Heading,
                Level = h.Groups[1].Length,
                Content = text.Success ? text.Value : "",
                ContentStart = text.Success ? text.Index : line.Length,
            };
        }
        if (Rule().IsMatch(line)) return new MdBlock { Kind = MdKind.Rule, ContentStart = line.Length };

        if (TaskItem().Match(line) is { Success: true } t)
        {
            Group text = t.Groups[4];
            return new MdBlock
            {
                Kind = MdKind.Task,
                Indent = Columns(t.Groups[1].Value),
                Marker = t.Groups[2].Value,
                Checked = t.Groups[3].Value is "x" or "X",
                Content = text.Success ? text.Value : "",
                ContentStart = text.Success ? text.Index : line.Length,
            };
        }
        if (BulletItem().Match(line) is { Success: true } b)
        {
            Group text = b.Groups[3];
            return new MdBlock
            {
                Kind = MdKind.Bullet,
                Indent = Columns(b.Groups[1].Value),
                Marker = b.Groups[2].Value,
                Content = text.Success ? text.Value : "",
                ContentStart = text.Success ? text.Index : line.Length,
            };
        }
        if (NumberedItem().Match(line) is { Success: true } n)
        {
            Group text = n.Groups[3];
            return new MdBlock
            {
                Kind = MdKind.Numbered,
                Indent = Columns(n.Groups[1].Value),
                Marker = n.Groups[2].Value,
                Content = text.Success ? text.Value : "",
                ContentStart = text.Success ? text.Index : line.Length,
            };
        }
        if (QuoteLine().Match(line) is { Success: true } q)
            return new MdBlock { Kind = MdKind.Quote, Content = q.Groups[1].Value, ContentStart = q.Groups[1].Index };

        int lead = line.Length - line.TrimStart().Length;
        return new MdBlock { Kind = MdKind.Paragraph, Content = line[lead..], ContentStart = lead, Indent = Columns(line[..lead]) };
    }

    /// <summary>A table row's cells, without the outer pipes, trimmed. An escaped pipe (<c>\|</c>) stays in its cell.</summary>
    public static List<string> Cells(string row)
    {
        string s = row.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|') && !s.EndsWith("\\|", StringComparison.Ordinal)) s = s[..^1];
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] == '|') { cell.Append('|'); i++; continue; }
            if (s[i] == '|') { cells.Add(cell.ToString().Trim()); cell.Clear(); continue; }
            cell.Append(s[i]);
        }
        cells.Add(cell.ToString().Trim());
        return cells;
    }

    /// <summary>How each column of a table lines up, from its <c>|:--|:-:|--:|</c> row.</summary>
    public static List<MdAlign> Alignments(string delimiterRow) =>
        Cells(delimiterRow).Select(c => (c.StartsWith(':'), c.EndsWith(':')) switch
        {
            (true, true) => MdAlign.Center,
            (false, true) => MdAlign.Right,
            _ => MdAlign.Left,
        }).ToList();

    /// <summary>The lines inside a code block, between its fences (a block whose fence never closes runs to its end).</summary>
    public static (int First, int Count) CodeLines(IReadOnlyList<string> lines, MdBlock b)
    {
        if (b.Kind != MdKind.Code) return (b.FirstLine, b.LineCount);
        string fence = FenceOpen().Match(lines[b.FirstLine]).Groups[2].Value;
        bool closed = b.LineCount >= 2 && Closes(lines[b.EndLine - 1], fence);
        return (b.FirstLine + 1, b.LineCount - (closed ? 2 : 1));
    }

    /// <summary>
    /// When <paramref name="line"/> opens a code fence that nothing below closes, the fence that would close it
    /// (<c>```</c>): Enter after typing a fence adds it, so the rest of the note doesn't turn into code. Else null.
    /// </summary>
    public static string? MissingClose(IReadOnlyList<string> lines, int line)
    {
        MdBlock? b = Split(lines).FirstOrDefault(x => x.FirstLine == line && x.Kind == MdKind.Code);
        if (b is null) return null;
        (int first, int count) = CodeLines(lines, b);
        return first + count < b.EndLine ? null : FenceOpen().Match(lines[line]).Groups[2].Value;
    }

    private static bool IsTableRow(string line) => line.TrimStart().StartsWith('|');

    private static bool Closes(string line, string fence)
    {
        string t = line.TrimEnd();
        int lead = t.Length - t.TrimStart().Length;
        if (lead > 3) return false;
        t = t.TrimStart();
        return t.Length >= fence.Length && t.All(c => c == fence[0]);
    }

    private static int Columns(string whitespace) => whitespace.Sum(c => c == '\t' ? 4 : 1);

    [GeneratedRegex(@"^( {0,3})(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^ {0,3}\|?(\s*:?-+:?\s*\|)+(\s*:?-+:?\s*)?\|?\s*$|^ {0,3}\|\s*:?-+:?\s*\|?\s*$")]
    private static partial Regex TableDelimiter();

    // A marker needs a space after it ("#" or "-" alone is just text), so a line only turns into a heading or a list as
    // the space after "###" or "-" is typed.
    [GeneratedRegex(@"^ {0,3}(#{1,6})[ \t]+(.*?)[ \t]*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^ {0,3}(?:(?:-[ \t]*){3,}|(?:\*[ \t]*){3,}|(?:_[ \t]*){3,})$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^([ \t]*)([-*+]|\d{1,9}[.)])[ \t]+\[([ xX])\](?:[ \t]+(.*)|[ \t]*$)")]
    private static partial Regex TaskItem();

    [GeneratedRegex(@"^([ \t]*)([-*+])[ \t]+(.*)$")]
    private static partial Regex BulletItem();

    [GeneratedRegex(@"^([ \t]*)(\d{1,9}[.)])[ \t]+(.*)$")]
    private static partial Regex NumberedItem();

    [GeneratedRegex(@"^ {0,3}>[ \t]+(.*)$")]
    private static partial Regex QuoteLine();
}

/// <summary>How a table column lines up.</summary>
public enum MdAlign { Left, Center, Right }
