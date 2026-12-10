using System.Globalization;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The NAME of a language in the back office ("Deutsch", "Kroatisch" / "German", "Croatian"), never its code. A table of our own: the image runs with
/// invariant globalization, where <c>CultureInfo("hr").DisplayName</c> gives no real name. A language not in the table shows its code in capitals.
/// </summary>
public static class GuideLanguages
{
    private static readonly Dictionary<string, (string De, string En)> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["de"] = ("Deutsch", "German"), ["en"] = ("Englisch", "English"), ["hr"] = ("Kroatisch", "Croatian"), ["sk"] = ("Slowakisch", "Slovak"),
        ["es"] = ("Spanisch", "Spanish"), ["it"] = ("Italienisch", "Italian"), ["fr"] = ("Französisch", "French"), ["nl"] = ("Niederländisch", "Dutch"),
        ["pl"] = ("Polnisch", "Polish"), ["cs"] = ("Tschechisch", "Czech"), ["sl"] = ("Slowenisch", "Slovenian"), ["hu"] = ("Ungarisch", "Hungarian"),
        ["pt"] = ("Portugiesisch", "Portuguese"), ["da"] = ("Dänisch", "Danish"), ["sv"] = ("Schwedisch", "Swedish"), ["nb"] = ("Norwegisch", "Norwegian"),
        ["no"] = ("Norwegisch", "Norwegian"), ["fi"] = ("Finnisch", "Finnish"), ["ro"] = ("Rumänisch", "Romanian"), ["bg"] = ("Bulgarisch", "Bulgarian"),
        ["el"] = ("Griechisch", "Greek"), ["ru"] = ("Russisch", "Russian"), ["uk"] = ("Ukrainisch", "Ukrainian"), ["tr"] = ("Türkisch", "Turkish"),
        ["sr"] = ("Serbisch", "Serbian"), ["bs"] = ("Bosnisch", "Bosnian"), ["sq"] = ("Albanisch", "Albanian"), ["lt"] = ("Litauisch", "Lithuanian"),
        ["lv"] = ("Lettisch", "Latvian"), ["et"] = ("Estnisch", "Estonian"), ["ja"] = ("Japanisch", "Japanese"), ["zh"] = ("Chinesisch", "Chinese"),
        ["ar"] = ("Arabisch", "Arabic"), ["he"] = ("Hebräisch", "Hebrew")
    };

    /// <summary>The language's name in <paramref name="adminLang"/> (German for "de", English otherwise); an unknown code stays the code, in capitals.</summary>
    public static string Name(string? code, string adminLang)
    {
        var c = (code ?? "").Trim();
        var key = c.Split('-')[0];
        if (!Names.TryGetValue(key, out var n)) return c.ToUpperInvariant();
        return adminLang == "de" ? n.De : n.En;
    }

    /// <summary>
    /// The back office's own language: the admin reads it in German or English. By the culture's NAME — under invariant globalization the name stays,
    /// while <c>TwoLetterISOLanguageName</c> is the invariant culture's.
    /// </summary>
    public static string AdminLang => CultureInfo.CurrentUICulture.Name.StartsWith("de", StringComparison.OrdinalIgnoreCase) ? "de" : "en";

    /// <summary>The name in the language the admin reads right now.</summary>
    public static string Name(string? code) => Name(code, AdminLang);
}
