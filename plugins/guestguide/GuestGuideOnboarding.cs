using System.Globalization;
using System.Text;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The personal link <c>/guide/g/{token}</c> (docs/guestguide-plugin.md §18): "Welcome, Anna!", the unit, the dates and a countdown, then the onboarding
/// as numbered steps — getting here, telling the arrival time, the online check-in (when the stay's own plugin offers one), the key handover, on site
/// (Wi-Fi, house rules, the whole guide), departure. A step without content is left out. The secrets show only from the day before arrival to the day of
/// departure; during that window the visit also leaves a cookie, so the unit's own pages show them too. A wrong token counts like a wrong card key.
/// 0.6: a guest's visit is noted (first and last opened, for the host's list); the admin's PREVIEW (<c>/guide/g/vorschau</c>) draws the same page from
/// a link's stored data or from a sample guest — no token, no cookie, nothing written.
/// </summary>
public static partial class GuidePublic
{
    private static async Task<PluginResult> GuestAsync(IPluginContext ctx, CancellationToken ct)
    {
        var token = ctx.Request.R("token");
        // the preview is the admin's only; for anybody else "vorschau" is an unknown link like any other (and counted like one)
        if (token == GuideGuests.PreviewToken && ctx.User.IsAdmin) return await PreviewAsync(ctx, ct);
        var (g, problem) = await GuestOfAsync(ctx, token, ct);
        if (g is null) return problem!;
        var view = await GuideView.LoadAsync(ctx, ct, g);
        if (!view.Languages.Contains(ctx.Locale)) return PluginResult.Redirect(GuideGuests.LocalPath(ctx, token, GuideView.DefaultLocale(ctx))).WithHeader("Referrer-Policy", "no-referrer");
        var unit = view.Units.FirstOrDefault(u => u.Id == g.UnitId);
        if (unit is null) return Gone(ctx);                                                   // the unit was switched off
        var today = GuideGuests.Today;
        var self = GuideGuests.LocalPath(ctx, token, ctx.Locale);

        if (ctx.Request.IsPost)
        {
            if (ctx.Request.Action == "arrival" && today <= g.Arrival)
            {
                if (GuideGuests.Time(ctx.Request.F("time")) is not { } time) return PluginResult.Redirect(self + "?t=bad");
                await GuideGuests.SetArrivalTimeAsync(ctx.Data, g.Id, time, ct);
                // 0.7: the host hears of it by mail (only when the time changed; a mail that fails is logged, the guest's answer stands)
                await GuideNotify.ArrivalTimeAsync(ctx, g, unit, g.ArrivalTime, time, ct);
                return PluginResult.Redirect(self + "?t=ok");
            }
            return PluginResult.Redirect(self);
        }

        // the host's list shows whether the guest opened the link — a look of the host (signed in to the back office) is not the guest's
        if (!ctx.User.IsAdmin && GuideGuests.ByPerson(ctx.Request)) await GuideGuests.MarkOpenedAsync(ctx.Data, g, ct);
        var open = GuideGuests.SecretsOpen(g, today);
        // 0.8: a door code of the guest's own is this stay's — it shows only in the window, even where the unit's would show to everybody (open, card)
        var unlocked = (open || !g.HasOwnSecrets && !unit.HasOwnSecretExtras || ctx.User.IsAdmin) && GuideAccess.Unlocked(ctx, unit, open ? g : null);
        var page = await DrawGuestAsync(ctx, view, unit, g, today, self, GuideGuests.Segment + "/" + token, unlocked, null, ct);
        // in the window the whole guide knows the guest (Wi-Fi on the unit's page too) — up to the end of the day of departure, never longer
        if (open) page = page.WithCookie(GuideGuests.Cookie, token, TimeSpan.FromDays(Math.Clamp(g.Departure.DayNumber - today.DayNumber + 1, 1, 30)));
        // 0.7: the guest has a unit of their own — the guide's pages open it and offer no "choose another unit" (Andrea: "ist das so gewollt?"). Only the
        // unit's address key, never a secret: also before the window, up to the end of the stay
        if (!ctx.User.IsAdmin && view.Units.Count > 1)
        {
            var age = TimeSpan.FromDays(Math.Clamp(g.Departure.DayNumber - today.DayNumber + 1, 1, 400));
            page = page.WithCookie(GuidePublic.MineCookie, unit.Slug, age).WithCookie(GuidePublic.LastCookie, unit.Slug, age);
        }
        return page;
    }

