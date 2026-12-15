using System.Text;

namespace Remembar.Markdown;

/// <summary>How a stretch of text is shown.</summary>
[Flags]
public enum MdStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    Code = 8,
    Link = 16,
}

/// <summary>
/// A stretch of a line as shown: its text, its look, where a link goes, and where the text sits in the line's markdown
/// (<see cref="Text"/> is always <c>source.Substring(Start, Text.Length)</c>, so a click on it maps back to the source).
/// </summary>
public sealed record MdRun(string Text, MdStyle Style, string? Target, int Start)
{
    /// <summary>The whole link this stretch is part of, as written in the markdown; null when it isn't one.</summary>
    public MdLinkSource? Link { get; init; }
}

/// <summary>How a link is written: <c>[words](target)</c>, <c>&lt;target&gt;</c>, or a bare address or path.</summary>
public enum MdLinkForm
{
    Markdown,
    Angle,
    Bare,
}

/// <summary>
/// Where a whole link sits in a line's markdown: from <see cref="Start"/> to <see cref="End"/> (the brackets, the target
/// and all), its words between <see cref="LabelStart"/> and <see cref="LabelEnd"/> (an empty label for <c>[](x)</c>).
/// </summary>
public sealed record MdLinkSource(int Start, int End, int LabelStart, int LabelEnd, MdLinkForm Form);

/// <summary>
/// The inline markdown of one line: <c>**bold**</c>, <c>*italic*</c>, <c>~~struck~~</c>, <c>`code`</c>,
/// <c>[text](target)</c>, <c>&lt;https://…&gt;</c>, and bare web addresses and Windows paths, which become links too.
/// A target may be a path with spaces (<c>[spec](C:\My Docs\spec.pdf)</c> or <c>&lt;C:\My Docs\spec.pdf&gt;</c>).
/// Lenient: what doesn't close is shown as typed. Pure.
/// </summary>
public static class MdInline
{
    public static List<MdRun> Parse(string? text)
    {
        var runs = new List<MdRun>();
        string s = text ?? "";
        new Parser(s, runs).Run(0, s.Length, MdStyle.None, null);
        return runs;
    }

    /// <summary>The text as it reads, with the markup gone ("**Buy** milk" is "Buy milk").</summary>
    public static string Plain(string? text) => string.Concat(Parse(text).Select(r => r.Text));

    private sealed class Parser(string s, List<MdRun> runs)
    {
        private readonly StringBuilder _text = new();
        private int _textStart;
        private MdStyle _style;
        private string? _target;
        private MdLinkSource? _link;

        public void Run(int from, int to, MdStyle style, string? target, MdLinkSource? link = null)
        {
            Flush();
            (MdStyle outerStyle, string? outerTarget, MdLinkSource? outerLink) = (_style, _target, _link);
            (_style, _target, _link) = (style, target, link ?? (target is null ? null : _link));
            int i = from;
            while (i < to)
            {
                char c = s[i];
                // A path first: "\\server\share" starts with what would otherwise be an escape.
                if (target is null && (style & MdStyle.Code) == 0 && AtWordStart(i) && Bare(i, to) is { } afterBare) { i = afterBare; continue; }
                if (c == '\\' && i + 1 < to && IsEscapable(s[i + 1]))
                {
                    Flush();
                    Emit(s[i + 1].ToString(), i + 1);
                    i += 2;
                    continue;
                }
                if (c == '`' && CodeSpan(i, to) is { } next) { i = next; continue; }
                if ((c == '[' || (c == '!' && i + 1 < to && s[i + 1] == '[')) && target is null && Link(i, to) is { } afterLink) { i = afterLink; continue; }
                if (c == '<' && target is null && AutoLink(i, to) is { } afterAuto) { i = afterAuto; continue; }
                if (c is '*' or '_' or '~' && Emphasis(i, to) is { } afterEm) { i = afterEm; continue; }
                Append(c, i);
                i++;
            }
            Flush();
            (_style, _target, _link) = (outerStyle, outerTarget, outerLink);
        }

        private void Append(char c, int at)
        {
            if (_text.Length == 0) _textStart = at;
            _text.Append(c);
        }

        private void Flush()
        {
            if (_text.Length == 0) return;
            runs.Add(new MdRun(_text.ToString(), _style, _target, _textStart) { Link = _link });
            _text.Clear();
        }

        private void Emit(string text, int at, MdStyle extra = MdStyle.None, string? target = null, MdLinkSource? link = null)
        {
            Flush();
            if (text.Length > 0) runs.Add(new MdRun(text, _style | extra, target ?? _target, at) { Link = link ?? _link });
        }

        // `code`, ``co`de``: the same number of backticks closes it. Returns where it ends, or null when it doesn't close.
        private int? CodeSpan(int i, int to)
        {
            int n = RunLength(i, to, '`');
            int j = i + n;
            while (j < to)
            {
                if (s[j] != '`') { j++; continue; }
                int m = RunLength(j, to, '`');
                if (m == n)
                {
                    int start = i + n, end = j;
                    // One space either side is padding, so `` `x` `` can hold a backtick.
                    if (end - start >= 2 && s[start] == ' ' && s[end - 1] == ' ' && s[start..end].Trim().Length > 0) { start++; end--; }
                    Emit(s[start..end], start, MdStyle.Code);
                    return j + m;
                }
                j += m;
            }
            // No closer: the backticks are just text.
            for (int k = 0; k < n; k++) Append('`', i + k);
            return i + n;
        }

