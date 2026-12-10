using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The back office (Admin → Gästemappe). The section's own menu in four groups — content (units, sections, translations), guests (personal links,
/// onboarding), on site (Wi-Fi and access, printing the cards) and the settings (one page per group, plus the languages). Every editor is ONE form in
/// the toolkit's two columns: what the thing IS on the left in cards (general, stay, Wi-Fi and access, onboarding …), how it is shown on the right
/// (status, address, the units it is for, its QR card). Every choice that used to be silent is a field of its own (GuideChoices). A form for another
/// language than the default shows only the translated fields, with the default language's text as the placeholder.
/// </summary>
public static partial class GuideAdmin
{
    public const string Section = "/admin/p/guestguide";
    public static string UnitUrl(long id) => Section + "/units/" + I(id);
    public static string SectionUrl(long id) => Section + "/sections/" + I(id);
    public static string EntryUrl(long id) => Section + "/entries/" + I(id);
    private static string SettingsUrl(string group) => "_settings?group=" + Uri.EscapeDataString(group);


    private static long Id(IPluginContext ctx) => long.TryParse(ctx.Request.R("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    /// <summary>The language a form edits: <c>?lang=</c> when the guide is offered in it, else the default language.</summary>
    private static (string Lang, string Default, bool IsDefault) Language(IPluginContext ctx, IReadOnlyList<string> langs)
    {
        var def = GuideView.DefaultLocale(ctx);
        var wanted = ctx.Request.IsPost ? ctx.Request.F("lang") : ctx.Request.Q("lang");
        var lang = langs.Contains(wanted) ? wanted : def;
        return (lang, def, lang == def);
    }

    private static UiNode? LanguageTabs(IPluginContext ctx, IReadOnlyList<string> langs, string baseUrl, string lang, string def)
    {
        if (langs.Count < 2) return null;
        return Ui.Tabs(langs.Select(l => Ui.Tab(GuideLanguages.Name(l) + (l == def ? " · " + ctx.T("guestguide.admin.defaultLang") : ""),
            baseUrl + (l == def ? "" : "?lang=" + l), l == lang)).ToArray());
    }

    private static Dictionary<string, string> Posted(IPluginContext ctx, IEnumerable<string> names, params string[] checkboxes)
    {
        var values = new Dictionary<string, string>();
        foreach (var n in names)
            if (checkboxes.Contains(n)) values[n] = On(ctx.Request.F(n)) ? "1" : "0";
            else if (ctx.Request.Form.ContainsKey(n)) values[n] = ctx.Request.F(n);
        return values;
    }

    private static bool On(string v) => GuideActions.On(v);

    private static UiOption[] Options(IPluginContext ctx, string prefix, IEnumerable<string> values) => values.Select(v => Ui.Option(v, ctx.T(prefix + v))).ToArray();

    // ---- "for which units": all, or the ones ticked ----------------------------------------------------------------------

    /// <summary>
    /// "Gilt für": all units (stored as an empty list, as before) or only the ones ticked — an explicit choice instead of "no box ticked = all". Only
    /// drawn when there is more than one unit.
    /// </summary>
    private static UiNode[] UnitChoice(IPluginContext ctx, IReadOnlyList<Unit> units, IReadOnlyList<long> chosen, string help)
    {
        if (units.Count < 2) return Array.Empty<UiNode>();
        return new UiNode[]
        {
            Ui.Select("for", ctx.T("guestguide.admin.forUnits"), chosen.Count == 0 ? "all" : "some",
                Ui.Option("all", ctx.T("guestguide.admin.forAll")), Ui.Option("some", ctx.T("guestguide.admin.forSome"))),
            new UiCheckList("units", ctx.T("guestguide.admin.chosenUnits"))
            {
                Options = units.Select(u => Ui.Option(I(u.Id), u.Name)).ToList(), Checked = chosen.Select(I).ToList(), Help = help
            }
        };
    }

    /// <summary>The units ticked in the check list (it posts <c>units~{position}</c>, by the order the list was drawn in).</summary>
    private static IEnumerable<Unit> Ticked(IPluginContext ctx, IReadOnlyList<Unit> units) =>
        units.Where((u, i) => On(ctx.Request.F("units~" + I(i))));

    /// <summary>The posted choice as the stored list ("" = all); null when "only these" was chosen without ticking one.</summary>
    private static string? PostedUnits(IPluginContext ctx, IReadOnlyList<Unit> units)
    {
        if (units.Count < 2 || ctx.Request.F("for") != "some") return "";
        var ids = GuideStore.IdList(Ticked(ctx, units).Select(u => u.Id));
        return ids.Length == 0 ? null : ids;
    }

    private static IReadOnlyList<long> ShownUnits(IPluginContext ctx, IReadOnlyList<Unit> units, bool fromPost, IReadOnlyList<long> stored) =>
        fromPost ? (ctx.Request.F("for") == "some" ? Ticked(ctx, units).Select(u => u.Id).ToList() : Array.Empty<long>()) : stored;

    private static UiNode FormatHelp(IPluginContext ctx) => Ui.Card(ctx.T("guestguide.admin.formatTitle"), Ui.Muted(ctx.T("guestguide.admin.formatHelp")));
}