    // ---- the admin's preview ----------------------------------------------------------------------------------------------

    /// <summary>The phases of a stay the preview can show (a sample guest's dates are put around today so that the page is in that phase).</summary>
    public static readonly string[] PreviewPhases = { "before", "arrival", "during", "after" };

    /// <summary>The preview of one link (its stored name, unit, dates and language — the token is never needed).</summary>
    public static string PreviewUrl(IPluginContext ctx, GuestLink g) => GuideGuests.LocalPath(ctx, GuideGuests.PreviewToken, g.Locale) + "?guest=" + I(g.Id);

    /// <summary>The preview with a sample guest: a unit (its address key) in a phase.</summary>
    public static string PreviewUrl(IPluginContext ctx, string locale, string? unitSlug = null, string? phase = null) =>
        GuideGuests.LocalPath(ctx, GuideGuests.PreviewToken, locale) + "?unit=" + Uri.EscapeDataString(unitSlug ?? "") + "&phase=" + Uri.EscapeDataString(phase ?? PreviewPhases[0]);

    /// <summary>A sample guest whose stay puts today into <paramref name="phase"/>: before (arrival in five days), arrival (today), during, after (left yesterday).</summary>
    public static GuestLink SampleGuest(string name, long unitId, string phase, DateOnly today, string locale)
    {
        var (from, to) = phase switch { "arrival" => (0, 7), "during" => (-3, 4), "after" => (-8, -1), _ => (5, 12) };
        return new GuestLink(0, name, unitId, GuideGuests.Plus(today, from), GuideGuests.Plus(today, to), locale, "", "", "", false, null, false);
    }

