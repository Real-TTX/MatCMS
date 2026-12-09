using System.Globalization;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The printed QR cards (docs/guestguide-plugin.md §8): an A6 card to lay out or frame, and a tent card (A4 landscape, folded in the middle — the upper half
/// is drawn upside down, so both sides stand upright). Made on the server: QR code and PDF by the plugin's own code, the site's logo through the host.
/// </summary>
public static class GuidePrint
{
    public const string GuestUrlKey = "guestUrl", CardColorKey = "cardColor";
    public const string FormatCard = "a6", FormatTent = "tent";
    private const double A6W = 297.64, A6H = 419.53, A4W = 841.89, A4H = 595.28;

    /// <summary>
    /// Where the guide lives for guests, without a trailing slash: the setting (<c>https://guide.villa.eu</c> on a domain of its own), else the site's address
    /// + the language prefix + <c>/guide</c>.
    /// </summary>
    public static string GuestBase(IPluginContext ctx, string locale)
    {
        var own = (ctx.Settings.Get(GuestUrlKey) ?? "").Trim().TrimEnd('/');
        if (Uri.TryCreate(own, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.Query.Length == 0) return own;
        return ctx.Site.Origin.TrimEnd('/') + GuidePublic.Prefix(ctx, locale) + GuidePublic.Root;
    }

    /// <summary>The address on a unit's card: with its QR key, the one way to the Wi-Fi password and the access code.</summary>
    public static string CardUrl(IPluginContext ctx, Unit u, string locale) => GuestBase(ctx, locale) + "/" + u.Slug + (u.QrKey.Length > 0 ? "?k=" + u.QrKey : "");

    /// <summary>The address as printed under the code: without scheme and key (the key is in the code only).</summary>
    public static string ShownUrl(IPluginContext ctx, Unit u, string locale)
    {
        var s = GuestBase(ctx, locale) + "/" + u.Slug;
        return s.Replace("https://", "").Replace("http://", "");
    }

    private static (double R, double G, double B) Color(IPluginContext ctx)
    {
        var hex = (ctx.Settings.Get(CardColorKey) ?? "").Trim().TrimStart('#');
        if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return (((v >> 16) & 255) / 255.0, ((v >> 8) & 255) / 255.0, (v & 255) / 255.0);
        return (0.06, 0.46, 0.43);
    }

    private static readonly (double, double, double) Ink = (0.12, 0.13, 0.15), Muted = (0.42, 0.45, 0.5), Line = (0.85, 0.86, 0.88), White = (1, 1, 1);

    /// <summary>The cards of the given units as one PDF (a page each).</summary>
    public static async Task<byte[]> PdfAsync(IPluginContext ctx, IReadOnlyList<Unit> units, string format, string locale, bool english, CancellationToken ct)
    {
        var pdf = new PdfWriter { Title = units.Count == 1 ? "Guest Guide · " + units[0].Name : "Guest Guide" };
        var logo = await LogoAsync(ctx, pdf, ct);
        var store = new GuideStore(ctx.Data);
        var texts = await store.TextsAsync(locale, ct);
        var second = english && locale != "en" ? "en" : null;   // a line in English under the card language ("Scan for …")
        foreach (var raw in units)
        {
            var u = texts.For(raw, locale);
            if (format == FormatTent) Tent(ctx, pdf, logo, u, locale, second);
            else Card(ctx, pdf, logo, u, locale, second);
        }
        return pdf.ToBytes();
    }

    private sealed record Logo(int Number, double Width, double Height);

    private static async Task<Logo?> LogoAsync(IPluginContext ctx, PdfWriter pdf, CancellationToken ct)
    {
        string url;
        try { url = ctx.Site.LogoUrl ?? ""; } catch (MissingMethodException) { url = ""; }
        if (url.Length == 0) return null;
        var img = await ctx.Site.LoadImageAsync(url, 600, ct);
        if (img is null || img.Width <= 0 || img.Height <= 0) return null;
        return new Logo(pdf.AddImage(img.Jpeg, img.Width, img.Height), img.Width, img.Height);
    }

    private static string L(string locale, string key) => GuideStrings.Text(locale, key);

    /// <summary>An A6 card: the site's band on top, the unit's name, the big code, the address, and (when the unit wants it) the Wi-Fi with its own code.</summary>
    private static void Card(IPluginContext ctx, PdfWriter pdf, Logo? logo, Unit u, string locale, string? second)
    {
        var page = pdf.AddPage(A6W, A6H);
        var accent = Color(ctx);
        const double m = 20;
        Band(ctx, page, logo, 0, 0, A6W, 62, accent);
        var y = 90.0;
        page.TextCenter(A6W / 2, y, L(locale, "guestguide.card.kicker").ToUpperInvariant(), 8.5, PdfWriter.Bold, accent);
        y += 20;
        foreach (var line in PdfWriter.Wrap(u.Name, A6W - 2 * m, 18, PdfWriter.Bold, 2)) { page.TextCenter(A6W / 2, y, line, 18, PdfWriter.Bold, Ink); y += 21; }
        var wifi = u.WifiQr && u.WifiName.Length > 0;
        var size = wifi ? 150.0 : 186.0;
        var top = y - 6;
        page.RoundBox((A6W - size) / 2 - 6, top - 6, size + 12, size + 12, 10, Line, fill: false, line: 0.8);
        page.Qr(QrCode.Encode(CardUrl(ctx, u, locale)), (A6W - size) / 2, top, size);
        y = top + size + 22;
        page.TextCenter(A6W / 2, y, L(locale, "guestguide.card.scan"), 10, PdfWriter.Bold, Ink);
        if (second is not null) { y += 12; page.TextCenter(A6W / 2, y, L(second, "guestguide.card.scan"), 8, PdfWriter.Regular, Muted); }
        y += 13;
        page.TextCenter(A6W / 2, y, Fit(ShownUrl(ctx, u, locale), A6W - 2 * m, 8), 8, PdfWriter.Regular, Muted);
        if (wifi) WifiBox(page, u, locale, second, m, A6H - m - 74, A6W - 2 * m, 74, accent);
    }

    /// <summary>A tent card: A4 landscape, fold line in the middle; the front in the lower half, the same again upside down in the upper half.</summary>
    private static void Tent(IPluginContext ctx, PdfWriter pdf, Logo? logo, Unit u, string locale, string? second)
    {
        var page = pdf.AddPage(A4W, A4H);
        var half = A4H / 2;
        page.Turned(0, 0, A4W, half, () => TentSide(ctx, page, logo, u, locale, second, 0));
        TentSide(ctx, page, logo, u, locale, second, half);
        page.Line(0, half, A4W, half, 0.5, Line, dashed: true);
    }

    private static void TentSide(IPluginContext ctx, PdfPage page, Logo? logo, Unit u, string locale, string? second, double top)
    {
        var accent = Color(ctx);
        const double m = 28;
        Band(ctx, page, logo, 0, top, A4W, 54, accent);
        var size = 190.0;
        var qrTop = top + 54 + (A4H / 2 - 54 - size) / 2;
        page.RoundBox(m - 6, qrTop - 6, size + 12, size + 12, 10, Line, fill: false, line: 0.8);
        page.Qr(QrCode.Encode(CardUrl(ctx, u, locale)), m, qrTop, size);
        var x = m + size + 34;
        var width = A4W - x - m;
        var y = top + 92;
        page.Text(x, y, L(locale, "guestguide.card.kicker").ToUpperInvariant(), 10, PdfWriter.Bold, accent);
        y += 30;
        foreach (var line in PdfWriter.Wrap(u.Name, width, 28, PdfWriter.Bold, 2)) { page.Text(x, y, line, 28, PdfWriter.Bold, Ink); y += 32; }
        y += 4;
        page.Text(x, y, L(locale, "guestguide.card.scan"), 13, PdfWriter.Bold, Ink);
        if (second is not null) { y += 16; page.Text(x, y, L(second, "guestguide.card.scan"), 10, PdfWriter.Regular, Muted); }
        y += 16;
        page.Text(x, y, Fit(ShownUrl(ctx, u, locale), width, 10), 10, PdfWriter.Regular, Muted);
        if (u.WifiQr && u.WifiName.Length > 0) WifiBox(page, u, locale, second, x, top + A4H / 2 - 24 - 74, Math.Min(width, 380), 74, accent);
    }

    /// <summary>The coloured band with the site's logo (or name) on a white plate.</summary>
    private static void Band(IPluginContext ctx, PdfPage page, Logo? logo, double x, double top, double width, double height, (double, double, double) accent)
    {
        page.Box(x, top, width, height, accent);
        if (logo is not null)
        {
            var h = height - 22;
            var w = logo.Width / logo.Height * h;
            if (w > width * 0.6) { w = width * 0.6; h = logo.Height / logo.Width * w; }
            page.RoundBox(x + width / 2 - w / 2 - 8, top + (height - h) / 2 - 5, w + 16, h + 10, 6, White, fill: true);
            page.Image(logo.Number, x + width / 2 - w / 2, top + (height - h) / 2, w, h);
        }
        else page.TextCenter(x + width / 2, top + height / 2 + 6, Fit(ctx.Site.Name, width - 30, 16, PdfWriter.Bold), 16, PdfWriter.Bold, White);
    }

    /// <summary>The Wi-Fi: a small code that joins the network, name and password beside it. The card lies in the apartment — that is what it is for.</summary>
    private static void WifiBox(PdfPage page, Unit u, string locale, string? second, double x, double top, double width, double height, (double, double, double) accent)
    {
        page.RoundBox(x, top, width, height, 10, (0.96, 0.97, 0.97), fill: true);
        var size = height - 14;
        try { page.Qr(QrCode.Encode(GuideText.WifiPayload(u.WifiName, u.WifiPass)), x + 7, top + 7, size); }
        catch (ArgumentException) { size = 0; }
        var tx = x + 7 + size + 12;
        var tw = width - (tx - x) - 10;
        var label = L(locale, "guestguide.card.wifi") + (second is null || L(second, "guestguide.card.wifi") == L(locale, "guestguide.card.wifi") ? "" : " · " + L(second, "guestguide.card.wifi"));
        page.Text(tx, top + 20, Fit(label, tw, 8), 8, PdfWriter.Bold, accent);
        page.Text(tx, top + 38, Fit(u.WifiName, tw, 12, PdfWriter.Bold), 12, PdfWriter.Bold, Ink);
        if (u.WifiPass.Length > 0)
        {
            page.Text(tx, top + 52, L(locale, "guestguide.card.password"), 7.5, PdfWriter.Regular, Muted);
            page.Text(tx, top + 64, Fit(u.WifiPass, tw, 11, PdfWriter.Bold), 11, PdfWriter.Bold, Ink);
        }
    }

    private static string Fit(string text, double width, double size, int font = PdfWriter.Regular)
    {
        if (PdfWriter.Width(text, size, font) <= width) return text;
        var t = text;
        while (t.Length > 1 && PdfWriter.Width(t + "…", size, font) > width) t = t[..^1];
        return t + "…";
    }
}
