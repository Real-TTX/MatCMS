using System.Globalization;
using System.Text;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// A small PDF writer: pages of any size, text in Helvetica and Helvetica-Bold, filled boxes, rounded frames, JPEG pictures and QR codes as vector squares.
/// Plain PDF 1.4 written by hand — no library, no font files. A copy of the store plugin's writer (a plugin may not use another's types) with a page size per
/// page. Text is WinAnsi: letters outside it (č, ć, đ …) are written without their accent (<see cref="GuideText.Plain"/>) rather than as "?".
/// </summary>
internal sealed class PdfWriter
{
    public const int Regular = 1, Bold = 2;
    private static readonly string[] FontNames = { "Helvetica", "Helvetica-Bold" };

    private readonly List<PdfPage> _pages = new();
    private readonly List<(byte[] Jpeg, int Width, int Height)> _images = new();
    public string Title { get; set; } = "";

    public PdfPage AddPage(double width, double height) { var p = new PdfPage(width, height); _pages.Add(p); return p; }

    public int AddImage(byte[] jpeg, int width, int height) { _images.Add((jpeg, width, height)); return _images.Count; }

    private static readonly int[] RegularWidths =
    {
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584
    };

    private static readonly int[] BoldWidths =
    {
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584
    };

    /// <summary>The text as the PDF can write it: WinAnsi letters stay (ä, é, Š, Ž …), others lose their accent.</summary>
    public static string Printable(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(WinAnsi(c) == (byte)'?' && c != '?' ? GuideText.Plain(c.ToString()) is { Length: 1 } p && WinAnsi(p[0]) != (byte)'?' ? p[0] : '?' : c);
        return sb.ToString();
    }

    public static byte WinAnsi(char c)
    {
        if (c is >= ' ' and <= '~') return (byte)c;
        if (c is >= ' ' and <= 'ÿ') return (byte)c;
        return c switch
        {
            '€' => 0x80, '‚' => 0x82, '„' => 0x84, '…' => 0x85, 'Š' => 0x8A, 'Œ' => 0x8C, 'Ž' => 0x8E, '‘' => 0x91, '’' => 0x92, '“' => 0x93, '”' => 0x94,
            '•' => 0x95, '–' => 0x96, '—' => 0x97, 'š' => 0x9A, 'œ' => 0x9C, 'ž' => 0x9E, 'Ÿ' => 0x9F, '\t' => (byte)' ', _ => (byte)'?'
        };
    }

    public static double Width(string text, double size, int font)
    {
        double units = 0;
        foreach (var raw in Printable(text))
        {
            var c = GuideText.Plain(raw.ToString()) is { Length: 1 } p ? p[0] : raw;
            if (c is >= ' ' and <= '~') units += (font == Bold ? BoldWidths : RegularWidths)[c - ' '];
            else units += raw switch { 'ß' => 611, '€' => 556, '—' or '…' => 1000, '•' => 350, '–' => 556, '·' => 278, _ => 556 };
        }
        return units * size / 1000.0;
    }

