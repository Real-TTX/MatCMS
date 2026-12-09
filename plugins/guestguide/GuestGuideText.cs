using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>Small pure helpers: encoding, numbers, slugs, safe addresses and the guide's own little text format.</summary>
public static class GuideText
{
    public static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
    public static string I(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>One line, trimmed and cut to <paramref name="max"/> characters (no line breaks).</summary>
    public static string Line(string? s, int max) =>
        Clip((s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim(), max);

    /// <summary>A text with its line breaks (normalised to \n), trimmed and cut to <paramref name="max"/> characters.</summary>
    public static string Clip(string? s, int max)
    {
        var t = (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return t.Length <= max ? t : t[..max];
    }

    /// <summary>An address part: lower case latin letters, digits and dashes; accents are dropped (Šogi → sogi, Ruža → ruza).</summary>
    public static string Slug(string? text)
    {
        var sb = new StringBuilder();
        foreach (var ch in Plain(text ?? "").ToLowerInvariant())
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            if (sb.Length >= 60) break;
        }
        return sb.ToString().Trim('-');
    }

    /// <summary>
    /// The text without its accents (for slugs and for the PDF, whose fonts know only Western European letters). A table of its own, NOT
    /// <c>Normalize(FormD)</c>: the image runs with invariant globalization, where normalisation leaves "č" alone — "Šogi Ruža" became "ogi-ru-a".
    /// </summary>
    public static string Plain(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch < 128) sb.Append(ch);
            else if (Folds.TryGetValue(ch, out var plain)) sb.Append(plain);
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    private static Dictionary<char, string>? _folds;

    private static Dictionary<char, string> Folds => _folds ??= BuildFolds();

    private static Dictionary<char, string> BuildFolds()
    {
        var map = new Dictionary<char, string>();
        foreach (var (letters, plain) in new[]
                 {
                     ("ÀÁÂÃÄÅĀĂĄ", "A"), ("àáâãäåāăą", "a"), ("ÇĆĈĊČ", "C"), ("çćĉċč", "c"), ("ĎĐ", "D"), ("ďđ", "d"), ("ÈÉÊËĒĔĖĘĚ", "E"), ("èéêëēĕėęě", "e"),
                     ("ĜĞĠĢ", "G"), ("ĝğġģ", "g"), ("ĤĦ", "H"), ("ĥħ", "h"), ("ÌÍÎÏĨĪĬĮİ", "I"), ("ìíîïĩīĭįı", "i"), ("Ĵ", "J"), ("ĵ", "j"), ("Ķ", "K"), ("ķ", "k"),
                     ("ĹĻĽĿŁ", "L"), ("ĺļľŀł", "l"), ("ÑŃŅŇ", "N"), ("ñńņň", "n"), ("ÒÓÔÕÖØŌŎŐ", "O"), ("òóôõöøōŏő", "o"), ("ŔŖŘ", "R"), ("ŕŗř", "r"),
                     ("ŚŜŞŠȘ", "S"), ("śŝşšș", "s"), ("ŢŤŦȚ", "T"), ("ţťŧț", "t"), ("ÙÚÛÜŨŪŬŮŰŲ", "U"), ("ùúûüũūŭůűų", "u"), ("Ŵ", "W"), ("ŵ", "w"),
                     ("ÝŸŶ", "Y"), ("ýÿŷ", "y"), ("ŹŻŽ", "Z"), ("źżž", "z"), ("Æ", "AE"), ("æ", "ae"), ("Œ", "OE"), ("œ", "oe"), ("ß", "ss"), ("Þ", "Th"), ("þ", "th")
                 })
            foreach (var c in letters) map[c] = plain;
        return map;
    }

    /// <summary>A fresh random key for a QR link: 10 characters without look-alikes (no 0/O, 1/l/I).</summary>
    public static string NewKey()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        Span<byte> bytes = stackalloc byte[10];
        RandomNumberGenerator.Fill(bytes);
        var sb = new StringBuilder(10);
        foreach (var b in bytes) sb.Append(alphabet[b % alphabet.Length]);
        return sb.ToString();
    }

    /// <summary>What the guest's browser keeps for a key: a hash, never the key itself — a new key makes every old cookie worthless.</summary>
    public static string Fingerprint(long unitId, string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("guestguide:" + I(unitId) + ":" + key)))[..32].ToLowerInvariant();

