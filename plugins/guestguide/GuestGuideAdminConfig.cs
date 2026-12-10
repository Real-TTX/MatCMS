using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The two settings of the guide a host setting cannot hold (docs/guestguide-plugin.md §19): the onboarding steps of a personal link — an ORDER with
/// on/off — and the languages the guide is offered in, which are the SITE's languages and so unknown when the plugin declares its settings. Both are
/// kept in the plugin's own table <c>options</c>; never saved = the behaviour of before (all steps in the old order, every language of the site).
/// </summary>
public static partial class GuideAdmin
{
    // ---- onboarding steps -------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> OnboardingAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var steps = (await GuideChoices.StepsAsync(ctx, ct)).ToList();
        var req = ctx.Request;
        if (req.IsPost)
        {
            var i = steps.FindIndex(s => s.Step == req.F("id"));
            if (i >= 0)
            {
                switch (req.Action)
                {
                    case "up" when i > 0: (steps[i], steps[i - 1]) = (steps[i - 1], steps[i]); break;
                    case "down" when i < steps.Count - 1: (steps[i], steps[i + 1]) = (steps[i + 1], steps[i]); break;
                    case "toggle": steps[i] = (steps[i].Step, !steps[i].On); break;
                }
                await store.SetOptionAsync(GuideChoices.StepsOption, GuideChoices.WriteSteps(steps), ct);
            }
            return PluginResult.Redirect(Section + "/onboarding");
        }

        var rows = steps.Select((s, i) => Ui.Row(
            Ui.Text(I(i + 1)) with { Inline = true, Muted = true },
            Ui.Html("<strong>" + H(ctx.T("guestguide.guest.step." + StepKey(s.Step))) + "</strong><div class=\"muted\">" + H(ctx.T("guestguide.steps." + s.Step + ".from")) + "</div>"),
            s.On ? Ui.Badge(ctx.T("guestguide.admin.on"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.admin.off")),
            Ui.Inline(
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", s.Step, icon: "ti-arrow-up") : null,
                i < steps.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", s.Step, icon: "ti-arrow-down") : null,
                Ui.Action(s.On ? ctx.T("guestguide.admin.switchOff") : ctx.T("guestguide.admin.switchOn"), "toggle", s.Step, icon: s.On ? "ti-eye-off" : "ti-eye"))));
        var table = Ui.Table(new[]
            {
                Ui.Column("#"), Ui.Column(ctx.T("guestguide.admin.step")), Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true)
            }, rows);
        return PluginResult.Page(Ui.Stack(Ui.PageHead(ctx.T("guestguide.admin.stepsHelp"), null), table), ctx.T("guestguide.admin.onboardingNav"));
    }

    /// <summary>The step's title key (the guest's page names them; "time" is "arrivalTime" there).</summary>
    private static string StepKey(string step) => step == GuideChoices.StepTime ? "arrivalTime" : step;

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
        var boxes = site.Select(l => (UiNode)(Ui.Checkbox("lang_" + l, l.ToUpperInvariant() + (l == def ? " · " + ctx.T("guestguide.admin.defaultLang") : ""), offered.Contains(l))
            with { Disabled = l == def })).ToList();
        var form = Ui.Form(
            new UiNode?[] { Ui.Muted(ctx.T("guestguide.admin.languagesHelp", def.ToUpperInvariant())) }
                .Concat(site.Count < 2 ? new UiNode?[] { Ui.Empty(ctx.T("guestguide.admin.oneLanguageSite")) } : boxes)
                .Append(site.Count < 2 ? null : Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"))))
                .ToArray()) with { Action = Section + "/languages" };
        return PluginResult.Page(Ui.Columns(new UiNode?[] { Ui.Card(ctx.T("guestguide.admin.languagesCard"), form) },
            new UiNode?[] { Ui.Card(ctx.T("guestguide.admin.translations"), Ui.Muted(ctx.T("guestguide.admin.languagesTranslations")),
                Ui.Button(ctx.T("guestguide.admin.translations"), Section + "/translations", UiButtonKind.Ghost, "ti-language", small: true)) }),
            ctx.T("guestguide.admin.languages"));
    }
}
