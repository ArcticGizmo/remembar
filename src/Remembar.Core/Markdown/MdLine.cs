using System.Text;

namespace Remembar.Markdown;

/// <summary>One character as it reads: the character, its look, and where it links to.</summary>
public readonly record struct MdChar(char C, MdStyle Style, string? Target);

/// <summary>A link in a line: its words (from <see cref="TextStart"/> to <see cref="TextEnd"/> in the words as they
/// read), where it goes, and where it's written in the markdown.</summary>
public sealed record MdLink(int TextStart, int TextEnd, string Text, string Target, MdLinkSource Source);

/// <summary>
/// The words of one line as they're edited in place: the markdown (<see cref="Source"/>), what it reads as
/// (<see cref="Text"/>, the markup hidden), and the sums between the two, so a caret in the words lands at the right
/// place in the markdown. Typed text goes into the markdown as typed, so typing <c>**bold**</c> turns bold as the closing
/// <c>**</c> goes in. Pure.
/// </summary>
public sealed class MdLine
{
    private readonly int[] _at;

    public MdLine(string? source)
    {
        Source = source ?? "";
        Runs = MdInline.Parse(Source);
        _at = new int[Runs.Count];
        var text = new StringBuilder();
        for (int i = 0; i < Runs.Count; i++)
        {
            _at[i] = text.Length;
            text.Append(Runs[i].Text);
        }
        Text = text.ToString();
    }

    /// <summary>The markdown.</summary>
    public string Source { get; }

    /// <summary>The stretches as they read, in order.</summary>
    public IReadOnlyList<MdRun> Runs { get; }

    /// <summary>What it reads as, the markup gone.</summary>
    public string Text { get; }

    /// <summary>Where run <paramref name="i"/> starts in <see cref="Text"/>.</summary>
    public int RunStart(int i) => _at[i];

    /// <summary>
    /// Where text typed at <paramref name="position"/> (in <see cref="Text"/>) goes in the markdown. Between two runs it
    /// joins the one after (typing at the start of a bold word is bold, at its end isn't); at the very end it goes after
    /// any closing markup.
    /// </summary>
    public int ToSource(int position)
    {
        if (position >= Text.Length) return Source.Length;
        for (int i = 0; i < Runs.Count; i++)
            if (_at[i] == position && Runs[i].Text.Length > 0) return Runs[i].Start;
        for (int i = 0; i < Runs.Count; i++)
            if (_at[i] < position && position <= _at[i] + Runs[i].Text.Length) return Runs[i].Start + (position - _at[i]);
        return Source.Length;
    }

    /// <summary>Where <paramref name="source"/> (a place in the markdown) shows in <see cref="Text"/>: inside hidden markup,
    /// at the edge of the words beside it.</summary>
    public int ToDisplay(int source)
    {
        for (int i = 0; i < Runs.Count; i++)
        {
            MdRun r = Runs[i];
            if (source < r.Start) return _at[i];
            if (source <= r.Start + r.Text.Length) return _at[i] + (source - r.Start);
        }
        return Text.Length;
    }

    /// <summary>Each character as it reads. A bare web address or path is plain text here: it links itself again
    /// when read back.</summary>
    public List<MdChar> Chars()
    {
        var chars = new List<MdChar>(Text.Length);
        foreach (MdRun r in Runs)
        {
            bool auto = r.Target is not null && r.Target == r.Text && !r.Text.Any(char.IsWhiteSpace);
            MdStyle style = auto ? r.Style & ~MdStyle.Link : r.Style;
            foreach (char c in r.Text) chars.Add(new MdChar(c, style, auto ? null : r.Target));
        }
        return chars;
    }

    /// <summary>Types <paramref name="text"/> at <paramref name="position"/>: the new markdown, and where the caret goes in
    /// it (in the markdown).</summary>
    public (string Source, int SourceCaret) Insert(int position, string text)
    {
        int at = ToSource(position);
        return (Source.Insert(at, text), at + text.Length);
    }

