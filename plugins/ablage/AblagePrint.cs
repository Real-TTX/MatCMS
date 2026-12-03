using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using static MatCMS.Plugin.Ablage.AblageText;

namespace MatCMS.Plugin.Ablage;

/// <summary>
/// A written document as an A4 PDF on the site's letterhead. The letterhead is four settings (logo, lines top right, footer, colour); what is left empty
/// comes from the site itself (its name, address and logo), so a store that never set it up still prints a sensible paper. The document is drawn from
/// the SAME parse as its page (<see cref="AblageMarkdown.Parse"/>).
/// </summary>
public static class AblagePrint
{
    public const string Logo = "pdfLogo", Head = "pdfHead", Foot = "pdfFoot", Color = "pdfColor";

    public static void Declare(ISettingsBuilder s) => s
        .Add(new SettingSpec(Logo, "ablage.set.pdfLogo", SettingKind.Image) { Group = "ablage.set.groupPdf", Help = "ablage.set.pdfLogoHelp" })
        .Add(new SettingSpec(Head, "ablage.set.pdfHead", SettingKind.List) { AddLabel = "ablage.set.pdfLine", Help = "ablage.set.pdfHeadHelp" })
        .Add(new SettingSpec(Foot, "ablage.set.pdfFoot", SettingKind.List) { AddLabel = "ablage.set.pdfLine", Help = "ablage.set.pdfFootHelp" })
        .Add(new SettingSpec(Color, "ablage.set.pdfColor", SettingKind.Color) { Default = "#334155", Help = "ablage.set.pdfColorHelp" });

    /// <summary>What every page carries.</summary>
    internal sealed record Letterhead(string Name, IReadOnlyList<string> Head, IReadOnlyList<string> Foot, (double R, double G, double B) Accent, PluginImage? Logo);

    internal static async Task<Letterhead> LetterheadAsync(IPluginContext ctx, CancellationToken ct)
    {
        var name = ctx.Site.Name ?? "";
        var host = Uri.TryCreate(ctx.Site.Origin, UriKind.Absolute, out var u) ? u.Host : "";
        var head = Lines(ctx.Settings.Get(Head), 7);
        if (head.Count == 0) head = new[] { name, host }.Where(x => x.Length > 0).Distinct().ToList();
        var foot = Lines(ctx.Settings.Get(Foot), 3);
        if (foot.Count == 0) foot = new List<string> { name + (host.Length > 0 && host != name ? " · " + host : "") };
        var color = ctx.Settings.Get(Color) is { Length: 7 } c && c[0] == '#' && c[1..].All(Uri.IsHexDigit) ? c : "#334155";
        PluginImage? logo = null;
        foreach (var url in new[] { ctx.Settings.Get(Logo), SiteLogo(ctx.Site) })
        {
            if (string.IsNullOrWhiteSpace(url)) continue;
            try { logo = await ctx.Site.LoadImageAsync(url.Trim(), 600, ct); } catch { logo = null; }
            if (logo is not null) break;                                       // an SVG or a missing file gives null: try the next
        }
        return new Letterhead(name, head, foot, Rgb(color), logo);
    }

