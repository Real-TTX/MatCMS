using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>Back office: the languages the guide is offered in — the SITE's languages, kept in the table <c>options</c> (docs/guestguide-plugin.md §19).</summary>
public static partial class GuideAdmin
{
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
        return PluginResult.Page(Ui.Columns(new UiNode?[] { Ui.Card(ctx.T("guestguide.admin.languagesCard"), form) },
            new UiNode?[] { Ui.Card(ctx.T("guestguide.admin.translations"), Ui.Muted(ctx.T("guestguide.admin.languagesTranslations")),
                Ui.Button(ctx.T("guestguide.admin.translations"), Section + "/translations", UiButtonKind.Ghost, "ti-language", small: true)) }),
            ctx.T("guestguide.admin.languages"));
    }
}
