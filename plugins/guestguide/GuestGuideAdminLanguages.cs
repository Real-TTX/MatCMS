using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Back office: the languages the guide is offered in — the SITE's languages, kept in the table <c>options</c> (docs/guestguide-plugin.md §19) — and how
/// far each of them is translated, with the way to the texts still missing.
/// </summary>
public static partial class GuideAdmin
{
    /// <summary>Where the site's own languages are added (the core's settings, tab "Sprachen").</summary>
    private const string SiteLanguagesUrl = "/admin/settings?tab=languages";

    // ---- languages ------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> LanguagesAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var def = GuideView.DefaultLocale(ctx);
        var site = ctx.Site.Locales;
        if (ctx.Request.IsPost)
        {
            // every language of the site ticked = "all" (""), so a language the site adds later is offered at once, as before
            var chosen = site.Where(l => l == def || On(ctx.Request.F("lang_" + l))).ToList();
            await store.SetOptionAsync(GuideChoices.LanguagesOption, chosen.Count == site.Count ? "" : string.Join(",", chosen), ct);
            return PluginResult.Redirect(Section + "/languages", ctx.T("guestguide.admin.saved"));
        }
        var offered = await GuideChoices.LanguagesAsync(ctx, ct);
        var boxes = site.Select(l => (UiNode)(Ui.Checkbox("lang_" + l, GuideLanguages.Name(l) + (l == def ? " · " + ctx.T("guestguide.admin.defaultLang") : ""), offered.Contains(l))
            with { Disabled = l == def })).ToList();
        var form = Ui.Form(
            new UiNode?[] { Ui.Muted(ctx.T("guestguide.admin.languagesHelp", GuideLanguages.Name(def))) }
                .Concat(site.Count < 2 ? new UiNode?[] { Ui.Empty(ctx.T("guestguide.admin.oneLanguageSite")) } : boxes)
                .Append(site.Count < 2 ? null : Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"))))
                .ToArray()) with { Action = Section + "/languages" };
        // the list is the site's: a further language is added there, not here
        var card = Ui.Card(ctx.T("guestguide.admin.languagesCard"), form, Ui.Muted(ctx.T("guestguide.lang.siteLanguagesHint")),
            Ui.Button(ctx.T("guestguide.lang.siteLanguages"), SiteLanguagesUrl, UiButtonKind.Ghost, "ti-world", small: true));

        // how far each offered language is: complete, or the number of things still missing — with the way there
        var others = offered.Where(l => l != def).ToList();
        UiNode? state = null;
        if (others.Count > 0)
        {
            var open = await MissingCountsAsync(ctx, others, ct);
            state = Ui.Card(ctx.T("guestguide.lang.translationState"), Ui.Table(new[]
                {
                    Ui.Column(ctx.T("guestguide.lang.language")), Ui.Column(ctx.T("guestguide.lang.translationProgress")), Ui.Column("", actions: true)
                },
                others.Select(l => Ui.Row(Ui.Text(GuideLanguages.Name(l)) with { Inline = true },
                    open[l] == 0 ? Ui.Badge(ctx.T("guestguide.lang.complete"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.lang.textsMissing", open[l]), UiTone.Warning),
                    open[l] == 0 ? null : Ui.Button(ctx.T("guestguide.tr.translate"), Section + "/translations?lang=" + l, UiButtonKind.Ghost, small: true)))));
        }
        return PluginResult.Page(Ui.Columns(new UiNode?[] { card }, new UiNode?[] { state }),
            ctx.T("guestguide.admin.languages"));
    }
}
