using System.Text;
using System.Text.RegularExpressions;
using static MatCMS.Plugin.Ablage.AblageText;

namespace MatCMS.Plugin.Ablage;

// ---- the parsed document ----------------------------------------------------------------------------------------------

/// <summary>How a piece of text looks.</summary>
[Flags]
public enum MdStyle { None = 0, Bold = 1, Italic = 2, Code = 4 }

/// <summary>A piece of text in one style; <see cref="Href"/> set = a link (already checked by <see cref="AblageMarkdown.SafeUrl"/>). "\n" in the text = a hard line break.</summary>
public sealed record MdRun(string Text, MdStyle Style = MdStyle.None, string? Href = null);

public abstract record MdBlock;
public sealed record MdHeading(int Level, IReadOnlyList<MdRun> Runs) : MdBlock;
public sealed record MdPara(IReadOnlyList<MdRun> Runs) : MdBlock;
public sealed record MdQuote(IReadOnlyList<MdRun> Runs) : MdBlock;
public sealed record MdCode(string Text) : MdBlock;
public sealed record MdRule : MdBlock;
/// <summary>A list item. <see cref="Level"/> 0…3 (indentation), <see cref="Number"/> = the number of an ordered item (0 = a bullet), <see cref="Check"/> null/false/true = no box / open / done.</summary>
public sealed record MdItem(int Level, int Number, bool? Check, IReadOnlyList<MdRun> Runs) : MdBlock;
public sealed record MdTable(IReadOnlyList<IReadOnlyList<MdRun>> Head, IReadOnlyList<IReadOnlyList<IReadOnlyList<MdRun>>> Rows) : MdBlock;

/// <summary>
/// The store's own Markdown: ONE parse into blocks and runs, drawn twice — as HTML for the page (<see cref="Html"/>) and as a PDF
/// (<see cref="AblagePrint"/>), so the two never disagree about what a document says. Deliberately small (what minutes, invitations and letters need:
/// headings, paragraphs, bold/italic/code, links, lists with check boxes, quotes, code, rules, tables) and deliberately safe: no HTML passes through —
/// every character of the text is encoded, the only tags are the renderer's own, and a link's address must pass <see cref="SafeUrl"/>.
/// The same idea as the docs plugin's renderer, written for this plugin (plugins never reference each other).
/// </summary>
public static class AblageMarkdown
{
    /// <summary>The most text that is parsed (a document longer than this is shown up to here).</summary>
    public const int MaxChars = 500_000;

    /// <summary>U+2028, the line separator: marks a hard line break between the line parser and the inline parser.</summary>
    private const char HardBreak = (char)0x2028;