    /// <summary>
    /// Deletes the words from <paramref name="start"/> to <paramref name="end"/> (in <see cref="Text"/>). Inside one stretch
    /// it's cut straight from the markdown; across stretches, or a whole stretch, the line is written out again from what
    /// remains, so no empty or broken markup is left behind.
    /// </summary>
    public string Delete(int start, int end)
    {
        if (end <= start) return Source;
        for (int i = 0; i < Runs.Count; i++)
        {
            MdRun r = Runs[i];
            if (start >= _at[i] && end <= _at[i] + r.Text.Length && end - start < r.Text.Length)
                return Source.Remove(r.Start + (start - _at[i]), end - start);
        }
        List<MdChar> chars = Chars();
        chars.RemoveRange(start, Math.Min(end, chars.Count) - start);
        return MdWriter.Write(chars);
    }

    /// <summary>
    /// Splits the line at <paramref name="position"/> (Enter): the markdown before and after. In plain words it's a cut
    /// in the markdown; inside a bold word, each half keeps its own markers.
    /// </summary>
    public (string Before, string After) SplitAt(int position)
    {
        if (position <= 0) return ("", Source);
        if (position >= Text.Length) return (Source, "");
        for (int i = 0; i < Runs.Count; i++)
        {
            MdRun r = Runs[i];
            if (_at[i] < position && position < _at[i] + r.Text.Length && r.Style == MdStyle.None && r.Target is null)
            {
                int at = r.Start + (position - _at[i]);
                return (Source[..at], Source[at..]);
            }
        }
        List<MdChar> chars = Chars();
        return (MdWriter.Write(chars.GetRange(0, position)), MdWriter.Write(chars.GetRange(position, chars.Count - position)));
    }

    /// <summary>Makes the words from <paramref name="start"/> to <paramref name="end"/> bold (or italic, struck, code), or
    /// takes it off when they all have it already (Ctrl+B, Ctrl+I). The new markdown.</summary>
    public string ToggleStyle(int start, int end, MdStyle style)
    {
        List<MdChar> chars = Chars();
        start = Math.Clamp(start, 0, chars.Count);
        end = Math.Clamp(end, start, chars.Count);
        if (end == start) return Source;
        bool off = chars.Skip(start).Take(end - start).All(c => c.Style.HasFlag(style));
        for (int i = start; i < end; i++)
            chars[i] = chars[i] with { Style = off ? chars[i].Style & ~style : chars[i].Style | style };
        return MdWriter.Write(chars);
    }

    /// <summary>The word around <paramref name="position"/>: where it starts and ends in <see cref="Text"/>.</summary>
    public (int Start, int End) WordAt(int position)
    {
        int s = Math.Clamp(position, 0, Text.Length), e = s;
        while (s > 0 && !char.IsWhiteSpace(Text[s - 1])) s--;
        while (e < Text.Length && !char.IsWhiteSpace(Text[e])) e++;
        return (s, e);
    }

    /// <summary>The link whose words include the character at <paramref name="position"/> (in <see cref="Text"/>), or null.
    /// A link with bold or code in its words is still one link.</summary>
    public MdLink? LinkAt(int position)
    {
        for (int i = 0; i < Runs.Count; i++)
        {
            MdRun r = Runs[i];
            if (r.Link is not { } link || r.Target is null || position < _at[i] || position >= _at[i] + r.Text.Length) continue;
            int first = i, last = i;
            while (first > 0 && Runs[first - 1].Link == link) first--;
            while (last + 1 < Runs.Count && Runs[last + 1].Link == link) last++;
            int start = _at[first], end = _at[last] + Runs[last].Text.Length;
            return new MdLink(start, end, Text[start..end], r.Target, link);
        }
        return null;
    }

