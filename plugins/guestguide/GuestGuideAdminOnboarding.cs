using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The two settings of the guide a host setting cannot hold (docs/guestguide-plugin.md §19): the onboarding steps of a personal link — an ORDER with
/// on/off — and the languages the guide is offered in, which are the SITE's languages and so unknown when the plugin declares its settings. Both are
/// kept in the plugin's own table <c>options</c>; never saved = the behaviour of before (all steps in the old order, every language of the site).
/// 0.6: each step says whether guests actually SEE it (a switched-on step without content stays out of the guest's page) and where its texts are
/// entered; "Vorschau" shows the page as a guest sees it.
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

        // which steps have something to show, for how many units — built exactly as the guest's page builds them
        var (filled, total) = await GuidePublic.StepContentAsync(ctx, ct);
        var active = (await store.UnitsAsync(ct)).Where(u => u.Active).ToList();
        var unitTexts = active.Count == 1 ? UnitUrl(active[0].Id) : Section + "/units";
        var rows = steps.Select((s, i) => Ui.Row(
            // the number in the title: on a phone the first cell is the card's head ("1. Anreise", not a lone "1")
            Ui.Stack(Ui.Text(I(i + 1) + ". " + ctx.T("guestguide.guest.step." + StepKey(s.Step))) with { Strong = true }, Ui.Muted(ctx.T("guestguide.steps." + s.Step + ".from"))),
            StepState(ctx, s.Step, s.On, filled.GetValueOrDefault(s.Step), total),
            Ui.Inline(
                // where the step's texts are entered: the unit's onboarding fields, or the sections (on site)
                s.Step switch
                {
                    GuideChoices.StepTravel or GuideChoices.StepCheckin or GuideChoices.StepKeys or GuideChoices.StepDeparture =>
                        Ui.Button(ctx.T("guestguide.admin.editStepTexts"), unitTexts, UiButtonKind.Ghost, "ti-pencil", small: true),
                    GuideChoices.StepStay => Ui.Button(ctx.T("guestguide.admin.editStepSections"), Section + "/sections", UiButtonKind.Ghost, "ti-layout-grid", small: true),
                    _ => null
                },
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", s.Step, icon: "ti-arrow-up") : null,
                i < steps.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", s.Step, icon: "ti-arrow-down") : null,
                Ui.Action(s.On ? ctx.T("guestguide.admin.stepHide") : ctx.T("guestguide.admin.stepShow"), "toggle", s.Step, icon: s.On ? "ti-eye-off" : "ti-eye") with { WithLabel = true })));
        var table = Ui.Table(new[] { Ui.Column(ctx.T("guestguide.admin.step")), Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true) }, rows);
        var head = active.Count == 0 ? null : Ui.PageHead(null, null,
            Ui.Button(ctx.T("guestguide.admin.stepsPreview"), GuidePublic.PreviewUrl(ctx, GuideView.DefaultLocale(ctx), active[0].Slug), UiButtonKind.Ghost, "ti-eye") with { NewTab = true });
        return PluginResult.Page(Ui.Stack(head, table), ctx.T("guestguide.admin.onboardingNav"));
    }

    /// <summary>
    /// What a guest gets of a step: hidden (switched off), shown (for all units, or for n of m), or nothing although it is on — then it is empty and stays
    /// out of the page. The online check-in of a direct booking can fill the check-in step without any text here, which the empty state says.
    /// </summary>
    private static UiNode StepState(IPluginContext ctx, string step, bool on, int filled, int units)
    {
        if (!on) return Ui.Badge(ctx.T("guestguide.admin.stepHidden"));
        if (filled == 0 || units == 0)
            return Ui.Badge(step == GuideChoices.StepCheckin ? ctx.T("guestguide.admin.stepEmptyCheckin") : ctx.T("guestguide.admin.stepEmpty"), UiTone.Warning);
        return filled >= units ? Ui.Badge(ctx.T("guestguide.admin.stepShown"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.admin.stepShownSome", filled, units), UiTone.Success);
    }

    /// <summary>The step's title key (the guest's page names them; "time" is "arrivalTime" there).</summary>
    private static string StepKey(string step) => step == GuideChoices.StepTime ? "arrivalTime" : step;
}