    public static bool SameText(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    // ---- addresses --------------------------------------------------------------------------------------------------

    /// <summary>An address a link may go to: https, a local path (not <c>//</c>), mailto: or tel:. Anything else is dropped.</summary>
    public static string SafeUrl(string? url)
    {
        var u = (url ?? "").Trim();
        if (u.Length == 0 || u.Length > 1000 || u.Any(char.IsControl)) return "";
        if (u.StartsWith('/') && !u.StartsWith("//") && !u.StartsWith("/\\")) return u;
        if (u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || u.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) return u;
        return Uri.TryCreate(u, UriKind.Absolute, out var abs) && abs.Scheme == Uri.UriSchemeHttps && abs.Host.Length > 0 ? abs.ToString() : "";
    }

    /// <summary>An address for CSS <c>url('…')</c>: quotes, brackets and backslashes escaped, so it cannot end the url() and write CSS of its own.</summary>
    public static string CssUrl(string url) =>
        url.Replace("\\", "%5C").Replace("'", "%27").Replace("\"", "%22").Replace("(", "%28").Replace(")", "%29").Replace("\n", "").Replace("\r", "");

    /// <summary>A picture's address: the media library (<c>/uploads/…</c>) or https.</summary>
    public static string SafeImage(string? url)
    {
        var u = SafeUrl(url);
        return u.StartsWith("/uploads/", StringComparison.Ordinal) || u.StartsWith("https://", StringComparison.Ordinal) ? u : "";
    }

    /// <summary>The digits of a phone number with a leading + kept (<c>+385 91 234 567</c> → <c>+38591234567</c>); "" when there are fewer than 3.</summary>
    public static string PhoneDigits(string? phone)
    {
        var p = (phone ?? "").Trim();
        var sb = new StringBuilder();
        if (p.StartsWith('+')) sb.Append('+');
        else if (p.StartsWith("00")) { sb.Append('+'); p = p[2..]; }
        foreach (var ch in p) if (ch is >= '0' and <= '9') sb.Append(ch);
        return sb.ToString().TrimStart('+').Length >= 3 ? sb.ToString() : "";
    }

    public static string TelUrl(string? phone) => PhoneDigits(phone) is { Length: > 0 } d ? "tel:" + d : "";

    /// <summary>A WhatsApp chat (<c>https://wa.me/{number}</c>, without + or leading zeros) — only for a number with a country code.</summary>
    public static string WhatsappUrl(string? phone)
    {
        var d = PhoneDigits(phone);
        return d.StartsWith('+') && d.Length >= 8 ? "https://wa.me/" + d[1..] : "";
    }

    /// <summary>The map link of an address: the one typed, else a Google Maps search for the address (a link — never an embedded map).</summary>
    public static string MapUrl(string? mapUrl, string? address)
    {
        if (SafeUrl(mapUrl) is { Length: > 0 } own && own.StartsWith("https://", StringComparison.Ordinal)) return own;
        var a = (address ?? "").Trim();
        return a.Length == 0 ? "" : "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(a.Replace('\n', ' '));
    }

    /// <summary>The Wi-Fi QR payload phones understand (<c>WIFI:T:WPA;S:…;P:…;;</c>), special characters escaped.</summary>
    public static string WifiPayload(string ssid, string password)
    {
        static string E(string s) => new(s.SelectMany(c => c is '\\' or ';' or ',' or ':' or '"' ? new[] { '\\', c } : new[] { c }).ToArray());
        return password.Length == 0 ? $"WIFI:T:nopass;S:{E(ssid)};;" : $"WIFI:T:WPA;S:{E(ssid)};P:{E(password)};;";
    }

    // ---- the guide's text format ------------------------------------------------------------------------------------

    /// <summary>
    /// The little text format of the guide's free texts: paragraphs (an empty line), lists (lines starting with <c>- </c> or <c>• </c>), <c>**bold**</c>
    /// and links <c>[text](address)</c> to https, tel:, mailto: and local addresses. EVERYTHING is encoded first; only the tags written here come out. One
    /// pass over the text, no regular expressions (nothing a long input could make slow).
    /// </summary>
    public static string Render(string? text)
    {
        var t = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (t.Length == 0) return "";
        var sb = new StringBuilder();
        var para = new List<string>();
        var list = new List<string>();
        void FlushPara()
        {
            if (para.Count == 0) return;
            sb.Append("<p>").Append(string.Join("<br>", para.Select(Inline))).Append("</p>");
            para.Clear();
        }
        void FlushList()
        {
            if (list.Count == 0) return;
            sb.Append("<ul>");
            foreach (var item in list) sb.Append("<li>").Append(Inline(item)).Append("</li>");
            sb.Append("</ul>");
            list.Clear();
        }
        foreach (var raw in t.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { FlushPara(); FlushList(); continue; }
            if (line.StartsWith("- ") || line.StartsWith("• ") || line.StartsWith("* ")) { FlushPara(); list.Add(line[2..].Trim()); continue; }
            FlushList();
            para.Add(line);
        }
        FlushPara();
        FlushList();
        return sb.ToString();
    }

    /// <summary>The same text as plain words (for a preview line and the PDF): markers removed, links as their text.</summary>
    public static string PlainText(string? text)
    {
        var sb = new StringBuilder();
        foreach (var line in (text ?? "").Replace("\r", "").Split('\n'))
        {
            var l = line.Trim();
            if (l.StartsWith("- ") || l.StartsWith("• ") || l.StartsWith("* ")) l = "• " + l[2..].Trim();
            sb.Append(StripInline(l)).Append('\n');
        }
        return sb.ToString().Trim();
    }

    private static string StripInline(string s)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < s.Length)
        {
            if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '*') { i += 2; continue; }
            if (s[i] == '[' && LinkAt(s, i) is { } link) { sb.Append(link.Text); i = link.End; continue; }
            sb.Append(s[i++]);
        }
        return sb.ToString();
    }

    /// <summary>One line: bold and links, everything else encoded.</summary>
    private static string Inline(string s)
    {
        var sb = new StringBuilder();
        var bold = false;
        var i = 0;
        while (i < s.Length)
        {
            if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '*')
            {
                // open only when a closing pair follows; close what is open
                if (bold) { sb.Append("</strong>"); bold = false; i += 2; continue; }
                if (s.IndexOf("**", i + 2, StringComparison.Ordinal) > i + 2) { sb.Append("<strong>"); bold = true; i += 2; continue; }
            }
            if (s[i] == '[' && LinkAt(s, i) is { } link)
            {
                var url = SafeUrl(link.Url);
                if (url.Length > 0)
                {
                    var external = url.StartsWith("https://", StringComparison.Ordinal);
                    sb.Append("<a href=\"").Append(H(url)).Append('"').Append(external ? " target=\"_blank\" rel=\"noopener\"" : "").Append('>').Append(H(link.Text)).Append("</a>");
                }
                else sb.Append(H(link.Text));
                i = link.End;
                continue;
            }
            sb.Append(H(s[i].ToString()));
            i++;
        }
        if (bold) sb.Append("</strong>");
        return sb.ToString();
    }

    /// <summary><c>[text](url)</c> starting at <paramref name="at"/>: the text, the address and the index after it; null when it is not one.</summary>
    private static (string Text, string Url, int End)? LinkAt(string s, int at)
    {
        var close = s.IndexOf(']', at + 1);
        if (close < 0 || close + 1 >= s.Length || s[close + 1] != '(') return null;
        var end = s.IndexOf(')', close + 2);
        if (end < 0) return null;
        var text = s.Substring(at + 1, close - at - 1);
        if (text.Length == 0 || text.Contains('[')) return null;
        return (text, s.Substring(close + 2, end - close - 2), end + 1);
    }
}