    /// <summary>
    /// Changes the link at <paramref name="position"/> to read <paramref name="text"/> and go to <paramref name="target"/>,
    /// rewriting only the link: the new markdown, and where its end is in it (for the caret). Words left as they were keep
    /// their markup (<c>[**bold** docs](x)</c> stays bold); words that showed the address follow a new one. Empty words
    /// show the address. A bare address or <c>&lt;address&gt;</c> stays that way while its words are the address, and
    /// becomes <c>[words](address)</c> once they aren't. An empty target takes the link off, leaving the words (a bare
    /// address left behind is still a link: it's an address).
    /// </summary>
    public (string Source, int SourceCaret) EditLink(int position, string text, string target)
    {
        if (LinkAt(position) is not { } link) return (Source, ToSource(position));
        MdLinkSource at = link.Source;
        string words = OneLine(text).Trim();
        string to = OneLine(target).Trim();
        bool same = words.Length == 0 || words == link.Text;
        string label = Source[at.LabelStart..at.LabelEnd];
        string written;
        if (to.Length == 0)
            written = same && at.Form == MdLinkForm.Markdown && label.Length > 0 ? label : MdWriter.Escape(same ? link.Text : words);
        else
        {
            // Words that showed the address follow it to the new one.
            bool follows = same && link.Text == link.Target;
            if (words.Length == 0 || follows) words = to;
            if (words == to && at.Form != MdLinkForm.Markdown && Reads(at.Form == MdLinkForm.Bare ? to : $"<{to}>", to) is { } plain)
                written = plain;
            else
            {
                string bang = at.Form == MdLinkForm.Markdown && Source[at.Start] == '!' ? "!" : "";
                string shown = words == link.Text && !follows && at.Form == MdLinkForm.Markdown && label.Length > 0 ? label : MdWriter.Escape(words);
                written = $"{bang}[{shown}]({MdWriter.Destination(to)})";
            }
        }
        return (Source[..at.Start] + written + Source[at.End..], at.Start + written.Length);
    }

    private static string OneLine(string? s) => (s ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');

    // The markdown, when it reads back as one link to the target and nothing else.
    private static string? Reads(string markdown, string target)
    {
        List<MdRun> runs = MdInline.Parse(markdown);
        return runs is [{ Link: { } l } run] && run.Target == target && l.Start == 0 && l.End == markdown.Length ? markdown : null;
    }

    /// <summary>The markdown behind the words from <paramref name="start"/> to <paramref name="end"/>, markup and all (to
    /// copy): a selection that takes a whole bold word takes its <c>**</c> with it.</summary>
    public string SourceOf(int start, int end)
    {
        if (end <= start) return "";
        int s = start <= 0 ? 0 : OuterStart(start);
        int e = end >= Text.Length ? Source.Length : OuterEnd(end);
        return Source[s..Math.Max(s, e)];
    }

    private int OuterStart(int position)
    {
        for (int i = 0; i < Runs.Count; i++)
        {
            if (_at[i] == position) return i == 0 ? 0 : Runs[i - 1].Start + Runs[i - 1].Text.Length;
            if (_at[i] < position && position < _at[i] + Runs[i].Text.Length) return Runs[i].Start + (position - _at[i]);
        }
        return Source.Length;
    }

    private int OuterEnd(int position)
    {
        for (int i = 0; i < Runs.Count; i++)
        {
            int end = _at[i] + Runs[i].Text.Length;
            if (end == position) return i + 1 < Runs.Count ? Runs[i + 1].Start : Source.Length;
            if (_at[i] < position && position < end) return Runs[i].Start + (position - _at[i]);
        }
        return Source.Length;
    }
}

/// <summary>
/// Writes characters with their looks back out as markdown: emphasis nested strike, bold, italic; code in backticks;
/// links as <c>[words](target)</c>. Whatever it writes is read back to check it says the same thing, falling back to
/// <c>_</c> markers and escapes where <c>*</c> would run together. Pure.
/// </summary>
public static class MdWriter
{
    private static readonly MdStyle[] Order = [MdStyle.Strike, MdStyle.Bold, MdStyle.Italic];

    public static string Write(IReadOnlyList<MdChar> chars)
    {
        string? first = null;
        foreach (bool escape in (bool[])[false, true])
        {
            foreach ((bool italic_, bool bold_) in ((bool, bool)[])[(false, false), (true, false), (true, true)])
            {
                string written = Write(chars, escape, italic_, bold_);
                first ??= written;
                if (new MdLine(written).Chars().SequenceEqual(Normalise(chars))) return written;
            }
        }
        return first ?? "";
    }