    /// <summary>
    /// <c>/guide/g/vorschau</c> for the back office: <c>?guest={id}</c> draws that link as its guest sees it, else a sample guest (<c>?unit=&amp;phase=</c>).
    /// Never written: no visit noted, no cookie, the arrival-time form drawn but switched off, the stay's own plugin not asked to move dates.
    /// </summary>
    private static async Task<PluginResult> PreviewAsync(IPluginContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var query = req.Q("guest").Length > 0 ? "?guest=" + Uri.EscapeDataString(req.Q("guest")) : "?unit=" + Uri.EscapeDataString(req.Q("unit")) + "&phase=" + Uri.EscapeDataString(req.Q("phase"));
        if (req.IsPost) return PluginResult.Redirect(GuideGuests.LocalPath(ctx, GuideGuests.PreviewToken, ctx.Locale) + query);
        // the link first: its own door code, Wi-Fi and fields stand in for the unit's here as on the guest's page
        var wanted = long.TryParse(req.Q("guest"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? await GuideGuests.GetAsync(ctx.Data, id, ct) : null;
        var view = await GuideView.LoadAsync(ctx, ct, wanted);
        if (!view.Languages.Contains(ctx.Locale)) return PluginResult.Redirect(GuideGuests.LocalPath(ctx, GuideGuests.PreviewToken, GuideView.DefaultLocale(ctx)) + query);
        var today = GuideGuests.Today;
        GuestLink? g;
        Unit? unit;
        var sample = false;
        var phase = PreviewPhases.Contains(req.Q("phase")) ? req.Q("phase") : PreviewPhases[0];
        if (id > 0)
        {
            g = wanted;
            unit = g is null ? null : view.Units.FirstOrDefault(u => u.Id == g.UnitId);
        }
        else
        {
            unit = view.Units.FirstOrDefault(u => u.Slug == req.Q("unit")) ?? view.Units.FirstOrDefault();
            g = unit is null ? null : SampleGuest(ctx.T("guestguide.admin.previewGuestName"), unit.Id, phase, today, ctx.Locale);
            sample = true;
        }
        if (g is null || unit is null) return Gone(ctx);

        var banner = new StringBuilder("<div class=\"gg-preview\" role=\"status\"><p><i class=\"ti ti-eye\" aria-hidden=\"true\"></i> ")
            .Append(H(ctx.T("guestguide.admin.guestPreviewBanner"))).Append("</p>");
        if (sample)
        {
            banner.Append("<nav aria-label=\"").Append(H(ctx.T("guestguide.admin.stepsPreview"))).Append("\">");
            foreach (var p in PreviewPhases)
                banner.Append("<a href=\"").Append(H(PreviewUrl(ctx, ctx.Locale, unit.Slug, p))).Append('"').Append(p == phase ? " class=\"is-on\" aria-current=\"true\"" : "").Append('>')
                      .Append(H(PhaseLabel(ctx, p))).Append("</a>");
            banner.Append("</nav>");
            if (view.Units.Count > 1)
            {
                banner.Append("<nav aria-label=\"").Append(H(ctx.T("guestguide.admin.unit"))).Append("\">");
                foreach (var u in view.Units)
                    banner.Append("<a href=\"").Append(H(PreviewUrl(ctx, ctx.Locale, u.Slug, phase))).Append('"').Append(u.Id == unit.Id ? " class=\"is-on\" aria-current=\"true\"" : "").Append('>')
                          .Append(H(u.Name)).Append("</a>");
                banner.Append("</nav>");
            }
        }
        banner.Append("</div>");

        // what THIS guest would see: the secrets only in the window (the admin's own right to see them does not count here)
        var unlocked = GuideGuests.SecretsOpen(g, today) || !g.HasOwnSecrets && !unit.HasOwnSecretExtras && (unit.Open || !unit.HasSecrets);
        var self = GuideGuests.LocalPath(ctx, GuideGuests.PreviewToken, ctx.Locale) + query;
        return (await DrawGuestAsync(ctx, view, unit, g, today, self, GuideGuests.Segment + "/" + GuideGuests.PreviewToken + query, unlocked, banner.ToString(), ct))
            .WithHeader("Cache-Control", "no-store");
    }

    private static string PhaseLabel(IPluginContext ctx, string phase) => phase switch
    {
        "arrival" => ctx.T("guestguide.admin.previewPhaseArrival"),
        "during" => ctx.T("guestguide.admin.previewPhaseDuring"),
        "after" => ctx.T("guestguide.admin.previewPhaseAfter"),
        _ => ctx.T("guestguide.admin.previewPhaseBefore")
    };

    // ---- which steps have something to show (the back office's step list) ---------------------------------------------

    /// <summary>
    /// For the back office's step list: per step, for how many of the active units it has something to show — the SAME building as the guest's page
    /// (a sample guest before arrival, every step switched on). The arrival time's form always shows before arrival; the online check-in of a direct
    /// booking is not counted (it is the stay's own plugin's).
    /// </summary>
    public static async Task<(IReadOnlyDictionary<string, int> Filled, int Units)> StepContentAsync(IPluginContext ctx, CancellationToken ct)
    {
        var view = await GuideView.LoadAsync(ctx, ct);
        var today = GuideGuests.Today;
        var all = GuideChoices.Steps.ToHashSet();
        var filled = GuideChoices.Steps.ToDictionary(s => s, _ => 0);
        foreach (var unit in view.Units)
        {
            var g = SampleGuest("", unit.Id, PreviewPhases[0], today, ctx.Locale);
            foreach (var step in (await StepsAsync(ctx, view, unit, g, today, "", true, all, true, ct)).Keys)
                if (filled.ContainsKey(step)) filled[step]++;
        }
        return (filled, view.Units.Count);
    }

    // ---- the page -------------------------------------------------------------------------------------------------------

    private static async Task<Dictionary<string, (string Icon, string Title, string Body, bool Done)>> StepsAsync(IPluginContext ctx, GuideView view, Unit unit, GuestLink g,
        DateOnly today, string self, bool unlocked, IReadOnlySet<string> wanted, bool preview, CancellationToken ct)
    {
        var lockedText = "<p class=\"gg-locked\"><i class=\"ti ti-lock\" aria-hidden=\"true\"></i> " +
                         H(ctx.T("guestguide.guest.secretFrom", GuideGuests.Shown(GuideGuests.Plus(g.Arrival, -1), ctx.Locale))) + "</p>";
        var built = new Dictionary<string, (string Icon, string Title, string Body, bool Done)>();

        // 1. getting here: the way, the house's address with the route, the check-in time
        // the section "Ankommen" of the unit: its address with the route and its points (parking, location …) — kept once, shown here too
        var arrival = view.Visible(unit).FirstOrDefault(s => s.Kind == SectionKind.Arrival);
        {
            var sb = new StringBuilder();
            if (unit.ObTravel.Trim().Length > 0) sb.Append("<div class=\"gg-text\">").Append(Render(unit.ObTravel)).Append("</div>");
            if (arrival is not null && arrival.Get("address").Length > 0)
            {
                var address = arrival.Get("address");
                sb.Append("<p class=\"gg-addr\"><i class=\"ti ti-map-pin\" aria-hidden=\"true\"></i> ").Append(H(address).Replace("\n", ", ")).Append("</p><span class=\"gg-btns\">")
                  .Append(GuideChoices.Route(ctx, arrival) is { Length: > 0 } route ? Button(route, "ti-route", ctx.T("guestguide.pub.route"), true, primary: true) : "")
                  .Append(CopyButton(ctx, address.Replace('\n', ' '), ctx.T("guestguide.pub.copyAddress"))).Append("</span>");
            }
            if (unit.CheckIn.Length > 0) sb.Append("<p class=\"gg-when\"><i class=\"ti ti-clock\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.guest.checkInFrom", unit.CheckIn))).Append("</p>");
            if (arrival is not null) sb.Append(InfoBlocks(ctx, view.EntriesOf(arrival, unit).ToList()));
            if (sb.Length > 0) built[GuideChoices.StepTravel] = ("ti-car", ctx.T("guestguide.guest.step.travel"), sb.ToString(), today > g.Arrival);
        }

        // 2. the arrival time: told in a form until the day of arrival, shown afterwards (the preview draws the form switched off)
        if (today <= g.Arrival || g.ArrivalTime.Length > 0)
        {
            var sb = new StringBuilder();
            var note = preview ? "" : ctx.Request.Q("t");
            if (note == "ok") sb.Append("<p class=\"gg-ok\"><i class=\"ti ti-check\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.guest.thanks"))).Append("</p>");
            if (note == "bad") sb.Append("<p class=\"gg-err\">").Append(H(ctx.T("guestguide.guest.badTime"))).Append("</p>");
            if (g.ArrivalTime.Length > 0) sb.Append("<p class=\"gg-told\">").Append(H(ctx.T("guestguide.guest.told", g.ArrivalTime))).Append("</p>");
            else sb.Append("<p>").Append(H(ctx.T("guestguide.guest.arrivalTimeText"))).Append("</p>");
            if (today <= g.Arrival)
            {
                var off = preview ? " disabled" : "";
                sb.Append("<form method=\"post\" class=\"gg-form\">").Append(preview ? "" : ctx.Antiforgery).Append("<input type=\"hidden\" name=\"action\" value=\"arrival\">")
                  .Append("<label for=\"gg-time\">").Append(H(ctx.T("guestguide.guest.time"))).Append("</label>")
                  .Append("<input id=\"gg-time\" type=\"time\" name=\"time\" required step=\"900\" value=\"").Append(H(g.ArrivalTime)).Append('"').Append(off).Append('>')
                  .Append("<button type=\"submit\" class=\"gg-btn gg-btn-primary\"").Append(off).Append("><i class=\"ti ti-send\" aria-hidden=\"true\"></i> ")
                  .Append(H(g.ArrivalTime.Length > 0 ? ctx.T("guestguide.guest.change") : ctx.T("guestguide.guest.tell"))).Append("</button></form>");
            }
            built[GuideChoices.StepTime] = ("ti-clock-hour-4", ctx.T("guestguide.guest.step.arrivalTime"), sb.ToString(), g.ArrivalTime.Length > 0);
        }

        // 3. the online check-in of the stay's own plugin (a direct booking), and/or what the house asks for at check-in
        {
            // the stay's own plugin is asked only while the step is on
            var (available, done, _) = wanted.Contains(GuideChoices.StepCheckin) ? await GuideGuests.CheckinAsync(ctx, g, false, ct) : (false, false, "");
            var sb = new StringBuilder();
            if (unit.ObCheckin.Trim().Length > 0) sb.Append("<div class=\"gg-text\">").Append(Render(unit.ObCheckin)).Append("</div>");
            if (done) sb.Append("<p class=\"gg-ok\"><i class=\"ti ti-circle-check\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.guest.checkinDone"))).Append("</p>");
            else if (available) sb.Append("<p>").Append(H(ctx.T("guestguide.guest.checkinText"))).Append("</p>");
            // once done, no button: the form behind this link only fills in (what was entered stays with the booking's own mailed link). The preview's
            // button leads nowhere: behind it the stay's own plugin would make a fresh key.
            if (available && !done)
                sb.Append("<span class=\"gg-btns\">").Append(Button(preview ? "#" : self + "/checkin", "ti-id", ctx.T("guestguide.guest.checkinNow"), false, primary: true)).Append("</span>");
            if (sb.Length > 0) built[GuideChoices.StepCheckin] = ("ti-id-badge-2", ctx.T("guestguide.guest.step.checkin"), sb.ToString(), done);
        }

        // the code or key box, only in the window — 0.7: it stands under "on site" next to the Wi-Fi, where a guest at the door looks for it (Andrea, Villa
        // Šogi: "hier den Türcode hinzu"); the key handover shows it only while "on site" is switched off, so the page never says it twice
        var accessHtml = unit.Access.Trim().Length == 0 ? "" :
            "<div class=\"gg-secret-in\"><small><i class=\"ti ti-key\" aria-hidden=\"true\"></i> " + H(ctx.T("guestguide.pub.access")) + "</small>" +
            (unlocked ? "<div class=\"gg-text\">" + Render(unit.Access) + "</div>" : lockedText) + "</div>";
        // 0.9: the host's own fields right below it, by the same rule — a secret one waits for the window, the others always show
        accessHtml += string.Concat(unit.Extras.Select(e => "<div class=\"gg-secret-in\"><small><i class=\"ti " + H(e.Icon) + "\" aria-hidden=\"true\"></i> " + H(e.Name) + "</small>" +
            (unlocked || !e.Secret ? "<div class=\"gg-text\">" + Render(e.Value) + "</div>" : lockedText) + "</div>"));
        var accessOnSite = wanted.Contains(GuideChoices.StepStay);

        // 4. the keys: where and when (never secret), the code only when "on site" does not show it
        if (unit.ObKeys.Trim().Length > 0 || accessHtml.Length > 0 && !accessOnSite)
        {
            var sb = new StringBuilder();
            if (unit.ObKeys.Trim().Length > 0) sb.Append("<div class=\"gg-text\">").Append(Render(unit.ObKeys)).Append("</div>");
            if (!accessOnSite) sb.Append(accessHtml);
            built[GuideChoices.StepKeys] = ("ti-key", ctx.T("guestguide.guest.step.keys"), sb.ToString(), today > g.Arrival);
        }

        // 5. on site: Wi-Fi and the way in, the house rules, and the whole guide below
        {
            var sb = new StringBuilder();
            if (unit.WifiName.Length > 0 || unit.WifiPass.Length > 0) sb.Append(WifiCard(ctx, unit, unlocked, compact: false, locked: lockedText));
            sb.Append(accessHtml);
            if (view.Visible(unit).FirstOrDefault(s => s.Kind == SectionKind.Rules) is { } rules)
                sb.Append("<h3>").Append(H(TitleOf(ctx, rules))).Append("</h3>").Append(SectionContent(ctx, view, rules, unit, unlocked));
            var tiles = view.Visible(unit).Where(s => s.Kind is not (SectionKind.Rules or SectionKind.Closing)).ToList();
            if (tiles.Count > 0)
            {
                sb.Append("<h3>").Append(H(ctx.T("guestguide.guest.allGuide"))).Append("</h3><nav class=\"gg-tiles gg-tiles-small\" aria-label=\"").Append(H(ctx.T("guestguide.pub.sections"))).Append("\">");
                foreach (var s in tiles)
                    sb.Append("<a class=\"gg-tile gg-tile-").Append(s.Kind).Append("\" href=\"").Append(H(Url(ctx, unit.Slug, s.Slug))).Append("\"><span class=\"gg-tile-icon\"><i class=\"ti ")
                      .Append(H(s.ShownIcon)).Append("\" aria-hidden=\"true\"></i></span><span class=\"gg-tile-title\">").Append(H(TitleOf(ctx, s))).Append("</span></a>");
                sb.Append("</nav>");
            }
            if (sb.Length > 0) built[GuideChoices.StepStay] = ("ti-home-heart", ctx.T("guestguide.guest.step.stay"), sb.ToString(), today > g.Departure);
        }

        // 6. departure: the time, what to do, and — at the end — the review and booking again
        {
            var sb = new StringBuilder();
            if (unit.CheckOut.Length > 0) sb.Append("<p class=\"gg-when\"><i class=\"ti ti-clock\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.guest.checkOutUntil", unit.CheckOut))).Append("</p>");
            if (unit.CheckoutNotes.Trim().Length > 0) sb.Append("<div class=\"gg-text\">").Append(Render(unit.CheckoutNotes)).Append("</div>");
            if (view.Visible(unit).FirstOrDefault(s => s.Kind == SectionKind.Closing) is { } closing) sb.Append(SectionContent(ctx, view, closing, unit, unlocked));
            if (sb.Length > 0) built[GuideChoices.StepDeparture] = ("ti-door-exit", ctx.T("guestguide.guest.step.departure"), sb.ToString(), today > g.Departure);
        }
        return built;
    }

    /// <summary>The guest's page — for the guest (<paramref name="banner"/> null) and for the admin's preview (with its banner on top).</summary>
    private static async Task<PluginResult> DrawGuestAsync(IPluginContext ctx, GuideView view, Unit unit, GuestLink g, DateOnly today, string self, string langPath, bool unlocked,
        string? banner, CancellationToken ct)
    {
        // the steps as the host ordered and switched them (Gästemappe → Ablauf Gästelink); a step without content stays out anyway
        var order = await GuideChoices.StepsAsync(ctx, ct);
        var wanted = order.Where(s => s.On).Select(s => s.Step).ToHashSet();
        var built = await StepsAsync(ctx, view, unit, g, today, self, unlocked, wanted, banner is not null, ct);

        // the head: welcome by name, the unit, the dates, how long until (or how long still)
        var hero = new StringBuilder("<header class=\"gg-hero gg-hero-guest").Append(unit.Image.Length > 0 && SafeImage(unit.Image).Length > 0 ? " gg-hero-img" : "").Append('"');
        if (SafeImage(unit.Image) is { Length: > 0 } img)
            hero.Append(" style=\"background-image:url('").Append(H(CssUrl(ImageUrl(ctx, img, 1200)))).Append("')").Append(Focus(ctx, img) is { } f ? ";background-position:" + H(f) : "").Append('"');
        hero.Append("><div class=\"gg-hero-in\">");
        if (AsApp(ctx) && Logo(ctx) is { Length: > 0 } logo) hero.Append("<img class=\"gg-hero-logo\" src=\"").Append(H(logo)).Append("\" alt=\"").Append(H(ctx.Site.Name)).Append("\">");
        hero.Append("<p class=\"gg-kicker\">").Append(H(unit.Name)).Append("</p><h1>").Append(H(ctx.T("guestguide.guest.hello", g.Name))).Append("</h1>")
            .Append("<p class=\"gg-lead\"><i class=\"ti ti-calendar\" aria-hidden=\"true\"></i> ").Append(H(GuideGuests.Shown(g.Arrival, ctx.Locale))).Append(" – ")
            .Append(H(GuideGuests.Shown(g.Departure, ctx.Locale))).Append("</p><p class=\"gg-countdown\">").Append(H(Countdown(ctx, g, today))).Append("</p></div></header>");

        var steps = order.Where(s => s.On && built.ContainsKey(s.Step)).Select(s => built[s.Step]).ToList();
        var list = new StringBuilder("<ol class=\"gg-steps\" aria-label=\"").Append(H(ctx.T("guestguide.guest.steps"))).Append("\">");
        for (var i = 0; i < steps.Count; i++)
        {
            var (icon, title, body, done) = steps[i];
            list.Append("<li class=\"gg-step").Append(done ? " is-done" : "").Append("\"><span class=\"gg-step-n\" aria-hidden=\"true\">")
                .Append(done ? "<i class=\"ti ti-check\"></i>" : I(i + 1)).Append("</span><div class=\"gg-step-body\"><h2><i class=\"ti ").Append(icon).Append("\" aria-hidden=\"true\"></i> ")
                .Append(H(title)).Append("</h2>").Append(body).Append("</div></li>");
        }
        list.Append("</ol>");

        var (phone, whatsapp, hostName) = view.Host(unit);
        var host = new StringBuilder();
        if (TelUrl(phone).Length > 0 || WhatsappUrl(whatsapp).Length > 0)
        {
            host.Append("<div class=\"gg-quick gg-host\"><i class=\"ti ti-user-heart\" aria-hidden=\"true\"></i><div><small>").Append(H(ctx.T("guestguide.pub.yourHost"))).Append("</small>")
                .Append(hostName.Length > 0 ? "<b class=\"gg-host-name\">" + H(hostName) + "</b>" : "").Append("<span class=\"gg-btns\">");
            if (TelUrl(phone) is { Length: > 0 } t) host.Append(Button(t, "ti-phone", ctx.T("guestguide.pub.call"), false));
            if (WhatsappUrl(whatsapp) is { Length: > 0 } wa) host.Append(Button(wa, "ti-brand-whatsapp", "WhatsApp", true));
            host.Append("</span></div></div>");
        }

        var html = "<div class=\"gg gg-guest\">" + (banner ?? "") + TopBar(ctx, "", Languages(ctx, view.Languages, langPath, null)) + hero + host + list + "</div>";
        // no-referrer: the token is in the address, and a click on a map or a restaurant's site must not hand it over
        return Page(ctx, view.Languages, html, ctx.T("guestguide.pub.title") + " · " + unit.Name, langPath, null, "no-referrer");
    }

    /// <summary>The way to the online check-in of the stay's own plugin: asked only on a click (it makes a fresh link there), never on every view.</summary>
    private static async Task<PluginResult> GuestCheckinAsync(IPluginContext ctx, CancellationToken ct)
    {
        var token = ctx.Request.R("token");
        var (g, problem) = await GuestOfAsync(ctx, token, ct);
        if (g is null) return problem!;
        var (_, _, path) = await GuideGuests.CheckinAsync(ctx, g, true, ct);
        return PluginResult.Redirect(path.Length > 0 ? path : GuideGuests.LocalPath(ctx, token, ctx.Locale)).WithHeader("Referrer-Policy", "no-referrer").WithHeader("Cache-Control", "no-store");
    }

    /// <summary>The link of a token — or the answer for one that does not open: too many wrong ones from this address, unknown (counted), ended or revoked.</summary>
    private static async Task<(GuestLink? Link, PluginResult? Problem)> GuestOfAsync(IPluginContext ctx, string token, CancellationToken ct)
    {
        if (GuideAccess.Blocked(ctx)) return (null, Gone(ctx));
        var g = await GuideGuests.FindAsync(ctx.Data, token, ct);
        if (g is null) { GuideAccess.CountWrong(ctx); return (null, Gone(ctx)); }
        if (!GuideGuests.Valid(g, GuideGuests.Today, GuideGuests.Days(ctx))) return (null, Gone(ctx));
        // a direct booking's link follows its stay: cancelled → does not open; moved → new dates/unit
        if (await GuideGuests.FollowStayAsync(ctx, g, ct) is not { } current || !GuideGuests.Valid(current, GuideGuests.Today, GuideGuests.Days(ctx))) return (null, Gone(ctx));
        return (current, null);
    }

    /// <summary>One answer for every link that does not open (unknown, ended, revoked, blocked): nothing that tells a guesser which one it was.</summary>
    private static PluginResult Gone(IPluginContext ctx)
    {
        var html = "<div class=\"gg gg-gone\"><div class=\"gg-card gg-scan\"><i class=\"ti ti-link-off\" aria-hidden=\"true\"></i><div><h1>" + H(ctx.T("guestguide.guest.goneTitle")) +
                   "</h1><p>" + H(ctx.T("guestguide.guest.goneText")) + "</p><span class=\"gg-btns\">" + Button(Url(ctx), "ti-book-2", ctx.T("guestguide.guest.goneOpen"), false) + "</span></div></div></div>";
        return Page(ctx, ctx.Site.Locales, html, ctx.T("guestguide.pub.title"), null, null, "no-referrer").WithStatus(404);
    }

    private static string Countdown(IPluginContext ctx, GuestLink g, DateOnly today)
    {
        var days = g.Arrival.DayNumber - today.DayNumber;
        if (days > 1) return ctx.T("guestguide.guest.countdown", days);
        if (days == 1) return ctx.T("guestguide.guest.tomorrow");
        if (days == 0) return ctx.T("guestguide.guest.today");
        if (today < g.Departure) return ctx.T("guestguide.guest.during", GuideGuests.Shown(g.Departure, ctx.Locale));
        if (today == g.Departure) return ctx.T("guestguide.guest.lastDay");
        return ctx.T("guestguide.guest.after");
    }

    /// <summary>The onboarding's own look, added to <see cref="Css"/>.</summary>
    public const string GuestCss = """
.gg-hero-guest .gg-lead .ti{vertical-align:-2px}
.gg-countdown{margin:10px 0 0;display:inline-block;background:rgba(255,255,255,.18);border-radius:999px;padding:5px 12px;font-weight:700;font-size:.9rem}
.gg-steps{list-style:none;margin:0;padding:0;display:flex;flex-direction:column;gap:12px;counter-reset:none}
.gg-step{display:flex;gap:14px;align-items:flex-start;background:var(--gg-bg);border:1px solid var(--gg-line);border-radius:var(--gg-r);padding:16px}
.gg-step-n{flex:none;width:34px;height:34px;border-radius:999px;display:grid;place-items:center;font-weight:800;background:var(--gg-accent);color:var(--gg-on-accent)}
.gg-step.is-done .gg-step-n{background:#15803d;color:#fff}
.gg-step-body{flex:1;min-width:0;display:flex;flex-direction:column;gap:8px}
.gg-step-body h2{display:flex;align-items:center;gap:8px}.gg-step-body h2 .ti{color:var(--gg-accent)}
.gg-step-body h3{margin:6px 0 0;font-size:1rem;font-family:var(--gg-head)}
.gg-step-body p{margin:0}.gg-when{font-weight:600}.gg-when .ti{color:var(--gg-accent)}
.gg-step .gg-card,.gg-step .gg-quick{border-color:var(--gg-line)}
.gg-form{display:flex;flex-wrap:wrap;align-items:center;gap:8px}
.gg-form label{font-weight:600;font-size:.9rem}
.gg-form input[type=time]{font:inherit;font-size:1.05rem;padding:8px 10px;border:1px solid var(--gg-line);border-radius:12px;background:var(--gg-bg);color:var(--gg-ink);min-height:42px}
.gg-form [disabled]{opacity:.6;cursor:not-allowed}
.gg-ok{color:#15803d;font-weight:600}.gg-err{color:#b91c1c;font-weight:600}.gg-told{font-weight:600}
.gg-secret-in{background:var(--gg-soft);border-radius:12px;padding:10px 12px}
.gg-tiles-small .gg-tile{min-height:92px;padding:12px;gap:10px}.gg-tiles-small .gg-tile-icon .ti{font-size:22px;padding:8px}
.gg-gone h1{font-size:1.3rem;margin-bottom:6px}
.gg-preview{display:flex;flex-direction:column;gap:8px;border:2px dashed var(--gg-accent);border-radius:var(--gg-r);padding:12px 14px;background:var(--gg-soft)}
.gg-preview p{margin:0;font-weight:600}.gg-preview nav{display:flex;flex-wrap:wrap;gap:6px}
.gg-preview nav a{padding:5px 12px;border-radius:999px;border:1px solid var(--gg-line);background:var(--gg-bg);color:var(--gg-ink);text-decoration:none;font-size:.9rem}
.gg-preview nav a.is-on{background:var(--gg-accent);border-color:var(--gg-accent);color:var(--gg-on-accent)}
""";
}