    /// <summary>Lines of at most <paramref name="maxWidth"/> (broken at spaces, a too long word cut), at most <paramref name="maxLines"/> (the last ends with "…").</summary>
    public static List<string> Wrap(string text, double maxWidth, double size, int font, int maxLines = 99)
    {
        var lines = new List<string>();
        foreach (var paragraph in (text ?? "").Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word0 in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var word = word0;
                while (Width(word, size, font) > maxWidth && word.Length > 1)
                {
                    var cut = word.Length - 1;
                    while (cut > 1 && Width(word[..cut], size, font) > maxWidth) cut--;
                    if (line.Length > 0) { lines.Add(line); line = ""; }
                    lines.Add(word[..cut]);
                    word = word[cut..];
                }
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Width(candidate, size, font) > maxWidth) { lines.Add(line); line = word; }
                else line = candidate;
            }
            if (line.Length > 0) lines.Add(line);
        }
        if (lines.Count > maxLines)
        {
            lines = lines.Take(maxLines).ToList();
            var last = lines[^1];
            while (last.Length > 1 && Width(last + "…", size, font) > maxWidth) last = last[..^1];
            lines[^1] = last + "…";
        }
        return lines;
    }

    internal static string Literal(string text)
    {
        var sb = new StringBuilder("(");
        foreach (var ch in Printable(text))
        {
            var b = WinAnsi(ch);
            if (b is (byte)'(' or (byte)')' or (byte)'\\') sb.Append('\\').Append((char)b);
            else if (b is < 32 or > 126) sb.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
            else sb.Append((char)b);
        }
        return sb.Append(')').ToString();
    }

    public byte[] ToBytes()
    {
        if (_pages.Count == 0) AddPage(595, 842);
        var buffer = new MemoryStream();
        var offsets = new List<long>();
        void Write(string s) { var bytes = Encoding.Latin1.GetBytes(s); buffer.Write(bytes, 0, bytes.Length); }
        void Object(int number, string body) { offsets.Add(buffer.Position); Write($"{number} 0 obj\n{body}\nendobj\n"); }

        Write("%PDF-1.4\n%âãÏÓ\n");
        const int FirstFont = 3;
        var firstPage = FirstFont + FontNames.Length;
        var kids = string.Join(" ", Enumerable.Range(0, _pages.Count).Select(i => $"{firstPage + i * 2} 0 R"));
        Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Object(2, $"<< /Type /Pages /Kids [{kids}] /Count {_pages.Count} >>");
        for (var f = 0; f < FontNames.Length; f++)
            Object(FirstFont + f, $"<< /Type /Font /Subtype /Type1 /BaseFont /{FontNames[f]} /Encoding /WinAnsiEncoding >>");
        var fonts = string.Join(" ", Enumerable.Range(0, FontNames.Length).Select(f => $"/F{f + 1} {FirstFont + f} 0 R"));
        var info = firstPage + _pages.Count * 2;
        var firstImage = info + 1;
        var xobjects = _images.Count == 0 ? "" : " /XObject << " + string.Join(" ", Enumerable.Range(0, _images.Count).Select(k => $"/Im{k + 1} {firstImage + k} 0 R")) + " >>";
        for (var i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            var content = page.Content;
            Object(firstPage + i * 2, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Num(page.Width)} {Num(page.Height)}] /Resources << /Font << {fonts} >>{xobjects} >> /Contents {firstPage + i * 2 + 1} 0 R >>");
            Object(firstPage + i * 2 + 1, $"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream");
        }
        Object(info, $"<< /Title {Literal(Title)} /Producer (MatCMS Guest Guide) /CreationDate (D:{DateTime.UtcNow:yyyyMMddHHmmss}Z) >>");
        foreach (var (jpeg, w, h) in _images)
            Object(offsets.Count + 1, $"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n{Encoding.Latin1.GetString(jpeg)}\nendstream");

        var xref = buffer.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write(o.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info {info} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return buffer.ToArray();
    }

    internal static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>One page. Positions are in points from the TOP-left corner; <see cref="Rotated"/> pages draw everything turned by 180° (the back of a tent card).</summary>
internal sealed class PdfPage
{
    private readonly StringBuilder _content = new();
    public double Width { get; }
    public double Height { get; }
    public string Content => _content.ToString();

    public PdfPage(double width, double height) { Width = width; Height = height; }

    private static string N(double v) => PdfWriter.Num(v);
    private double Y(double top) => Height - top;

    /// <summary>Everything drawn inside <paramref name="draw"/> is turned by 180° around the centre of the given area (for the upside-down half of a tent card).</summary>
    public void Turned(double x, double top, double width, double height, Action draw)
    {
        // rotate 180° about the area's centre: x' = 2cx - x, y' = 2cy - y
        var cx = x + width / 2;
        var cy = Y(top + height / 2);
        _content.Append($"q -1 0 0 -1 {N(2 * cx)} {N(2 * cy)} cm\n");
        draw();
        _content.Append("Q\n");
    }