        // [text](target) and ![alt](target). The target may be <in angle brackets> or hold spaces and balanced parens; a
        // "title" after it is dropped.
        private int? Link(int i, int to)
        {
            bool image = s[i] == '!';
            int open = image ? i + 1 : i;
            int close = Matching(open, to, '[', ']');
            if (close < 0 || close + 1 >= to || s[close + 1] != '(') return null;
            int destStart = close + 2;
            int destEnd;
            string dest;
            if (destStart < to && s[destStart] == '<')
            {
                int gt = s.IndexOf('>', destStart, to - destStart);
                if (gt < 0) return null;
                dest = s[(destStart + 1)..gt];
                int paren = s.IndexOf(')', gt, to - gt);
                if (paren < 0) return null;
                destEnd = paren;
            }
            else
            {
                destEnd = Matching(destStart - 1, to, '(', ')');
                if (destEnd < 0) return null;
                dest = s[destStart..destEnd].Trim();
                // A trailing "title" isn't part of where it goes.
                int q = dest.Length > 0 && dest[^1] == '"' ? dest.LastIndexOf(" \"", dest.Length - 1, StringComparison.Ordinal) : -1;
                if (q > 0) dest = dest[..q].TrimEnd();
            }
            if (dest.Length == 0) return null;
            int labelStart = open + 1;
            var link = new MdLinkSource(i, destEnd + 1, labelStart, close, MdLinkForm.Markdown);
            if (close == labelStart) Emit(dest, destStart, MdStyle.Link, dest, link); // [](x): show where it goes
            else
            {
                Flush();
                Run(labelStart, close, _style | MdStyle.Link, dest, link);
            }
            return destEnd + 1;
        }

        // <https://…>, <mailto:…> and <C:\path with spaces\file.txt>.
        private int? AutoLink(int i, int to)
        {
            int gt = s.IndexOf('>', i + 1, to - i - 1);
            if (gt < 0) return null;
            string inner = s[(i + 1)..gt];
            if (inner.Length == 0 || inner.Contains('<') || inner.Contains('\n')) return null;
            if (LinkTargets.Resolve(inner).Kind == LinkKind.None) return null;
            if (!inner.Contains(' ') || LinkTargets.LooksLikePath(inner)) { Emit(inner, i + 1, MdStyle.Link, inner, new MdLinkSource(i, gt + 1, i + 1, gt, MdLinkForm.Angle)); return gt + 1; }
            return null;
        }

        // **bold**, __bold__, *italic*, _italic_, ***both***, ~~struck~~.
        private int? Emphasis(int i, int to)
        {
            char d = s[i];
            int n = RunLength(i, to, d);
            if (d == '~' && n < 2) return null;
            if (d == '_' && i > 0 && char.IsLetterOrDigit(s[i - 1])) return null; // snake_case
            int need = d == '~' ? 2 : Math.Min(n, 3);
            int innerStart = i + need;
            if (innerStart >= to || char.IsWhiteSpace(s[innerStart])) return null;
            int j = innerStart;
            while (j < to)
            {
                if (s[j] == '`' && RunLength(j, to, '`') is var bt && s.IndexOf(new string('`', bt), j + bt, to - j - bt, StringComparison.Ordinal) is var cl && cl > 0)
                {
                    j = cl + bt; // code spans hide their stars
                    continue;
                }
                if (s[j] != d) { j++; continue; }
                int m = RunLength(j, to, d);
                bool fits = need switch
                {
                    1 => m == 1 || m >= 3,
                    2 => d == '~' ? m >= 2 : m == 2 || m >= 3,
                    _ => m >= 3,
                };
                bool closes = fits && j > innerStart && !char.IsWhiteSpace(s[j - 1])
                              && (d != '_' || j + m >= to || !char.IsLetterOrDigit(s[j + m]));
                if (closes)
                {
                    int closeAt = j + m - need;
                    MdStyle style = d == '~' ? MdStyle.Strike : need switch { 1 => MdStyle.Italic, 2 => MdStyle.Bold, _ => MdStyle.Bold | MdStyle.Italic };
                    Flush();
                    Run(innerStart, closeAt, _style | style, _target);
                    return closeAt + need;
                }
                j += m;
            }
            return null;
        }

        // A web address or a Windows path typed as it is, at the start of a word.
        private int? Bare(int i, int to)
        {
            int len = LinkTargets.BareLength(s, i, to);
            if (len <= 0) return null;
            string found = s.Substring(i, len);
            Emit(found, i, MdStyle.Link, found, new MdLinkSource(i, i + len, i, i + len, MdLinkForm.Bare));
            return i + len;
        }

        private static bool IsEscapable(char c) => c < 128 && (char.IsPunctuation(c) || char.IsSymbol(c));

        private bool AtWordStart(int i) => i == 0 || char.IsWhiteSpace(s[i - 1]) || s[i - 1] is '(' or '"' or '\'';

        private int RunLength(int i, int to, char c)
        {
            int j = i;
            while (j < to && s[j] == c) j++;
            return j - i;
        }

        // The index of the bracket closing the one at `open`, skipping escapes and nesting; -1 if it never closes.
        private int Matching(int open, int to, char opener, char closer)
        {
            int depth = 0;
            for (int j = open; j < to; j++)
            {
                if (s[j] == '\\' && opener == '[') { j++; continue; }
                if (s[j] == opener) depth++;
                else if (s[j] == closer && --depth == 0) return j;
            }
            return -1;
        }
    }
}
