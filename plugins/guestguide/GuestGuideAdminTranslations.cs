using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>Back office: what is missing in which language, and the dashboard tile (GuideAdmin).</summary>
public static partial class GuideAdmin
{
    // ---- translations -----------------------------------------------------------------------------------------------

    public static async Task<PluginResult> TranslationsAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var def = GuideView.DefaultLocale(ctx);
        var others = (await GuideChoices.LanguagesAsync(ctx, ct)).Where(l => l != def).ToList();
        if (others.Count == 0)
            return PluginResult.Page(Ui.Stack(Ui.Empty(ctx.T("guestguide.admin.oneLanguage")),
                Ui.Button(ctx.T("guestguide.admin.languages"), Section + "/languages", UiButtonKind.Ghost, "ti-world")), ctx.T("guestguide.admin.translations"));
        var texts = await store.TextsAsync(null, ct);
        var units = await store.UnitsAsync(ct);
        var sections = await store.SectionsAsync(ct);
        var entries = await store.AllEntriesAsync(ct);
        var rows = new List<UiTableRow>();
        void Check(string kind, long id, string label, string url, IReadOnlyDictionary<string, string> filled)
        {
            var missing = others.Where(l => filled.Where(f => f.Value.Trim().Length > 0).Any(f => !texts.Has(kind, id, l, f.Key))).ToList();
            if (missing.Count == 0) return;
            rows.Add(Ui.RowFor(label, Ui.Link(label, url), Ui.Text(ctx.T("guestguide.admin.kind." + kind)) with { Inline = true },
                Ui.Inline(missing.Select(l => (UiNode)Ui.Button(GuideLanguages.Name(l), url + "?lang=" + l, UiButtonKind.Ghost, "ti-language", small: true)).ToArray())));
        }
        foreach (var u in units)
            Check("unit", u.Id, u.Name, UnitUrl(u.Id), new Dictionary<string, string> { ["name"] = u.Name, ["summary"] = u.Summary, ["checkout_notes"] = u.CheckoutNotes, ["appliances"] = u.Appliances, ["access"] = u.Access, ["ob_travel"] = u.ObTravel, ["ob_checkin"] = u.ObCheckin, ["ob_keys"] = u.ObKeys });
        foreach (var s in sections)
            Check("section", s.Id, GuidePublic.TitleOf(ctx, s), SectionUrl(s.Id), new Dictionary<string, string> { ["title"] = s.Title, ["intro"] = s.Intro, ["body"] = s.Body });
        foreach (var e in entries)
            Check("entry", e.Id, e.Name, EntryUrl(e.Id), new Dictionary<string, string>
            {
                ["name"] = e.Name, ["text"] = e.Text, ["category"] = e.Category, ["hours"] = e.Hours, ["distance"] = e.Distance, ["discount"] = e.Discount
            });
        var table = Ui.Table(new[] { Ui.Column(ctx.T("guestguide.field.name")), Ui.Column(ctx.T("guestguide.field.kind")), Ui.Column(ctx.T("guestguide.admin.missingIn"), actions: true) },
            rows, searchPlaceholder: rows.Count > 10 ? ctx.T("guestguide.admin.search") : null, pageSize: 50, emptyText: ctx.T("guestguide.admin.allTranslated"));
        return PluginResult.Page(Ui.Stack(Ui.PageHead(ctx.T("guestguide.admin.translationsHelp", GuideLanguages.Name(def)), null), table), ctx.T("guestguide.admin.translations"));
    }

    // ---- dashboard ------------------------------------------------------------------------------------------------------

    public static async Task<UiStat?> TileAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var units = await store.Units.CountAsync(DataQuery.Everything.Eq("active", 1L), ct);
        var sections = await store.Sections.CountAsync(DataQuery.Everything.Eq("active", 1L), ct);
        return Ui.Stat(ctx.T("guestguide.tile"), I(units), ctx.T("guestguide.tileSections", sections), href: Section + "/units");
    }
}