    // Every regex runs non-backtracking (linear time): a text is written by members, and a line of 100 000 spaces must not hold a server thread.
    // Headings and rules are matched by hand — the patterns for them would need a backreference, which the linear engine does not have.
    private const RegexOptions Linear = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex ItemRx = new(@"^(\s*)([-*+•]|\d{1,4}[.)])\s+(.*)$", Linear);
    private static readonly Regex CheckRx = new(@"^\[([ xX])\]\s+", Linear);
    private static readonly Regex FenceRx = new(@"^\s{0,3}(```|~~~)", Linear);
    private static readonly Regex TableSepRx = new(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?$", Linear);

    /// <summary>"## Text ##" → level 2, "Text" (the closing #s only when a space stands before them). Up to three spaces of indentation.</summary>
    private static bool Heading(string line, string trimmed, out int level, out string text)
    {
        level = 0; text = "";
        if (line.Length - line.TrimStart().Length >= 4) return false;
        while (level < trimmed.Length && trimmed[level] == '#') level++;
        if (level is < 1 or > 6 || level >= trimmed.Length || trimmed[level] != ' ') return false;
        var rest = trimmed[level..].Trim();
        var end = rest.Length;
        while (end > 0 && rest[end - 1] == '#') end--;
        if (end < rest.Length && (end == 0 || rest[end - 1] == ' ')) rest = rest[..end].TrimEnd();
        text = rest;
        return true;
    }

    /// <summary>Three or more of the same of - * _ with nothing but spaces between them, indented by at most three spaces.</summary>
    private static bool Rule(string line, string trimmed)
    {
        if (line.Length - line.TrimStart().Length >= 4 || trimmed.Length < 3 || trimmed[0] is not ('-' or '*' or '_')) return false;
        var marker = trimmed[0];
        var count = 0;
        foreach (var ch in trimmed)
            if (ch == marker) count++;
            else if (ch != ' ') return false;
        return count >= 3;
    }

    public static IReadOnlyList<MdBlock> Parse(string? text)
    {
        var src = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (src.Length > MaxChars) src = src[..MaxChars];
        var lines = src.Split('\n');
        var blocks = new List<MdBlock>();
        var para = new List<string>();
        void FlushPara()
        {
            if (para.Count == 0) return;
            blocks.Add(new MdPara(Inline(JoinLines(para))));
            para.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Replace('\t', ' ');
            var trimmed = line.Trim();
            if (trimmed.Length == 0) { FlushPara(); continue; }

            if (FenceRx.Match(line) is { Success: true } fence)
            {
                FlushPara();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith(fence.Groups[1].Value, StringComparison.Ordinal); i++) code.Add(lines[i].Replace('\t', ' ').TrimEnd());
                blocks.Add(new MdCode(string.Join("\n", code)));
                continue;
            }
            if (Heading(line, trimmed, out var level, out var headingText))
            {
                FlushPara();
                blocks.Add(new MdHeading(level, Inline(headingText)));
                continue;
            }
            if (Rule(line, trimmed))
            {
                FlushPara();
                blocks.Add(new MdRule());
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                FlushPara();
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].Trim().StartsWith('>'); i++) quote.Add(lines[i].Trim()[1..].Trim());
                i--;
                blocks.Add(new MdQuote(Inline(JoinLines(quote))));
                continue;
            }
            if (ItemRx.Match(line) is { Success: true } item)
            {
                FlushPara();
                var indent = item.Groups[1].Value.Length;
                var marker = item.Groups[2].Value;
                var body = new List<string> { item.Groups[3].Value };
                // continuation lines: indented further than the marker, not an item, not blank
                while (i + 1 < lines.Length && lines[i + 1].Trim().Length > 0 && !ItemRx.IsMatch(lines[i + 1])
                       && lines[i + 1].Length - lines[i + 1].TrimStart().Length > indent && !FenceRx.IsMatch(lines[i + 1]))
                    body.Add(lines[++i].Trim());
                var content = JoinLines(body);
                bool? check = null;
                if (CheckRx.Match(content) is { Success: true } cm) { check = cm.Groups[1].Value != " "; content = content[cm.Length..]; }
                var number = char.IsAsciiDigit(marker[0]) && int.TryParse(marker[..^1], out var n) ? Math.Max(n, 1) : 0;
                blocks.Add(new MdItem(Math.Min(indent / 2, 3), number, check, Inline(content)));
                continue;
            }
            if (trimmed.Contains('|') && i + 1 < lines.Length && TableSepRx.IsMatch(lines[i + 1].Trim()) && lines[i + 1].Contains('-'))
            {
                FlushPara();
                var head = Cells(trimmed);
                var rows = new List<IReadOnlyList<IReadOnlyList<MdRun>>>();
                for (i += 2; i < lines.Length && lines[i].Trim().Length > 0 && lines[i].Contains('|'); i++)
                {
                    var cells = Cells(lines[i].Trim());
                    while (cells.Count < head.Count) cells.Add("");
                    rows.Add(cells.Take(head.Count).Select(c => (IReadOnlyList<MdRun>)Inline(c)).ToList());
                }
                i--;
                blocks.Add(new MdTable(head.Select(c => (IReadOnlyList<MdRun>)Inline(c)).ToList(), rows));
                continue;
            }
            para.Add(line);
        }
        FlushPara();
        return blocks;
    }

    /// <summary>Lines of one paragraph: joined with a space, except after two trailing spaces or a backslash (a hard break).</summary>
    private static string JoinLines(List<string> lines)
    {
        var sb = new StringBuilder();
        for (var k = 0; k < lines.Count; k++)
        {
            var l = lines[k];
            var hard = l.EndsWith("  ", StringComparison.Ordinal) || l.TrimEnd().EndsWith('\\') && !l.TrimEnd().EndsWith("\\\\", StringComparison.Ordinal);
            var t = l.Trim();
            if (hard && t.EndsWith('\\')) t = t[..^1].TrimEnd();
            sb.Append(t);
            if (k < lines.Count - 1) sb.Append(hard ? HardBreak : ' ');           // U+2028 marks a hard break until the inline parser turns it into "\n"
        }
        return sb.ToString();
    }

    private static List<string> Cells(string row)
    {
        var r = row.Trim();
        if (r.StartsWith('|')) r = r[1..];
        if (r.EndsWith('|') && !r.EndsWith("\\|", StringComparison.Ordinal)) r = r[..^1];
        var cells = new List<string>();
        var cur = new StringBuilder();
        for (var k = 0; k < r.Length; k++)
        {
            if (r[k] == '\\' && k + 1 < r.Length && r[k + 1] == '|') { cur.Append('|'); k++; continue; }
            if (r[k] == '|') { cells.Add(cur.ToString().Trim()); cur.Clear(); continue; }
            cur.Append(r[k]);
        }
        cells.Add(cur.ToString().Trim());
        return cells;
    }

    // ---- inline --------------------------------------------------------------------------------------------------------

    private const string Escapable = "\\`*_{}[]()#+-.!|>~";

    /// <summary>Text with <c>**bold**</c>, <c>*italic*</c>/<c>_italic_</c>, <c>`code`</c>, <c>[text](address)</c>, <c>&lt;https://…&gt;</c> and bare https addresses.</summary>
    public static IReadOnlyList<MdRun> Inline(string text)
    {
        var runs = new List<MdRun>();
        InlineInto(text ?? "", MdStyle.None, null, runs, 0);
        return Merge(runs);
    }

    private static void InlineInto(string s, MdStyle style, string? href, List<MdRun> runs, int depth)
    {
        var plain = new StringBuilder();
        void Flush() { if (plain.Length > 0) { runs.Add(new MdRun(plain.ToString().Replace(HardBreak, '\n'), style, href)); plain.Clear(); } }
        for (var k = 0; k < s.Length; k++)
        {
            var c = s[k];
            if (c == '\\' && k + 1 < s.Length && Escapable.Contains(s[k + 1])) { plain.Append(s[++k]); continue; }
            if (c == '`')
            {
                var end = s.IndexOf('`', k + 1);
                if (end > k + 1) { Flush(); runs.Add(new MdRun(s[(k + 1)..end], style | MdStyle.Code, href)); k = end; continue; }
            }
            if (depth < 6 && (c == '*' || c == '_') && k + 1 < s.Length && s[k + 1] == c)
            {
                var end = s.IndexOf(new string(c, 2), k + 2, StringComparison.Ordinal);
                // the text inside starts and ends with a letter, not a space or another marker: a line of ____ to sign on is no emphasis
                if (end > k + 2 && Inner(s[k + 2], c) && Inner(s[end - 1], c) && (c == '*' || WordEdge(s, k, end + 2)))
                {
                    Flush(); InlineInto(s[(k + 2)..end], style | MdStyle.Bold, href, runs, depth + 1); k = end + 1; continue;
                }
            }
            if (depth < 6 && (c == '*' || c == '_') && k + 1 < s.Length && s[k + 1] != ' ' && s[k + 1] != c)
            {
                var end = FindSingle(s, c, k + 1);
                if (end > k + 1 && Inner(s[end - 1], c) && (c == '*' || WordEdge(s, k, end + 1)))
                {
                    Flush(); InlineInto(s[(k + 1)..end], style | MdStyle.Italic, href, runs, depth + 1); k = end; continue;
                }
            }
            if (c == '[' && href is null && depth < 6)
            {
                var close = MatchingBracket(s, k);
                if (close > k && close + 1 < s.Length && s[close + 1] == '(')
                {
                    var paren = s.IndexOf(')', close + 2, Math.Min(Window, s.Length - close - 2));
                    if (paren > close + 1)
                    {
                        var target = s[(close + 2)..paren].Trim();
                        var space = target.IndexOf(' ');                       // [text](address "title"): the title is dropped
                        if (space > 0) target = target[..space];
                        Flush();
                        InlineInto(s[(k + 1)..close], style, SafeUrl(target), runs, depth + 1);
                        k = paren;
                        continue;
                    }
                }
            }
            if (c == '<' && href is null)
            {
                var end = s.IndexOf('>', k + 1, Math.Min(Window, s.Length - k - 1));
                if (end > k && SafeUrl(s[(k + 1)..end]) is { } auto && !auto.StartsWith('/') && !auto.StartsWith('#'))
                {
                    Flush(); runs.Add(new MdRun(s[(k + 1)..end], style, auto)); k = end; continue;
                }
            }
            if (href is null && (c == 'h' || c == 'H') && (k == 0 || !char.IsLetterOrDigit(s[k - 1]))
                && (s.AsSpan(k).StartsWith("https://", StringComparison.OrdinalIgnoreCase) || s.AsSpan(k).StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                var end = k;
                while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] != '<' && s[end] != HardBreak) end++;
                while (end > k && ".,;:!?)\"'".Contains(s[end - 1])) end--;            // a sentence's full stop is not part of the address
                var url = s[k..end];
                if (SafeUrl(url) is { } safe) { Flush(); runs.Add(new MdRun(url, style, safe)); k = end - 1; continue; }
            }
            plain.Append(c);
        }
        Flush();
    }

    private static bool Inner(char ch, char marker) => ch != marker && !char.IsWhiteSpace(ch);

    /// <summary>An underscore emphasis only at word edges (snake_case_names stay as they are).</summary>
    private static bool WordEdge(string s, int start, int after) =>
        (start == 0 || !char.IsLetterOrDigit(s[start - 1])) && (after >= s.Length || !char.IsLetterOrDigit(s[after]));

    private static int FindSingle(string s, char c, int from)
    {
        for (var k = from; k < s.Length; k++)
        {
            if (s[k] == '\\') { k++; continue; }
            if (s[k] == c)
            {
                if (k + 1 < s.Length && s[k + 1] == c) { k++; continue; }   // part of a double marker
                return k;
            }
        }
        return -1;
    }

    /// <summary>How far a closing bracket or "&gt;" is looked for: a link text is short, and a text full of unmatched "[" must stay linear.</summary>
    private const int Window = 2000;

    private static int MatchingBracket(string s, int open)
    {
        var depth = 0;
        for (var k = open; k < s.Length && k < open + Window; k++)
        {
            if (s[k] == '\\') { k++; continue; }
            if (s[k] == '[') depth++;
            else if (s[k] == ']' && --depth == 0) return k;
        }
        return -1;
    }

    private static List<MdRun> Merge(List<MdRun> runs)
    {
        var merged = new List<MdRun>();
        foreach (var r in runs.Where(r => r.Text.Length > 0))
        {
            if (merged.Count > 0 && merged[^1].Style == r.Style && merged[^1].Href == r.Href) merged[^1] = merged[^1] with { Text = merged[^1].Text + r.Text };
            else merged.Add(r);
        }
        return merged;
    }

    /// <summary>
    /// The address a link may have, or null: http(s), mailto, a local path (not <c>//</c>, which is another host) or an anchor. Everything else —
    /// <c>javascript:</c>, <c>data:</c>, control characters, spaces — is no link at all (the text stays).
    /// </summary>
    public static string? SafeUrl(string? url)
    {
        var u = (url ?? "").Trim();
        if (u.Length == 0 || u.Length > 2000 || u.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '"' or '<' or '>' or '\\')) return null;
        if (u.StartsWith('#')) return u;
        if (u.StartsWith('/')) return u.StartsWith("//", StringComparison.Ordinal) ? null : u;
        if (u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) return u.Length > 7 ? u : null;
        return Uri.TryCreate(u, UriKind.Absolute, out var abs) && (abs.Scheme == Uri.UriSchemeHttps || abs.Scheme == Uri.UriSchemeHttp) && abs.Host.Length > 0 ? u : null;
    }

    /// <summary>Plain text of runs (search, table cells in a short form, the first heading as a title).</summary>
    public static string Plain(IEnumerable<MdRun> runs) => string.Concat(runs.Select(r => r.Text)).Replace('\n', ' ');

    /// <summary>The first heading of a document, or "".</summary>
    public static string FirstHeading(string? text) =>
        Parse(text).OfType<MdHeading>().Select(h => Plain(h.Runs).Trim()).FirstOrDefault(t => t.Length > 0) ?? "";

    // ---- HTML ----------------------------------------------------------------------------------------------------------

    /// <summary>The document as HTML inside <c>.ab-doc</c>. Headings move one level down (the page's own h1 is the file's name).</summary>
    public static string Html(string? text) => Html(Parse(text));

    public static string Html(IReadOnlyList<MdBlock> blocks)
    {
        var sb = new StringBuilder("<div class=\"ab-doc\">");
        var open = new Stack<string>();                                         // the list tags open at each level
        void CloseLists(int toDepth) { while (open.Count > toDepth) sb.Append("</li></").Append(open.Pop()).Append('>'); }
        foreach (var b in blocks)
        {
            if (b is MdItem it)
            {
                var tag = it.Number > 0 ? "ol" : "ul";
                var depth = it.Level + 1;
                if (open.Count > depth) CloseLists(depth);
                if (open.Count == depth && open.Peek() != tag) CloseLists(depth - 1);
                if (open.Count == depth) sb.Append("</li>");
                while (open.Count < depth)
                {
                    // a list that skips a level gets an empty item to hang the deeper one in (every open list always has an open item)
                    var final = open.Count == depth - 1;
                    var t = final ? tag : "ul";
                    sb.Append('<').Append(t);
                    if (final && t == "ol" && it.Number > 1) sb.Append(" start=\"").Append(I(it.Number)).Append('"');
                    if (final && it.Check is not null) sb.Append(" class=\"ab-checks\"");
                    sb.Append('>');
                    open.Push(t);
                    if (!final) sb.Append("<li class=\"ab-nest\">");
                }
                sb.Append("<li>");
                if (it.Check is bool done)
                    sb.Append("<span class=\"ab-check").Append(done ? " done" : "").Append("\" role=\"img\" aria-label=\"").Append(done ? "[x]" : "[ ]").Append("\"></span> ");
                Runs(sb, it.Runs);
                continue;
            }
            CloseLists(0);
            switch (b)
            {
                case MdHeading h:
                    var level = Math.Min(h.Level + 1, 6);
                    sb.Append("<h").Append(level).Append('>'); Runs(sb, h.Runs); sb.Append("</h").Append(level).Append('>');
                    break;
                case MdPara p: sb.Append("<p>"); Runs(sb, p.Runs); sb.Append("</p>"); break;
                case MdQuote q: sb.Append("<blockquote><p>"); Runs(sb, q.Runs); sb.Append("</p></blockquote>"); break;
                case MdCode c: sb.Append("<pre><code>").Append(H(c.Text)).Append("</code></pre>"); break;
                case MdRule: sb.Append("<hr>"); break;
                case MdTable t:
                    sb.Append("<div class=\"ab-doc-table\"><table><thead><tr>");
                    foreach (var cell in t.Head) { sb.Append("<th>"); Runs(sb, cell); sb.Append("</th>"); }
                    sb.Append("</tr></thead><tbody>");
                    foreach (var row in t.Rows)
                    {
                        sb.Append("<tr>");
                        foreach (var cell in row) { sb.Append("<td>"); Runs(sb, cell); sb.Append("</td>"); }
                        sb.Append("</tr>");
                    }
                    sb.Append("</tbody></table></div>");
                    break;
            }
        }
        CloseLists(0);
        return sb.Append("</div>").ToString();
    }

    private static void Runs(StringBuilder sb, IReadOnlyList<MdRun> runs)
    {
        foreach (var r in runs)
        {
            var text = H(r.Text).Replace("\n", "<br>");
            if (r.Style.HasFlag(MdStyle.Code)) text = "<code>" + text + "</code>";
            if (r.Style.HasFlag(MdStyle.Italic)) text = "<em>" + text + "</em>";
            if (r.Style.HasFlag(MdStyle.Bold)) text = "<strong>" + text + "</strong>";
            if (r.Href is { } href)
            {
                var external = href.StartsWith("http", StringComparison.OrdinalIgnoreCase);
                text = "<a href=\"" + H(href) + "\"" + (external ? " rel=\"noopener noreferrer nofollow\" target=\"_blank\"" : "") + ">" + text + "</a>";
            }
            sb.Append(text);
        }
    }

    /// <summary>The look of a rendered document (scoped to <c>.ab-doc</c>; used by the member area and the back office).</summary>
    public const string Css = """
        .ab-doc{line-height:1.6;overflow-wrap:anywhere}.ab-doc>*:first-child{margin-top:0}.ab-doc h2,.ab-doc h3,.ab-doc h4,.ab-doc h5,.ab-doc h6{margin:1.3em 0 .45em;line-height:1.25}
        .ab-doc h2{font-size:1.45em}.ab-doc h3{font-size:1.2em}.ab-doc h4{font-size:1.05em}.ab-doc p{margin:0 0 .8em}.ab-doc ul,.ab-doc ol{margin:0 0 .8em;padding-left:1.5em}
        .ab-doc li{margin:.15em 0}.ab-doc .ab-checks{list-style:none;padding-left:.4em}.ab-doc li.ab-nest{list-style:none}
        .ab-doc .ab-check{display:inline-block;width:.95em;height:.95em;border:1.5px solid currentColor;border-radius:3px;vertical-align:-.1em;opacity:.75}
        .ab-doc .ab-check.done{background:currentColor;box-shadow:inset 0 0 0 2px var(--bg,#fff)}
        .ab-doc blockquote{margin:0 0 .8em;padding:.2em 1em;border-left:3px solid var(--accent,#2563eb);opacity:.9}.ab-doc blockquote p{margin:0}
        .ab-doc code{font-family:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;font-size:.9em;background:rgba(127,127,127,.12);padding:.05em .3em;border-radius:4px}
        .ab-doc pre{background:rgba(127,127,127,.1);padding:12px 14px;border-radius:8px;overflow-x:auto;margin:0 0 .8em}.ab-doc pre code{background:none;padding:0}
        .ab-doc hr{border:0;border-top:1px solid rgba(127,127,127,.35);margin:1.4em 0}
        .ab-doc-table{overflow-x:auto;margin:0 0 .9em}.ab-doc table{border-collapse:collapse;min-width:50%}.ab-doc th,.ab-doc td{border:1px solid rgba(127,127,127,.3);padding:6px 10px;text-align:left;vertical-align:top}
        .ab-doc th{background:rgba(127,127,127,.08)}
        """;
}