    public void Text(double x, double baseline, string text, double size, int font = PdfWriter.Regular, (double R, double G, double B)? rgb = null)
    {
        if (text.Length == 0) return;
        var (r, g, b) = rgb ?? (0, 0, 0);
        _content.Append($"BT /F{font} {N(size)} Tf {N(r)} {N(g)} {N(b)} rg {N(x)} {N(Y(baseline))} Td {PdfWriter.Literal(text)} Tj ET\n");
    }

    public void TextCenter(double centre, double baseline, string text, double size, int font = PdfWriter.Regular, (double R, double G, double B)? rgb = null) =>
        Text(centre - PdfWriter.Width(text, size, font) / 2, baseline, text, size, font, rgb);

    public void Box(double x, double top, double width, double height, (double R, double G, double B) rgb) =>
        _content.Append($"{N(rgb.R)} {N(rgb.G)} {N(rgb.B)} rg {N(x)} {N(Y(top + height))} {N(width)} {N(height)} re f\n");

    public void Line(double x1, double top1, double x2, double top2, double width, (double R, double G, double B) rgb, bool dashed = false) =>
        _content.Append($"q {(dashed ? "[3 3] 0 d " : "")}{N(rgb.R)} {N(rgb.G)} {N(rgb.B)} RG {N(width)} w {N(x1)} {N(Y(top1))} m {N(x2)} {N(Y(top2))} l S Q\n");

    /// <summary>A rectangle with round corners, filled or outlined.</summary>
    public void RoundBox(double x, double top, double width, double height, double radius, (double R, double G, double B) rgb, bool fill, double line = 1)
    {
        var r = Math.Min(radius, Math.Min(width, height) / 2);
        const double k = 0.5523;
        double x0 = x, x1 = x + width, y1 = Y(top), y0 = Y(top + height);
        var path = new StringBuilder();
        path.Append($"{N(x0 + r)} {N(y0)} m {N(x1 - r)} {N(y0)} l ");
        path.Append($"{N(x1 - r + r * k)} {N(y0)} {N(x1)} {N(y0 + r - r * k)} {N(x1)} {N(y0 + r)} c ");
        path.Append($"{N(x1)} {N(y1 - r)} l {N(x1)} {N(y1 - r + r * k)} {N(x1 - r + r * k)} {N(y1)} {N(x1 - r)} {N(y1)} c ");
        path.Append($"{N(x0 + r)} {N(y1)} l {N(x0 + r - r * k)} {N(y1)} {N(x0)} {N(y1 - r + r * k)} {N(x0)} {N(y1 - r)} c ");
        path.Append($"{N(x0)} {N(y0 + r)} l {N(x0)} {N(y0 + r - r * k)} {N(x0 + r - r * k)} {N(y0)} {N(x0 + r)} {N(y0)} c h ");
        _content.Append(fill ? $"{N(rgb.R)} {N(rgb.G)} {N(rgb.B)} rg {path}f\n" : $"{N(rgb.R)} {N(rgb.G)} {N(rgb.B)} RG {N(line)} w {path}S\n");
    }

    public void Image(int number, double x, double top, double width, double height) =>
        _content.Append($"q {N(width)} 0 0 {N(height)} {N(x)} {N(Y(top + height))} cm /Im{number} Do Q\n");

    /// <summary>A QR code as dark squares on a white field (quiet zone included in <paramref name="size"/>).</summary>
    public void Qr(QrCode qr, double x, double top, double size)
    {
        const int border = 2;
        var module = size / (qr.Size + border * 2);
        Box(x, top, size, size, (1, 1, 1));
        var sb = new StringBuilder("0 0 0 rg\n");
        for (var my = 0; my < qr.Size; my++)
        {
            // runs of dark modules in a row: one rectangle each (a smaller file than one per module)
            var mx = 0;
            while (mx < qr.Size)
            {
                if (!qr[mx, my]) { mx++; continue; }
                var start = mx;
                while (mx < qr.Size && qr[mx, my]) mx++;
                var px = x + (border + start) * module;
                var py = Y(top + (border + my + 1) * module);
                sb.Append($"{N(px)} {N(py)} {N((mx - start) * module + 0.02)} {N(module + 0.02)} re\n");
            }
        }
        _content.Append(sb).Append("f\n");
    }
}