    // A link whose words are its target, without spaces, reads back as a bare link: the same as plain text here.
    private static IEnumerable<MdChar> Normalise(IReadOnlyList<MdChar> chars)
    {
        var result = new List<MdChar>(chars.Count);
        int i = 0;
        while (i < chars.Count)
        {
            int j = i;
            while (j < chars.Count && chars[j].Target == chars[i].Target && chars[j].Style == chars[i].Style) j++;
            string text = new(chars.Skip(i).Take(j - i).Select(c => c.C).ToArray());
            bool auto = chars[i].Target is { } t && t == text && !text.Any(char.IsWhiteSpace);
            for (int k = i; k < j; k++)
                result.Add(auto ? chars[k] with { Style = chars[k].Style & ~MdStyle.Link, Target = null } : chars[k]);
            i = j;
        }
        return result;
    }

    private static string Write(IReadOnlyList<MdChar> chars, bool escape, bool underscoreItalic, bool underscoreBold)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < chars.Count)
        {
            string? target = chars[i].Target;
            int j = i;
            while (j < chars.Count && chars[j].Target == target) j++;
            List<MdChar> group = chars.Skip(i).Take(j - i).Select(c => c with { Style = c.Style & ~MdStyle.Link }).ToList();
            string inner = Styled(group, Order, escape, underscoreItalic, underscoreBold);
            sb.Append(target is null ? inner : $"[{inner}]({Destination(target)})");
            i = j;
        }
        return sb.ToString();
    }

    private static string Styled(List<MdChar> chars, ReadOnlySpan<MdStyle> flags, bool escape, bool ui, bool ub)
    {
        if (chars.Count == 0) return "";
        if (flags.IsEmpty) return Leaf(chars, escape);
        MdStyle flag = flags[0];
        ReadOnlySpan<MdStyle> rest = flags[1..];
        string marker = flag switch { MdStyle.Strike => "~~", MdStyle.Bold => ub ? "__" : "**", _ => ui ? "_" : "*" };
        var sb = new StringBuilder();
        int i = 0;
        while (i < chars.Count)
        {
            bool on = chars[i].Style.HasFlag(flag);
            int j = i;
            while (j < chars.Count && chars[j].Style.HasFlag(flag) == on) j++;
            List<MdChar> part = chars.GetRange(i, j - i);
            if (!on) sb.Append(Styled(part, rest, escape, ui, ub));
            else
            {
                // Spaces at either end go outside the markers: "** bold**" isn't bold.
                int lead = 0, trail = 0;
                while (lead < part.Count && char.IsWhiteSpace(part[lead].C)) lead++;
                while (trail < part.Count - lead && char.IsWhiteSpace(part[part.Count - 1 - trail].C)) trail++;
                List<MdChar> core = part.GetRange(lead, part.Count - lead - trail);
                sb.Append(Leaf(part.GetRange(0, lead), escape));
                if (core.Count > 0) sb.Append(marker).Append(Styled(core.Select(c => c with { Style = c.Style & ~flag }).ToList(), rest, escape, ui, ub)).Append(marker);
                sb.Append(Leaf(part.GetRange(part.Count - trail, trail), escape));
            }
            i = j;
        }
        return sb.ToString();
    }

    // Plain text and code spans.
    private static string Leaf(List<MdChar> chars, bool escape)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < chars.Count)
        {
            bool code = chars[i].Style.HasFlag(MdStyle.Code);
            int j = i;
            while (j < chars.Count && chars[j].Style.HasFlag(MdStyle.Code) == code) j++;
            string text = new(chars.Skip(i).Take(j - i).Select(c => c.C).ToArray());
            sb.Append(code ? CodeSpan(text) : escape ? Escape(text) : text);
            i = j;
        }
        return sb.ToString();
    }

    private static string CodeSpan(string text)
    {
        int longest = 0, run = 0;
        foreach (char c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        string fence = new('`', longest + 1);
        string pad = text.StartsWith('`') || text.EndsWith('`') ? " " : "";
        return fence + pad + text + pad + fence;
    }

    internal static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool escapable = c is '*' or '_' or '`' or '~' or '[' or ']' or '<'
                             || (c == '\\' && i + 1 < text.Length && text[i + 1] < 128 && (char.IsPunctuation(text[i + 1]) || char.IsSymbol(text[i + 1])));
            if (escapable) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    internal static string Destination(string target) =>
        target.Any(c => c is ' ' or '(' or ')' or '<' or '>') ? $"<{target}>" : target;
}
