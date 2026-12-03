using System.Globalization;
using System.Net;
using System.Text;

namespace MatCMS.Plugin.Ablage;

/// <summary>Small pure helpers: encoding, keywords, names, sizes, dates — and the list of file types the store accepts.</summary>
public static class AblageText
{
    public static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static string I(long n) => n.ToString(CultureInfo.InvariantCulture);

    public static bool En(IPluginContext ctx) => ctx.Locale.StartsWith("en", StringComparison.OrdinalIgnoreCase);

    /// <summary>Keywords (and roles) as typed: split on commas, trimmed, no doubles (case ignored), at most 40 characters each, never a comma inside.</summary>
    public static IReadOnlyList<string> SplitTags(string? csv)
    {
        var list = new List<string>();
        foreach (var part in (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var t = part.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (t.Length > 40) t = t[..40].Trim();
            if (t.Length > 0 && !list.Contains(t, StringComparer.OrdinalIgnoreCase)) list.Add(t);
        }
        return list;
    }

    public static string JoinTags(IEnumerable<string> tags) => string.Join(", ", tags);

    /// <summary>A member's name to show and keep in the log: the display name, never the e-mail address ("Mitglied 17" without a name).</summary>
    public static string MemberName(PluginMember m)
    {
        var n = (m.DisplayName ?? "").Trim();
        if (n.Length == 0 || n.Contains('@')) n = (m.Username ?? "").Contains('@') ? "" : (m.Username ?? "").Trim();
        return n.Length > 0 ? n : "Mitglied " + I(m.Id);
    }

    /// <summary>A line of text from a form: one line, trimmed, at most <paramref name="max"/> characters.</summary>
    public static string Line(string? s, int max = 200)
    {
        var t = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        return t.Length > max ? t[..max].Trim() : t;
    }

    public static string Para(string? s, int max = 2000)
    {
        var t = (s ?? "").Replace("\r\n", "\n").Trim();
        return t.Length > max ? t[..max].Trim() : t;
    }

    public static string Size(IPluginContext ctx, long bytes)
    {
        string s = bytes >= 1024 * 1024
            ? (bytes / 1024d / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " MB"
            : Math.Max(1, (bytes + 1023) / 1024).ToString(CultureInfo.InvariantCulture) + " KB";
        return En(ctx) ? s : s.Replace('.', ',');
    }

    /// <summary>Times are shown in German time; the image runs with invariant globalization, so dates are written by hand.</summary>
    private static readonly TimeZoneInfo Zone = FindZone();

    private static TimeZoneInfo FindZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"); }
        catch { try { return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time"); } catch { return TimeZoneInfo.Utc; } }
    }

    public static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    private static readonly string[] MonthsEn = { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };

    /// <summary>"03.12.2026, 14:05" / "3 Dec 2026, 14:05".</summary>
    public static string Stamp(IPluginContext ctx, DateTime? utc)
    {
        if (utc is not DateTime u) return "";
        var d = Local(u);
        return En(ctx)
            ? d.Day.ToString(CultureInfo.InvariantCulture) + " " + MonthsEn[d.Month - 1] + " " + d.Year.ToString(CultureInfo.InvariantCulture) + ", " + d.ToString("HH:mm", CultureInfo.InvariantCulture)
            : d.ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Only the day.</summary>
    public static string Day(IPluginContext ctx, DateTime? utc)
    {
        if (utc is not DateTime u) return "";
        var d = Local(u);
        return En(ctx)
            ? d.Day.ToString(CultureInfo.InvariantCulture) + " " + MonthsEn[d.Month - 1] + " " + d.Year.ToString(CultureInfo.InvariantCulture)
            : d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    }

    // ---- file types ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// What may be stored, by extension, with the type it is served as. Never HTML, SVG or scripts: a file may be shown in the browser, on the site's own
    /// address. Office files and archives are always a download.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".webp"] = "image/webp", [".gif"] = "image/gif",
        [".doc"] = "application/msword", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint", [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".odt"] = "application/vnd.oasis.opendocument.text", [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
        [".odp"] = "application/vnd.oasis.opendocument.presentation",
        [".txt"] = "text/plain; charset=utf-8", [".csv"] = "text/csv; charset=utf-8", [".md"] = "text/markdown; charset=utf-8",
        [".zip"] = "application/zip"
    };

    /// <summary>The extensions as an <c>accept</c> attribute.</summary>
    public static string Accept => string.Join(",", Types.Keys);

    public static bool IsImage(string ext) => ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif";

    /// <summary>Shown in the browser (preview): PDF and pictures. Everything else is a download.</summary>
    public static bool Inline(string ext) => ext == ".pdf" || IsImage(ext);

    /// <summary>The extension of a file name, lower case, when it is allowed; "" otherwise.</summary>
    public static string AllowedExt(string? fileName)
    {
        var ext = System.IO.Path.GetExtension(fileName ?? "").ToLowerInvariant();
        return Types.ContainsKey(ext) ? ext : "";
    }

    public static string TypeOf(string ext) => Types.TryGetValue(ext, out var t) ? t : "application/octet-stream";

    /// <summary>
    /// Does the start of the content fit the extension? A renamed script is no picture and no PDF. Office files are zip containers (OOXML/ODF) or the old
    /// compound format; text is anything without a NUL byte in its start.
    /// </summary>
    public static bool LooksLike(string ext, ReadOnlySpan<byte> b)
    {
        static bool Zip(ReadOnlySpan<byte> x) => x.Length >= 4 && x[0] == 0x50 && x[1] == 0x4B && (x[2] == 3 || x[2] == 5 || x[2] == 7) ;
        static bool Ole(ReadOnlySpan<byte> x) => x.Length >= 8 && x[0] == 0xD0 && x[1] == 0xCF && x[2] == 0x11 && x[3] == 0xE0 && x[4] == 0xA1 && x[5] == 0xB1 && x[6] == 0x1A && x[7] == 0xE1;
        return ext switch
        {
            ".pdf" => b.Length >= 5 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46 && b[4] == 0x2D,
            ".jpg" or ".jpeg" => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF,
            ".png" => b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A,
            ".gif" => b.Length >= 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38,
            ".webp" => b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50,
            ".docx" or ".xlsx" or ".pptx" or ".odt" or ".ods" or ".odp" or ".zip" => Zip(b),
            ".doc" or ".xls" or ".ppt" => Ole(b),
            ".txt" or ".csv" or ".md" => !b.Contains((byte)0),
            _ => false
        };
    }

    /// <summary>A file name to keep: the last part of what the browser sent, without control characters and path separators, at most 120 characters,
    /// keeping its extension. "" when nothing is left.</summary>
    public static string CleanName(string? name)
    {
        var raw = (name ?? "").Replace('\\', '/');
        raw = raw[(raw.LastIndexOf('/') + 1)..];
        var sb = new StringBuilder();
        foreach (var ch in raw.Normalize(NormalizationForm.FormC))
            if (!char.IsControl(ch) && ch is not ('"' or '<' or '>' or '|' or ':' or '*' or '?')) sb.Append(ch);
        var s = sb.ToString().Trim().Trim('.').Trim();
        if (s.Length <= 120) return s;
        var ext = System.IO.Path.GetExtension(s);
        return s[..(120 - ext.Length)].Trim() + ext;
    }

    /// <summary>The name with another extension (a new version of another type: "Protokoll.docx" → "Protokoll.pdf").</summary>
    public static string WithExt(string name, string ext)
    {
        var cur = System.IO.Path.GetExtension(name);
        return (cur.Length > 0 ? name[..^cur.Length] : name) + ext;
    }

    /// <summary>A Content-Disposition value: an ASCII fallback plus the exact name as RFC 5987.</summary>
    public static string Disposition(bool inline, string name)
    {
        var ascii = new StringBuilder();
        foreach (var ch in name) ascii.Append(ch is >= ' ' and < (char)127 && ch is not ('"' or '\\' or ';') ? ch : '_');
        return (inline ? "inline" : "attachment") + "; filename=\"" + ascii + "\"; filename*=UTF-8''" + Uri.EscapeDataString(name);
    }

    /// <summary>The Tabler icon of a file type.</summary>
    public static string Icon(string ext) => ext switch
    {
        ".pdf" => "ti-file-type-pdf",
        ".doc" or ".docx" or ".odt" => "ti-file-type-doc",
        ".xls" or ".xlsx" or ".ods" or ".csv" => "ti-file-spreadsheet",
        ".ppt" or ".pptx" or ".odp" => "ti-presentation",
        ".zip" => "ti-file-zip",
        ".txt" or ".md" => "ti-file-text",
        _ when IsImage(ext) => "ti-photo",
        _ => "ti-file"
    };
}