    /// <summary>The site's logo — a host older than this member has none, which only shows when the method is compiled, hence the extra frame.</summary>
    private static string SiteLogo(IPluginSite site)
    {
        try { return LogoOf(site); } catch (MissingMethodException) { return ""; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string LogoOf(IPluginSite site) => site.LogoUrl ?? "";

    private static List<string> Lines(string s, int max) =>
        (s ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(max).ToList();

    private static (double, double, double) Rgb(string hex) =>
        (Convert.ToInt32(hex.Substring(1, 2), 16) / 255.0, Convert.ToInt32(hex.Substring(3, 2), 16) / 255.0, Convert.ToInt32(hex.Substring(5, 2), 16) / 255.0);

    /// <summary>The PDF of a document: letterhead, its title, the date and version it shows, then the text.</summary>
    public static async Task<byte[]> DocumentAsync(IPluginContext ctx, FileItem file, string markdown, CancellationToken ct)
    {
        var lh = await LetterheadAsync(ctx, ct);
        return Document(ctx, lh, file.Shown.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? file.Shown[..^3] : file.Shown, markdown,
            ctx.T("ablage.print.facts", Day(ctx, file.Updated), I(file.Version)));
    }

    internal static byte[] Document(IPluginContext ctx, Letterhead lh, string title, string markdown, string facts)
    {
        var blocks = AblageMarkdown.Parse(markdown);
        var layout = new DocLayout(ctx, lh, title);
        // a document that starts with its own top heading gets no second title above it
        if (!(blocks.Count > 0 && blocks[0] is MdHeading { Level: 1 })) layout.Title(title);
        layout.Facts(facts);
        foreach (var b in blocks) layout.Block(b);
        return layout.ToBytes();
    }

    /// <summary>The answer for the browser: shown inline (to print or save), never cached, with a file name for saving.</summary>
    public static PluginResult Result(byte[] pdf, string name) =>
        PluginResult.File(pdf, "application/pdf")
            .WithHeader("Content-Disposition", Disposition(true, WithExt(StripExt(name), ".pdf")))
            .WithHeader("X-Content-Type-Options", "nosniff").WithHeader("Cache-Control", "private, no-store").WithHeader("X-Robots-Tag", "noindex");

    /// <summary>A file name without its extension.</summary>
    public static string StripExt(string name)
    {
        var ext = System.IO.Path.GetExtension(name);
        return ext.Length > 0 && ext.Length < name.Length ? name[..^ext.Length] : name;
    }
}

/// <summary>Flows a parsed document over A4 pages: the full letterhead on the first, a slim head on the others, footer and page numbers on all.</summary>
internal sealed class DocLayout
{
    private const double Left = 56, Right = 539, Bottom = 772, Width = Right - Left;
    private static readonly (double, double, double) Black = (0, 0, 0), Grey = (0.4, 0.4, 0.4), Light = (0.82, 0.82, 0.82), Shade = (0.95, 0.95, 0.95);
    private readonly IPluginContext _ctx;
    private readonly PdfWriter _pdf;
    private readonly AblagePrint.Letterhead _lh;
    private readonly string _title;
    private PdfPage _page;
    private double _y;

    public DocLayout(IPluginContext ctx, AblagePrint.Letterhead lh, string title)
    {
        _ctx = ctx; _lh = lh; _title = title;
        _pdf = new PdfWriter { Title = title, Author = lh.Name };
        _page = _pdf.AddPage();
        _y = Letterhead();
    }

    private double Letterhead()
    {
        const double top = 40;
        var left = top;
        if (_lh.Logo is { Width: > 0, Height: > 0 } logo)
        {
            var scale = Math.Min(160.0 / logo.Width, 62.0 / logo.Height);           // as large as fits, never stretched
            var h = logo.Height * scale;
            _page.Image(_pdf.AddImage(logo.Jpeg, logo.Width, logo.Height), Left, top, logo.Width * scale, h);
            left = top + h;
        }
        else
            foreach (var l in PdfWriter.Wrap(_lh.Name, 250, 15, PdfWriter.Bold)) { _page.Text(Left, left + 15, l, 15, PdfWriter.Bold, _lh.Accent); left += 19; }
        var right = top;
        for (var i = 0; i < _lh.Head.Count; i++)
        {
            var first = i == 0;
            var size = first ? 9.5 : 8.5;
            foreach (var l in PdfWriter.Wrap(_lh.Head[i], 240, size, first ? PdfWriter.Bold : PdfWriter.Regular))
            {
                _page.TextRight(Right, right + 9, l, size, first ? PdfWriter.Bold : PdfWriter.Regular, first ? Black : (0.35, 0.35, 0.35));
                right += first ? 12.5 : 11;
            }
        }
        var line = Math.Max(left, right) + 10;
        _page.Line(Left, line, Right, line, 1.2, _lh.Accent);
        return line + 28;
    }

    private void NewPage()
    {
        _page = _pdf.AddPage();
        _page.Text(Left, 44, _lh.Name, 8.5, PdfWriter.Bold, (0.35, 0.35, 0.35));
        var t = _title;
        while (t.Length > 4 && PdfWriter.Width(t, 8.5, PdfWriter.Regular) > 260) t = t[..^5] + "…";
        _page.TextRight(Right, 44, t, 8.5, PdfWriter.Regular, (0.35, 0.35, 0.35));
        _page.Line(Left, 52, Right, 52, 0.8, _lh.Accent);
        _y = 76;
    }

    private void Need(double height) { if (_y + height > Bottom) NewPage(); }

    public void Title(string text)
    {
        foreach (var l in PdfWriter.Wrap(text, Width, 19, PdfWriter.Bold)) { Need(24); _page.Text(Left, _y + 18, l, 19, PdfWriter.Bold); _y += 24; }
        _y += 2;
    }

    public void Facts(string text)
    {
        if (text.Length == 0) return;
        Need(16);
        _page.Text(Left, _y + 9, text, 8.5, PdfWriter.Regular, Grey);
        _y += 22;
    }

    // ---- the blocks ----------------------------------------------------------------------------------------------------

    public void Block(MdBlock b)
    {
        switch (b)
        {
            case MdHeading h:
            {
                var (size, gap, accent) = h.Level switch { 1 => (17.0, 14.0, false), 2 => (13.5, 12.0, true), 3 => (11.5, 9.0, false), _ => (10.5, 7.0, false) };
                _y += gap;
                var lines = Layout(h.Runs, Width, size, forceBold: true);
                Need(lines.Count * size * 1.3 + 30);                                  // a heading never stays alone at the foot of a page
                Draw(lines, Left, size, size * 1.3, accent ? _lh.Accent : null);
                if (h.Level <= 2) { _page.Line(Left, _y + 2, Right, _y + 2, 0.5, Light); _y += 8; }
                else _y += 3;
                break;
            }
            case MdPara p:
                Draw(Layout(p.Runs, Width, 10.5), Left, 10.5, 14.5);
                _y += 6;
                break;
            case MdItem it:
            {
                const double size = 10.5, line = 14.5;
                var indent = it.Level * 16.0;
                string mark = it.Number > 0 ? I(it.Number) + "." : it.Check is null ? (it.Level % 2 == 0 ? "•" : "–") : "";
                var markW = it.Check is not null ? 16 : Math.Max(14, PdfWriter.Width(mark, size, PdfWriter.Regular) + 6);
                var lines = Layout(it.Runs, Width - indent - markW, size);
                Need(line);
                if (it.Check is bool done)
                {
                    _page.Frame(Left + indent, _y + 2.5, 9, 9, 0.8, Black);
                    if (done) { _page.Line(Left + indent + 1.8, _y + 7, Left + indent + 3.8, _y + 9.6, 1.2, Black); _page.Line(Left + indent + 3.8, _y + 9.6, Left + indent + 7.6, _y + 3.8, 1.2, Black); }
                }
                else _page.Text(Left + indent, _y + 11, mark, size);
                Draw(lines, Left + indent + markW, size, line);
                _y += 2;
                break;
            }
            case MdQuote q:
            {
                var start = _y;
                var startPage = _page;
                Draw(Layout(q.Runs, Width - 16, 10.5), Left + 14, 10.5, 14.5, (0.3, 0.3, 0.3));
                if (_page == startPage) _page.Line(Left + 3, start + 1, Left + 3, _y + 2, 2.2, _lh.Accent);
                _y += 8;
                break;
            }
            case MdCode c:
            {
                const double size = 8.8, line = 11.5;
                var lines = c.Text.Split('\n').SelectMany(l => PdfWriter.Wrap(l.Length == 0 ? " " : l, Width - 20, size, PdfWriter.Mono)).ToList();
                _y += 2;
                for (var i = 0; i < lines.Count;)
                {
                    Need(line + 12);
                    var room = Math.Max(1, (int)((Bottom - _y - 12) / line));
                    var take = lines.Skip(i).Take(room).ToList();
                    _page.Box(Left, _y, Width, take.Count * line + 12, Shade);
                    var y = _y + 6 + size;
                    foreach (var l in take) { _page.Text(Left + 10, y, l, size, PdfWriter.Mono); y += line; }
                    _y += take.Count * line + 12;
                    i += take.Count;
                }
                _y += 8;
                break;
            }
            case MdRule:
                _y += 6;
                Need(12);
                _page.Line(Left, _y + 4, Right, _y + 4, 0.6, Light);
                _y += 14;
                break;
            case MdTable t:
                Table(t);
                break;
        }
    }

    private void Table(MdTable t)
    {
        const double size = 9, line = 12;
        var cols = t.Head.Count;
        if (cols == 0) return;
        // each column's share by the length of its longest text, never below a tenth
        var weights = Enumerable.Range(0, cols).Select(c => Math.Clamp(
            Math.Max(AblageMarkdown.Plain(t.Head[c]).Length, t.Rows.Select(r => AblageMarkdown.Plain(r[c]).Length).DefaultIfEmpty(0).Max()), 4, 60)).ToArray();
        var sum = weights.Sum();
        var widths = weights.Select(w => Math.Max(Width / 10, Width * w / sum)).ToArray();
        var scale = Width / widths.Sum();
        for (var c = 0; c < cols; c++) widths[c] *= scale;

        // the head is repeated on every page the table goes on to — unless it is itself absurdly tall (then repeating it could never leave room for a row)
        var headLines = Math.Max(1, t.Head.Select((cell, c) => Layout(cell, widths[c] - 8, size, forceBold: true).Count).Max());
        var repeatHead = headLines * line + 7 < (Bottom - 76) / 3;
        void Continue() { NewPage(); if (repeatHead) Row(t.Head, true); }

        void Row(IReadOnlyList<IReadOnlyList<MdRun>> cells, bool head)
        {
            var laid = cells.Select((cell, c) => Layout(cell, widths[c] - 8, size, forceBold: head)).ToList();
            var total = Math.Max(1, laid.Max(l => l.Count));
            // a row that does not fit here but fits a fresh page moves there whole; a row taller than a page is drawn in pieces over pages
            if (!head && _y + total * line + 7 > Bottom && total * line + 7 <= (Bottom - 76) * 2 / 3) Continue();
            for (var from = 0; from < total;)
            {
                var room = (int)((Bottom - _y - 7) / line);
                if (room < 1) { if (head) NewPage(); else Continue(); continue; }
                var take = Math.Min(room, total - from);
                var h = take * line + 7;
                if (head) _page.Box(Left, _y, Width, h, Shade);
                var x = Left;
                for (var c = 0; c < cols; c++)
                {
                    var save = _y;
                    _y += 2;
                    DrawAt(laid[c].Skip(from).Take(take).ToList(), x + 4, size, line);
                    _y = save;
                    x += widths[c];
                }
                _y += h;
                _page.Line(Left, _y, Right, _y, 0.4, Light);
                from += take;
                if (from < total) { if (head) NewPage(); else Continue(); }
            }
        }
        _y += 2;
        Need(line * 2 + 14);
        Row(t.Head, true);
        foreach (var r in t.Rows) Row(r, false);
        _y += 10;
    }

    // ---- rich text: runs → lines of pieces -----------------------------------------------------------------------------

    private sealed record Piece(string Text, int Font, (double R, double G, double B)? Color, double X);

    private static int FontOf(MdStyle s, bool forceBold)
    {
        if (s.HasFlag(MdStyle.Code)) return PdfWriter.Mono;
        var bold = forceBold || s.HasFlag(MdStyle.Bold);
        return s.HasFlag(MdStyle.Italic) ? (bold ? PdfWriter.BoldItalic : PdfWriter.Italic) : (bold ? PdfWriter.Bold : PdfWriter.Regular);
    }

    /// <summary>Breaks runs into lines no wider than <paramref name="max"/>; each line is a list of positioned pieces. An outside link's address follows it in brackets (a paper cannot be clicked).</summary>
    private List<List<Piece>> Layout(IReadOnlyList<MdRun> runs, double max, double size, bool forceBold = false)
    {
        var tokens = new List<(string Text, int Font, (double, double, double)? Color, bool Space, bool Break)>();
        var space = false;
        foreach (var r in runs)
        {
            var font = FontOf(r.Style, forceBold);
            (double, double, double)? color = r.Href is null ? null : _lh.Accent;
            var word = new StringBuilder();
            void Emit() { if (word.Length > 0) { tokens.Add((word.ToString(), font, color, space, false)); word.Clear(); space = false; } }
            foreach (var ch in r.Text)
            {
                if (ch == ' ') { Emit(); space = true; }
                else if (ch == '\n') { Emit(); tokens.Add(("", font, color, false, true)); space = false; }
                else word.Append(ch);
            }
            Emit();
            if (r.Href is { } href && href.StartsWith("http", StringComparison.OrdinalIgnoreCase) && r.Text.Trim() != href)
            {
                tokens.Add(("(" + href + ")", PdfWriter.Regular, Grey, true, false));
                space = false;
            }
        }

        var lines = new List<List<Piece>> { new() };
        double x = 0;
        foreach (var (text, font, color, sp, br) in tokens)
        {
            if (br) { lines.Add(new()); x = 0; continue; }
            var w = PdfWriter.Width(text, size, font);
            var sw = sp && x > 0 ? PdfWriter.Width(" ", size, font) : 0;
            if (x > 0 && x + sw + w > max) { lines.Add(new()); x = 0; sw = 0; }
            var rest = text;
            if (w > max)                                                             // a word longer than a line: cut where it fits (one pass, see Fit)
                for (var cut = PdfWriter.Fit(rest, max - x, size, font); cut < rest.Length; cut = PdfWriter.Fit(rest, max - x, size, font))
                {
                    lines[^1].Add(new Piece(rest[..cut], font, color, x));
                    lines.Add(new()); x = 0; sw = 0;
                    rest = rest[cut..];
                }
            var last = lines[^1].Count > 0 ? lines[^1][^1] : null;
            if (last is not null && last.Font == font && last.Color == color && sw == (sp ? PdfWriter.Width(" ", size, font) : 0))
                lines[^1][^1] = last with { Text = last.Text + (sw > 0 ? " " : "") + rest };
            else lines[^1].Add(new Piece(rest, font, color, x + sw));
            x += sw + PdfWriter.Width(rest, size, font);
        }
        if (lines.Count > 1 && lines[^1].Count == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>Draws laid-out lines at the cursor and moves it down, breaking pages between lines.</summary>
    private void Draw(List<List<Piece>> lines, double x, double size, double line, (double, double, double)? color = null)
    {
        foreach (var l in lines)
        {
            Need(line);
            foreach (var p in l) _page.Text(x + p.X, _y + size, p.Text, size, p.Font, p.Color ?? color);
            _y += line;
        }
    }

    /// <summary>Draws lines without breaking pages (a table cell; the row was measured to fit).</summary>
    private void DrawAt(List<List<Piece>> lines, double x, double size, double line)
    {
        foreach (var l in lines)
        {
            foreach (var p in l) _page.Text(x + p.X, _y + size, p.Text, size, p.Font, p.Color);
            _y += line;
        }
    }

    public byte[] ToBytes()
    {
        var stand = _ctx.T("ablage.print.asOf", Day(_ctx, DateTime.UtcNow));
        for (var i = 0; i < _pdf.Pages.Count; i++)
        {
            var p = _pdf.Pages[i];
            p.Line(Left, 792, Right, 792, 0.4, Light);
            var y = 804.0;
            foreach (var f in _lh.Foot.SelectMany(f => PdfWriter.Wrap(f, Width - 90, 7.5, PdfWriter.Regular)).Take(3)) { p.Text(Left, y, f, 7.5, PdfWriter.Regular, Grey); y += 10; }
            p.TextRight(Right, 804, _ctx.T("ablage.print.page", (i + 1).ToString(CultureInfo.InvariantCulture), _pdf.Pages.Count.ToString(CultureInfo.InvariantCulture)), 7.5, PdfWriter.Regular, Grey);
            p.TextRight(Right, 814, stand, 7.5, PdfWriter.Regular, Grey);
        }
        return _pdf.ToBytes();
    }
}
