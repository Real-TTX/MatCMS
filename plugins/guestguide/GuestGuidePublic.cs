using System.Text;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The guest's pages: <c>/guide</c> (the house, or the one unit directly), <c>/guide/{unit}</c> (a unit's home with the quick bar and the tiles) and
/// <c>/guide/{unit}/{section}</c> (one tile opened; <c>info</c> stands for "no unit chosen"). Mobile first, drawn inside the site's layout and with the
/// site's own variables (<c>--accent</c>, <c>--font-head</c> …) behind the guide's (<c>--guide-accent</c> …), the frame of both pages a template part.
/// Every link is local (<c>/guide/…</c> behind the language prefix) — on a domain of its own (<c>guide.villa.eu | /guide</c>) the host rewrites them.
/// Never in a search engine: <c>noindex</c> as meta and header, no sitemap, no site search.
/// </summary>
public static partial class GuidePublic
{
    public const string Root = "/guide";
    public const string NoUnit = "info";
    /// <summary>The unit the guest chose last ("show all"): /guide opens it directly.</summary>
    public const string LastCookie = "last";
    /// <summary>0.7: the unit of the visitor's personal link (its address key, no secret) — that visitor is offered no other unit.</summary>
    public const string MineCookie = "mine";

    /// <summary>
    /// Whether this visitor belongs to <paramref name="unit"/>: they came with its card (key cookie), with a personal link for it (in or before the window),
    /// so "choose another unit" would only lead them astray. The back office always gets the switch.
    /// </summary>
    public static bool BoundTo(IPluginContext ctx, Unit unit, GuestLink? guest) =>
        !ctx.User.IsAdmin && (GuideAccess.HasKey(ctx, unit) || guest?.UnitId == unit.Id || ctx.Request.Cookie(MineCookie) == unit.Slug);
    private static readonly KeyValuePair<string, string>[] NoIndex = { new("robots", "noindex, nofollow") };

    public static void Register(IPluginBuilder b)
    {
        var options = new PublicRouteOptions { Methods = PluginMethod.Get };
        b.Route(Root, HomeAsync, options);
        b.Route(Root + "/{unit}", UnitAsync, options);
        b.Route(Root + "/{unit}/{section}", SectionAsync, options);
        // the personal links: two literal segments win over /{unit}/{section} ("g" is a reserved unit address); POST = the arrival time, behind antiforgery
        b.Route(Root + "/" + GuideGuests.Segment + "/{token}", GuestAsync, new PublicRouteOptions { Methods = PluginMethod.Get | PluginMethod.Post, Antiforgery = true, PostsPerMinute = 10 });
        b.Route(Root + "/" + GuideGuests.Segment + "/{token}/checkin", GuestCheckinAsync, options);

        b.TemplatePart(new TemplatePartSpec("home", "guestguide.part.home", HomePart)
        {
            Help = "guestguide.part.homeHelp",
            Placeholders = new[]
            {
                new TemplatePlaceholder("lang_html", "guestguide.ph.lang", true), new TemplatePlaceholder("hero_html", "guestguide.ph.hero", true),
                new TemplatePlaceholder("quickbar_html", "guestguide.ph.quickbar", true), new TemplatePlaceholder("units_html", "guestguide.ph.units", true),
                new TemplatePlaceholder("tiles_html", "guestguide.ph.tiles", true), new TemplatePlaceholder("unit_name", "guestguide.ph.unitName"),
                new TemplatePlaceholder("site_name", "guestguide.ph.siteName")
            }
        });
        b.TemplatePart(new TemplatePartSpec("section", "guestguide.part.section", SectionPart)
        {
            Help = "guestguide.part.sectionHelp",
            Placeholders = new[]
            {
                new TemplatePlaceholder("lang_html", "guestguide.ph.lang", true), new TemplatePlaceholder("back_url", "guestguide.ph.backUrl"),
                new TemplatePlaceholder("back_label", "guestguide.ph.backLabel"), new TemplatePlaceholder("icon", "guestguide.ph.icon"),
                new TemplatePlaceholder("title", "guestguide.ph.title"), new TemplatePlaceholder("intro_html", "guestguide.ph.intro", true),
                new TemplatePlaceholder("content_html", "guestguide.ph.content", true), new TemplatePlaceholder("unit_name", "guestguide.ph.unitName")
            }
        });
    }

    public const string HomePart =
        "<div class=\"gg gg-home\">\n  {{lang_html}}\n  {{hero_html}}\n  {{quickbar_html}}\n  {{units_html}}\n  {{tiles_html}}\n</div>";

    public const string SectionPart =
        "<div class=\"gg gg-section\">\n  <div class=\"gg-top\"><a class=\"gg-back\" href=\"{{back_url}}\"><i class=\"ti ti-arrow-left\" aria-hidden=\"true\"></i> {{back_label}}</a>{{lang_html}}</div>\n" +
        "  <header class=\"gg-head\"><span class=\"gg-head-icon\"><i class=\"ti {{icon}}\" aria-hidden=\"true\"></i></span><h1>{{title}}</h1></header>\n" +
        "  {{#if intro_html}}<div class=\"gg-intro gg-text\">{{intro_html}}</div>{{/if}}\n  {{content_html}}\n</div>";

    // ---- addresses ----------------------------------------------------------------------------------------------------

    /// <summary>The guide's address in the page's language (<c>/en/guide/…</c>); the host's setting "default language under /" decides the prefix.</summary>
    public static string Url(IPluginContext ctx, string? unit = null, string? section = null, string? locale = null)
    {
        var path = Root + (unit is null ? "" : "/" + unit) + (section is null ? "" : "/" + section);
        return Prefix(ctx, locale ?? ctx.Locale) + path;
    }

    public static string Prefix(IPluginContext ctx, string locale)
    {
        try { return ctx.Site.LocalePrefix(locale); }
        catch (MissingMethodException) { return locale == GuideView.DefaultLocale(ctx) ? "" : "/" + locale; }
    }

    // ---- routes -------------------------------------------------------------------------------------------------------

    /// <summary>A language the guide is not offered in (Gästemappe → Sprachen): the same page in the site's default language.</summary>
    private static PluginResult? LanguageGate(IPluginContext ctx, GuideView view, string? unit, string? section) =>
        view.Languages.Contains(ctx.Locale) ? null : PluginResult.Redirect(Url(ctx, unit, section, GuideView.DefaultLocale(ctx))
            + (ctx.Request.Q("choose") == "1" ? "?choose=1" : ""));

    private static async Task<PluginResult> HomeAsync(IPluginContext ctx, CancellationToken ct)
    {
        var view = await GuideView.LoadAsync(ctx, ct);
        if (LanguageGate(ctx, view, null, null) is { } other) return other;
        // "only their own": the units this visitor may open — one (the card they scanned) is where /guide leads them
        var mine = view.Units.Where(u => GuideAccess.MaySee(ctx, u, view.Guest)).ToList();
        if (GuideAccess.OwnOnly(ctx) && view.Units.Count > 1 && mine.Count == 1 && !ctx.User.IsAdmin) return PluginResult.Redirect(Url(ctx, mine[0].Slug));
        // "show all": the guest chose (or scanned) a unit before — /guide opens it again; "?choose=1" is the way back to the choice
        if (!GuideAccess.OwnOnly(ctx) && view.Units.Count > 1 && ctx.Request.Q("choose") != "1"
            && view.Units.FirstOrDefault(u => u.Slug == ctx.Request.Cookie(LastCookie)) is { } last) return PluginResult.Redirect(Url(ctx, last.Slug));
        // one unit (a finca): its home is the guide's home
        return view.Units.Count == 1 && mine.Count == 1 ? await DrawHomeAsync(ctx, view, view.Units[0], true, ct) : await DrawHomeAsync(ctx, view, null, true, ct, mine);
    }

    private static async Task<PluginResult> UnitAsync(IPluginContext ctx, CancellationToken ct)
    {
        var slug = ctx.Request.R("unit");
        if (slug == NoUnit) return PluginResult.Redirect(Url(ctx));
        var view = await GuideView.LoadAsync(ctx, ct);
        var unit = view.Units.FirstOrDefault(u => u.Slug == slug);
        if (unit is null) return PluginResult.NotFound();
        if (ctx.Request.Query.ContainsKey("k")) return GuideAccess.Take(ctx, unit, Url(ctx, unit.Slug));
        if (LanguageGate(ctx, view, unit.Slug, null) is { } other) return other;
        if (!GuideAccess.MaySee(ctx, unit, view.Guest)) return PluginResult.Redirect(Url(ctx));            // "only their own": the house page says to scan the card
        var page = await DrawHomeAsync(ctx, view, unit, false, ct);
        // remembered (not a secret — the name of a unit), so the next /guide opens it at once
        return view.Units.Count > 1 ? page.WithCookie(LastCookie, unit.Slug, GuideAccess.CookieAge) : page;
    }

    private static async Task<PluginResult> SectionAsync(IPluginContext ctx, CancellationToken ct)
    {
        var view = await GuideView.LoadAsync(ctx, ct);
        var slug = ctx.Request.R("unit");
        if (LanguageGate(ctx, view, slug, ctx.Request.R("section")) is { } other) return other;
        Unit? unit = null;
        if (slug != NoUnit && (unit = view.Units.FirstOrDefault(u => u.Slug == slug)) is null) return PluginResult.NotFound();
        if (unit is not null && !GuideAccess.MaySee(ctx, unit, view.Guest)) return PluginResult.Redirect(Url(ctx));
        if (unit is null && view.Units.Count == 1 && GuideAccess.MaySee(ctx, view.Units[0], view.Guest)) unit = view.Units[0];
        var section = view.Sections.FirstOrDefault(s => s.Slug == ctx.Request.R("section"));
        if (section is null || !(unit is null ? section.Units.Count == 0 : section.AppliesTo(unit.Id)) || !view.HasContent(section, unit)) return PluginResult.NotFound();

        var unlocked = unit is not null && GuideAccess.Unlocked(ctx, unit, view.Guest);
        var back = unit is null || view.Units.Count == 1 ? Url(ctx) : Url(ctx, unit.Slug);
        var title = TitleOf(ctx, section);
        var content = SectionContent(ctx, view, section, unit, unlocked);
        var part = ctx.RenderPart("section", new Dictionary<string, string>
        {
            ["lang_html"] = Languages(ctx, view.Languages, unit?.Slug ?? NoUnit, section.Slug), ["back_url"] = back,
            ["back_label"] = ctx.T("guestguide.pub.back"), ["icon"] = section.ShownIcon, ["title"] = title,
            ["intro_html"] = Render(section.Intro), ["content_html"] = content + (section.Body.Trim().Length > 0 ? "<div class=\"gg-text gg-body\">" + Render(section.Body) + "</div>" : ""),
            ["unit_name"] = unit?.Name ?? ""
        });
        return Page(ctx, view.Languages, part, title + (unit is null ? "" : " · " + unit.Name), unit?.Slug ?? NoUnit, section.Slug);
    }

    // ---- the home page ------------------------------------------------------------------------------------------------

    private static Task<PluginResult> DrawHomeAsync(IPluginContext ctx, GuideView view, Unit? unit, bool atRoot, CancellationToken ct, IReadOnlyList<Unit>? listed = null)
    {
        listed ??= view.Units;
        var single = view.Units.Count == 1;
        var unlocked = unit is not null && GuideAccess.Unlocked(ctx, unit, view.Guest);
        var sections = view.Visible(unit);
        string Link(Section s) => Url(ctx, unit is null ? NoUnit : unit.Slug, s.Slug);

        // hero
        var hero = new StringBuilder("<header class=\"gg-hero").Append(unit is { Image.Length: > 0 } ? " gg-hero-img" : "").Append('"');
        if (unit is not null && SafeImage(unit.Image) is { Length: > 0 } img)
        {
            var focus = Focus(ctx, img);
            hero.Append(" style=\"background-image:url('").Append(H(CssUrl(ImageUrl(ctx, img, 1200)))).Append("')").Append(focus is null ? "" : ";background-position:" + H(focus)).Append('"');
        }
        var app = AsApp(ctx);
        hero.Append("><div class=\"gg-hero-in\">");
        if (app && Logo(ctx) is { Length: > 0 } logo) hero.Append("<img class=\"gg-hero-logo\" src=\"").Append(H(logo)).Append("\" alt=\"").Append(H(ctx.Site.Name)).Append("\">");
        hero.Append("<p class=\"gg-kicker\">").Append(H(app && unit is not null ? ctx.Site.Name : ctx.T("guestguide.pub.welcome"))).Append("</p><h1>")
            .Append(H(unit?.Name ?? (app ? ctx.Site.Name : ctx.T("guestguide.pub.title")))).Append("</h1>");
        if (unit is { Summary.Length: > 0 }) hero.Append("<p class=\"gg-lead\">").Append(H(unit.Summary)).Append("</p>");
        else if (unit is null) hero.Append("<p class=\"gg-lead\">").Append(H(ctx.T("guestguide.pub.houseLead"))).Append("</p>");
        hero.Append("</div></header>");

        // the quick bar: Wi-Fi, check-out, the host
        var quick = new StringBuilder();
        if (unit is not null)
        {
            if (GuideChoices.Quick(ctx, GuideChoices.QuickWifi) && (unit.WifiName.Length > 0 || unit.WifiPass.Length > 0)) quick.Append(WifiCard(ctx, unit, unlocked, compact: true));
            if (GuideChoices.Quick(ctx, GuideChoices.QuickTimes) && (unit.CheckOut.Length > 0 || unit.CheckIn.Length > 0))
            {
                quick.Append("<div class=\"gg-quick gg-times\"><i class=\"ti ti-clock\" aria-hidden=\"true\"></i><div>");
                if (unit.CheckIn.Length > 0) quick.Append("<span><small>").Append(H(ctx.T("guestguide.pub.checkIn"))).Append("</small><b>").Append(H(unit.CheckIn)).Append("</b></span>");
                if (unit.CheckOut.Length > 0) quick.Append("<span><small>").Append(H(ctx.T("guestguide.pub.checkOut"))).Append("</small><b>").Append(H(unit.CheckOut)).Append("</b></span>");
                quick.Append("</div></div>");
            }
        }
        var (phone, whatsapp, hostName) = view.Host(unit);
        if (GuideChoices.Quick(ctx, GuideChoices.QuickHost) && (TelUrl(phone).Length > 0 || WhatsappUrl(whatsapp).Length > 0))
        {
            quick.Append("<div class=\"gg-quick gg-host\"><i class=\"ti ti-user-heart\" aria-hidden=\"true\"></i><div><small>").Append(H(ctx.T("guestguide.pub.yourHost"))).Append("</small>")
                 .Append(hostName.Length > 0 ? "<b class=\"gg-host-name\">" + H(hostName) + "</b>" : "").Append("<span class=\"gg-btns\">");
            if (TelUrl(phone) is { Length: > 0 } t) quick.Append(Button(t, "ti-phone", ctx.T("guestguide.pub.call"), false));
            if (WhatsappUrl(whatsapp) is { Length: > 0 } wa) quick.Append(Button(wa, "ti-brand-whatsapp", "WhatsApp", true));
            quick.Append("</span></div></div>");
        }

        // the units of a house (several apartments, none chosen yet)
        var units = new StringBuilder();
        if (unit is null && listed.Count == 0 && view.Units.Count > 0)
            units.Append("<div class=\"gg-card gg-scan\"><i class=\"ti ti-qrcode\" aria-hidden=\"true\"></i><p>").Append(H(ctx.T("guestguide.pub.scanHint"))).Append("</p></div>");
        else if (unit is null && (view.Units.Count > 1 || listed.Count != view.Units.Count))
        {
            units.Append("<section class=\"gg-units\"><h2>").Append(H(ctx.T("guestguide.pub.chooseUnit"))).Append("</h2><div class=\"gg-unit-list\">");
            foreach (var u in listed)
            {
                units.Append("<a class=\"gg-unit\" href=\"").Append(H(Url(ctx, u.Slug))).Append("\">");
                if (SafeImage(u.Image) is { Length: > 0 } ui)
                    units.Append("<span class=\"gg-unit-img\" style=\"background-image:url('").Append(H(CssUrl(ImageUrl(ctx, ui, 480)))).Append("')").Append(Focus(ctx, ui) is { } f ? ";background-position:" + H(f) : "").Append("\"></span>");
                else units.Append("<span class=\"gg-unit-img gg-unit-noimg\"><i class=\"ti ti-home\" aria-hidden=\"true\"></i></span>");
                units.Append("<span class=\"gg-unit-txt\"><b>").Append(H(u.Name)).Append("</b>");
                if (u.Summary.Length > 0) units.Append("<small>").Append(H(u.Summary)).Append("</small>");
                units.Append("</span><i class=\"ti ti-chevron-right\" aria-hidden=\"true\"></i></a>");
            }
            units.Append("</div></section>");
        }

        // the tiles
        var tiles = new StringBuilder();
        if (sections.Count > 0)
        {
            tiles.Append("<nav class=\"gg-tiles\" aria-label=\"").Append(H(ctx.T("guestguide.pub.sections"))).Append("\">");
            foreach (var s in sections)
                tiles.Append("<a class=\"gg-tile gg-tile-").Append(s.Kind).Append("\" href=\"").Append(H(Link(s))).Append("\"><span class=\"gg-tile-icon\"><i class=\"ti ")
                     .Append(H(s.ShownIcon)).Append("\" aria-hidden=\"true\"></i></span><span class=\"gg-tile-title\">").Append(H(TitleOf(ctx, s))).Append("</span></a>");
            tiles.Append("</nav>");
        }
        else if (unit is not null || view.Units.Count <= 1) tiles.Append("<p class=\"gg-empty\">").Append(H(ctx.T("guestguide.pub.empty"))).Append("</p>");

        var part = ctx.RenderPart("home", new Dictionary<string, string>
        {
            ["lang_html"] = TopBar(ctx,
                unit is not null && !atRoot && view.Units.Count > 1 && !GuideAccess.OwnOnly(ctx) && !BoundTo(ctx, unit, view.Guest)
                    ? "<a class=\"gg-back\" href=\"" + H(Url(ctx) + "?choose=1") + "\"><i class=\"ti ti-arrows-exchange\" aria-hidden=\"true\"></i> " + H(ctx.T("guestguide.pub.switchUnit")) + "</a>"
                    : "",
                Languages(ctx, view.Languages, unit is null || (single && atRoot) ? null : unit.Slug, null)),
            ["hero_html"] = hero.ToString(), ["quickbar_html"] = quick.Length > 0 ? "<div class=\"gg-quickbar\">" + quick + "</div>" : "",
            ["units_html"] = units.ToString(), ["tiles_html"] = tiles.ToString(), ["unit_name"] = unit?.Name ?? "", ["site_name"] = ctx.Site.Name
        });
        return Task.FromResult(Page(ctx, view.Languages, part, unit is null ? ctx.T("guestguide.pub.title") : unit.Name + " · " + ctx.T("guestguide.pub.title"), unit is null || (single && atRoot) ? null : unit.Slug, null));
    }

    // ---- one section ------------------------------------------------------------------------------------------------

    private static string SectionContent(IPluginContext ctx, GuideView view, Section s, Unit? unit, bool unlocked)
    {
        var entries = view.EntriesOf(s, unit).ToList();
        var sb = new StringBuilder();
        switch (s.Kind)
        {
            case SectionKind.Arrival:
            {
                if (s.Get("address") is { Length: > 0 } address)
                {
                    sb.Append("<div class=\"gg-card gg-address\"><i class=\"ti ti-map-pin\" aria-hidden=\"true\"></i><div><small>").Append(H(ctx.T("guestguide.pub.address"))).Append("</small><p>")
                      .Append(H(address).Replace("\n", "<br>")).Append("</p><span class=\"gg-btns\">")
                      .Append(GuideChoices.Route(ctx, s) is { Length: > 0 } route ? Button(route, "ti-route", ctx.T("guestguide.pub.route"), true, primary: true) : "")
                      .Append(CopyButton(ctx, address.Replace('\n', ' '), ctx.T("guestguide.pub.copyAddress"))).Append("</span></div></div>");
                }
                if (unit is { Access.Length: > 0 })
                    sb.Append("<div class=\"gg-card gg-secret\"><i class=\"ti ti-key\" aria-hidden=\"true\"></i><div><small>").Append(H(ctx.T("guestguide.pub.access"))).Append("</small>")
                      .Append(unlocked ? "<div class=\"gg-text\">" + Render(unit.Access) + "</div>" : Locked(ctx)).Append("</div></div>");
                sb.Append(InfoBlocks(ctx, entries));
                break;
            }
            case SectionKind.Apartment when unit is not null:
            {
                if (unit.WifiName.Length > 0 || unit.WifiPass.Length > 0) sb.Append(WifiCard(ctx, unit, unlocked, compact: false));
                // 0.9: the host's own fields (parking space, gate code …) next to the Wi-Fi; a secret one only with the card's key or in the guest's window
                foreach (var e in unit.Extras)
                    sb.Append("<div class=\"gg-card gg-secret\"><i class=\"ti ").Append(H(e.Icon)).Append("\" aria-hidden=\"true\"></i><div><small>").Append(H(e.Name)).Append("</small>")
                      .Append(unlocked || !e.Secret ? "<div class=\"gg-text\">" + Render(e.Value) + "</div>" : Locked(ctx)).Append("</div></div>");
                if (unit.CheckIn.Length > 0 || unit.CheckOut.Length > 0)
                {
                    sb.Append("<div class=\"gg-pair\">");
                    if (unit.CheckIn.Length > 0) sb.Append("<div class=\"gg-card gg-stat\"><small>").Append(H(ctx.T("guestguide.pub.checkIn"))).Append("</small><b>").Append(H(unit.CheckIn)).Append("</b></div>");
                    if (unit.CheckOut.Length > 0) sb.Append("<div class=\"gg-card gg-stat\"><small>").Append(H(ctx.T("guestguide.pub.checkOut"))).Append("</small><b>").Append(H(unit.CheckOut)).Append("</b></div>");
                    sb.Append("</div>");
                }
                if (unit.CheckoutNotes.Trim().Length > 0)
                    sb.Append("<div class=\"gg-card\"><h2><i class=\"ti ti-door-exit\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.pub.beforeLeaving"))).Append("</h2><div class=\"gg-text\">")
                      .Append(Render(unit.CheckoutNotes)).Append("</div></div>");
                if (unit.Appliances.Trim().Length > 0)
                    sb.Append("<div class=\"gg-card\"><h2><i class=\"ti ti-plug\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.pub.appliances"))).Append("</h2><div class=\"gg-text\">")
                      .Append(Render(unit.Appliances)).Append("</div></div>");
                break;
            }
            case SectionKind.Rules:
            {
                if (entries.Count == 0) break;
                sb.Append("<ul class=\"gg-rules\">");
                foreach (var e in entries)
                    sb.Append("<li><span class=\"gg-rule-icon\"><i class=\"ti ").Append(H(e.Icon.Length > 0 ? e.Icon : "ti-info-circle")).Append("\" aria-hidden=\"true\"></i></span><div><b>")
                      .Append(H(e.Name)).Append("</b>").Append(e.Text.Length > 0 ? "<div class=\"gg-text\">" + Render(e.Text) + "</div>" : "").Append("</div></li>");
                sb.Append("</ul>");
                break;
            }
            case SectionKind.Help:
            {
                var phone = s.Get("host_phone");
                var name = s.Get("host_name");
                var wa = WhatsappUrl(GuideChoices.HostWhatsapp(s));
                var emergency = GuideChoices.Emergency(s);
                sb.Append("<div class=\"gg-help\">");
                if (TelUrl(phone) is { Length: > 0 } tel)
                    sb.Append("<a class=\"gg-big\" href=\"").Append(H(tel)).Append("\"><i class=\"ti ti-phone\" aria-hidden=\"true\"></i><span><b>").Append(H(name.Length > 0 ? ctx.T("guestguide.pub.callName", name) : ctx.T("guestguide.pub.callHost"))).Append("</b><small>").Append(H(phone)).Append("</small></span></a>");
                if (wa.Length > 0)
                    sb.Append("<a class=\"gg-big gg-big-wa\" href=\"").Append(H(wa)).Append("\" target=\"_blank\" rel=\"noopener\"><i class=\"ti ti-brand-whatsapp\" aria-hidden=\"true\"></i><span><b>WhatsApp</b><small>")
                      .Append(H(name.Length > 0 ? ctx.T("guestguide.pub.writeName", name) : ctx.T("guestguide.pub.writeHost"))).Append("</small></span></a>");
                if (TelUrl(emergency) is { Length: > 0 } sos)
                    sb.Append("<a class=\"gg-big gg-big-sos\" href=\"").Append(H(sos)).Append("\"><i class=\"ti ti-ambulance\" aria-hidden=\"true\"></i><span><b>").Append(H(ctx.T("guestguide.pub.emergency", emergency))).Append("</b><small>")
                      .Append(H(ctx.T("guestguide.pub.emergencyText"))).Append("</small></span></a>");
                sb.Append("</div>");
                sb.Append(PlaceCards(ctx, entries, filter: false));
                break;
            }
            case SectionKind.Places:
                sb.Append(PlaceCards(ctx, entries, filter: true));
                break;
            case SectionKind.Closing:
            {
                if (entries.Count > 0)
                {
                    sb.Append("<div class=\"gg-card\"><h2><i class=\"ti ti-star\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.pub.review"))).Append("</h2><div class=\"gg-stack\">");
                    foreach (var e in entries.Where(e => SafeUrl(e.WebUrl).Length > 0))
                        sb.Append(Button(SafeUrl(e.WebUrl), e.Icon.Length > 0 ? e.Icon : "ti-star", e.Name, SafeUrl(e.WebUrl).StartsWith("https://", StringComparison.Ordinal), block: true));
                    sb.Append("</div></div>");
                }
                if (SafeUrl(s.Get("book_url")) is { Length: > 0 } book || s.Get("code").Length > 0)
                {
                    sb.Append("<div class=\"gg-card gg-rebook\"><h2><i class=\"ti ti-calendar-plus\" aria-hidden=\"true\"></i> ").Append(H(ctx.T("guestguide.pub.bookAgain"))).Append("</h2>");
                    sb.Append("<p>").Append(H(ctx.T("guestguide.pub.bookAgainText"))).Append("</p>");
                    if (s.Get("code") is { Length: > 0 } code)
                        sb.Append("<div class=\"gg-code\"><small>").Append(H(ctx.T("guestguide.pub.code"))).Append("</small><b>").Append(H(code)).Append("</b>").Append(CopyButton(ctx, code, ctx.T("guestguide.pub.copy"))).Append("</div>");
                    if (SafeUrl(s.Get("book_url")) is { Length: > 0 } bu)
                        sb.Append(Button(bu, "ti-calendar-plus", ctx.T("guestguide.pub.bookNow"), bu.StartsWith("https://", StringComparison.Ordinal), primary: true, block: true));
                    sb.Append("</div>");
                }
                break;
            }
        }
        return sb.ToString();
    }

    /// <summary>The arrival's texts (parking, keys, the way here): an icon, a name and the text each.</summary>
    private static string InfoBlocks(IPluginContext ctx, IReadOnlyList<Entry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            sb.Append("<div class=\"gg-card gg-info\"><i class=\"ti ").Append(H(e.Icon.Length > 0 ? e.Icon : "ti-info-circle")).Append("\" aria-hidden=\"true\"></i><div>");
            if (e.Name.Length > 0) sb.Append("<h2>").Append(H(e.Name)).Append("</h2>");
            if (e.Text.Length > 0) sb.Append("<div class=\"gg-text\">").Append(Render(e.Text)).Append("</div>");
            if (GuideChoices.Route(ctx, e, byName: false) is { Length: > 0 } map)
                sb.Append("<span class=\"gg-btns\">").Append(Button(map, "ti-route", e.Address.Length > 0 ? e.Address : ctx.T("guestguide.pub.route"), true)).Append("</span>");
            sb.Append("</div></div>");
        }
        return sb.ToString();
    }

    /// <summary>Restaurants, beaches, shops, trips, doctors: a card each with picture, category, distance, hours and the buttons; chips filter by category.</summary>
    private static string PlaceCards(IPluginContext ctx, IReadOnlyList<Entry> entries, bool filter)
    {
        if (entries.Count == 0) return "";
        var sb = new StringBuilder();
        var cats = entries.Select(e => e.Category.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (filter && cats.Count > 1)
        {
            sb.Append("<div class=\"gg-chips\" role=\"toolbar\" data-gg-filter><button type=\"button\" class=\"gg-chip is-on\" data-cat=\"\">").Append(H(ctx.T("guestguide.pub.all"))).Append("</button>");
            foreach (var c in cats) sb.Append("<button type=\"button\" class=\"gg-chip\" data-cat=\"").Append(H(c.ToLowerInvariant())).Append("\">").Append(H(c)).Append("</button>");
            sb.Append("</div>");
        }
        sb.Append("<div class=\"gg-places\">");
        foreach (var e in entries)
        {
            sb.Append("<article class=\"gg-place\" data-cat=\"").Append(H(e.Category.Trim().ToLowerInvariant())).Append("\">");
            if (SafeImage(e.Image) is { Length: > 0 } img)
                sb.Append("<div class=\"gg-place-img\" style=\"background-image:url('").Append(H(CssUrl(ImageUrl(ctx, img, 800)))).Append("')").Append(Focus(ctx, img) is { } f ? ";background-position:" + H(f) : "")
                  .Append("\">").Append(e.Discount.Length > 0 ? "<span class=\"gg-badge\"><i class=\"ti ti-discount-2\" aria-hidden=\"true\"></i> " + H(e.Discount) + "</span>" : "").Append("</div>");
            sb.Append("<div class=\"gg-place-body\">");
            if (e.Category.Length > 0 || e.Distance.Length > 0)
                sb.Append("<p class=\"gg-meta\">").Append(H(e.Category)).Append(e.Category.Length > 0 && e.Distance.Length > 0 ? " · " : "").Append(H(e.Distance)).Append("</p>");
            sb.Append("<h2>").Append(e.Icon.Length > 0 && SafeImage(e.Image).Length == 0 ? "<i class=\"ti " + H(e.Icon) + "\" aria-hidden=\"true\"></i> " : "").Append(H(e.Name)).Append("</h2>");
            if (e.Discount.Length > 0 && SafeImage(e.Image).Length == 0) sb.Append("<p><span class=\"gg-badge\"><i class=\"ti ti-discount-2\" aria-hidden=\"true\"></i> ").Append(H(e.Discount)).Append("</span></p>");
            if (e.Text.Length > 0) sb.Append("<div class=\"gg-text\">").Append(Render(e.Text)).Append("</div>");
            if (e.Hours.Length > 0) sb.Append("<p class=\"gg-hours\"><i class=\"ti ti-clock\" aria-hidden=\"true\"></i> ").Append(H(e.Hours).Replace("\n", "<br>")).Append("</p>");
            if (e.Address.Length > 0) sb.Append("<p class=\"gg-addr\"><i class=\"ti ti-map-pin\" aria-hidden=\"true\"></i> ").Append(H(e.Address).Replace("\n", ", ")).Append("</p>");
            var buttons = new StringBuilder();
            if (GuideChoices.Route(ctx, e, byName: true) is { Length: > 0 } map) buttons.Append(Button(map, "ti-route", ctx.T("guestguide.pub.route"), true));
            if (TelUrl(e.Phone) is { Length: > 0 } tel) buttons.Append(Button(tel, "ti-phone", ctx.T("guestguide.pub.call"), false));
            if (WhatsappUrl(e.Whatsapp) is { Length: > 0 } wa) buttons.Append(Button(wa, "ti-brand-whatsapp", "WhatsApp", true));
            if (SafeUrl(e.WebUrl) is { Length: > 0 } web) buttons.Append(Button(web, "ti-world", ctx.T("guestguide.pub.website"), web.StartsWith("https://", StringComparison.Ordinal)));
            if (buttons.Length > 0) sb.Append("<span class=\"gg-btns\">").Append(buttons).Append("</span>");
            sb.Append("</div></article>");
        }
        return sb.Append("</div>").ToString();
    }

    // ---- pieces -----------------------------------------------------------------------------------------------------

    private static string WifiCard(IPluginContext ctx, Unit unit, bool unlocked, bool compact, string? locked = null)
    {
        var sb = new StringBuilder("<div class=\"gg-quick gg-wifi").Append(compact ? "" : " gg-card gg-wifi-big").Append("\"><i class=\"ti ti-wifi\" aria-hidden=\"true\"></i><div>");
        sb.Append("<small>").Append(H(ctx.T("guestguide.pub.wifi"))).Append("</small>");
        if (unit.WifiName.Length > 0) sb.Append("<b class=\"gg-ssid\">").Append(H(unit.WifiName)).Append("</b>");
        if (unit.WifiPass.Length > 0)
        {
            if (unlocked)
                sb.Append("<span class=\"gg-pass\"><small>").Append(H(ctx.T("guestguide.pub.password"))).Append("</small><code>").Append(H(unit.WifiPass)).Append("</code></span>")
                  .Append(CopyButton(ctx, unit.WifiPass, ctx.T("guestguide.pub.copyPassword"), primary: true));
            else sb.Append(locked ?? Locked(ctx));
        }
        else if (unit.WifiName.Length > 0) sb.Append("<span class=\"gg-pass\"><small>").Append(H(ctx.T("guestguide.pub.noPassword"))).Append("</small></span>");
        if (!compact && unlocked && unit.WifiName.Length > 0 && unit.WifiQr)
        {
            // phones join a network from this code; on the phone the guest holds it is of no use, so only on the big screen-wide card
            try { sb.Append("<details class=\"gg-wifiqr\"><summary>").Append(H(ctx.T("guestguide.pub.wifiQr"))).Append("</summary>").Append(QrCode.Encode(WifiPayload(unit.WifiName, unit.WifiPass)).ToSvg()).Append("</details>"); }
            catch (ArgumentException) { /* too long for a code: leave it out */ }
        }
        return sb.Append("</div></div>").ToString();
    }

    private static string Locked(IPluginContext ctx) =>
        "<p class=\"gg-locked\"><i class=\"ti ti-lock\" aria-hidden=\"true\"></i> " + H(ctx.T("guestguide.pub.locked")) + "</p>";

    private static string Button(string href, string icon, string label, bool external, bool primary = false, bool block = false) =>
        "<a class=\"gg-btn" + (primary ? " gg-btn-primary" : "") + (block ? " gg-btn-block" : "") + "\" href=\"" + H(href) + "\"" + (external ? " target=\"_blank\" rel=\"noopener\"" : "") +
        "><i class=\"ti " + H(icon) + "\" aria-hidden=\"true\"></i> " + H(label) + "</a>";

    private static string CopyButton(IPluginContext ctx, string value, string label, bool primary = false) =>
        "<button type=\"button\" class=\"gg-btn" + (primary ? " gg-btn-primary" : "") + "\" data-gg-copy=\"" + H(value) + "\" data-gg-done=\"" + H(ctx.T("guestguide.pub.copied")) +
        "\"><i class=\"ti ti-copy\" aria-hidden=\"true\"></i> <span>" + H(label) + "</span></button>";

    public static string TitleOf(IPluginContext ctx, Section s)
    {
        if (s.Title.Trim().Length > 0) return s.Title.Trim();
        var preset = s.Get("preset");
        return preset.Length > 0 && GuideStrings.Has("guestguide.preset." + preset) ? ctx.T("guestguide.preset." + preset) : ctx.T("guestguide.kind." + s.Kind);
    }

    private static string ImageUrl(IPluginContext ctx, string url, int width)
    {
        try { return ctx.Site.ImageUrl(url, width); } catch (Exception) { return url; }
    }

    private static string? Focus(IPluginContext ctx, string url)
    {
        try { return ctx.Site.ImageFocus(url); } catch (Exception) { return null; }
    }

    /// <summary>
    /// The page inside the site's layout. The site's OWN language switch (the flag in the header) leads to the same guide page in the other language
    /// (<see cref="PluginResult.WithAlternates"/>) — a second switch of the guide's own sat beside it and was one too many.
    /// </summary>
    private static PluginResult Page(IPluginContext ctx, IReadOnlyList<string> langs, string part, string title, string? unit, string? section, string referrer = "same-origin")
    {
        var page = WithLanguages(ctx, langs, PluginResult.Page("<style>" + Css + GuestCss + "</style>" + "<section class=\"gg-wrap" + (AsApp(ctx) ? " gg-app" : "") + "\">" + part + "</section><script>" + Script + "</script>", title, null, NoIndex), unit, section);
        if (AsApp(ctx)) page = Bare(page);
        return page.WithHeader("X-Robots-Tag", "noindex, nofollow").WithHeader("Cache-Control", "private, no-store").WithHeader("Referrer-Policy", referrer);
    }

    /// <summary>The setting "Darstellung": <c>site</c> (default) inside the site's header and footer, <c>app</c> alone on the screen like an app.</summary>
    public const string ChromeKey = "chrome";
    public static bool AsApp(IPluginContext ctx) => ctx.Settings.Get(ChromeKey) == "app";

    /// <summary>The page without the site's header and footer (API 2.4); an older host keeps it in the layout — still a working guide.</summary>
    private static PluginResult Bare(PluginResult page)
    {
        try { return BareCall(page); }
        catch (MissingMethodException) { return page; }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static PluginResult BareCall(PluginResult page) => page.WithoutLayout();

    private static string Logo(IPluginContext ctx)
    {
        try { return SafeImage(ctx.Site.LogoUrl); } catch (MissingMethodException) { return ""; }
    }

    /// <summary>The row above the hero: the way back to the choice of units and — as an app — the language chips.</summary>
    private static string TopBar(IPluginContext ctx, string left, string right) =>
        left.Length == 0 && right.Length == 0 ? "" : "<div class=\"gg-top" + (left.Length == 0 ? " gg-top-end" : "") + "\">" + left + right + "</div>";

    /// <summary>
    /// The guide's OWN language chips — only as an app, where the site's header with its language switch is not on the page. Inside the layout the
    /// site's switch does it (it leads to the same guide page, <see cref="WithLanguages"/>); two switches side by side were one too many.
    /// </summary>
    private static string Languages(IPluginContext ctx, IReadOnlyList<string> locales, string? unit, string? section)
    {
        if (!AsApp(ctx) || locales.Count < 2) return "";
        var sb = new StringBuilder("<nav class=\"gg-langs\" aria-label=\"").Append(H(ctx.T("guestguide.pub.language"))).Append("\">");
        foreach (var l in locales)
            sb.Append("<a href=\"").Append(H(Url(ctx, unit, section, l))).Append("\" hreflang=\"").Append(H(l)).Append('"').Append(l == ctx.Locale ? " class=\"is-on\" aria-current=\"true\"" : "").Append('>')
              .Append(H(l.ToUpperInvariant())).Append("</a>");
        return sb.Append("</nav>").ToString();
    }

    private static PluginResult WithLanguages(IPluginContext ctx, IReadOnlyList<string> langs, PluginResult page, string? unit, string? section)
    {
        try { return page.WithAlternates(langs.Select(l => new KeyValuePair<string, string>(l, Url(ctx, unit, section, l))).ToList()); }
        catch (MissingMethodException) { return page; }      // a host before API 2.2: its switch goes to the language's home page
    }

    private static string? _script;

    /// <summary>The page's script from the DLL (copy buttons, category chips).</summary>
    public static string Script => _script ??= ReadScript();

    private static string ReadScript()
    {
        using var s = typeof(GuidePublic).Assembly.GetManifestResourceStream("MatCMS.Plugin.GuestGuide.Resources.guestguide.js");
        if (s is null) return "";
        using var r = new StreamReader(s);
        return r.ReadToEnd().Replace("</", "<\\/");
    }

    /// <summary>
    /// The guide's look. Every colour, font and corner is a variable: the guide's own (<c>--guide-accent</c> …) first, then the site's (<c>--accent</c>,
    /// <c>--ink</c>, <c>--line</c>, <c>--bg</c>, <c>--font-head</c>), then a plain fallback — so it wears the site's CI by itself.
    /// </summary>
    public const string Css = """
.gg-wrap{padding:16px 0 48px}
.gg{--gg-accent:var(--guide-accent,var(--accent,#0f766e));--gg-ink:var(--guide-ink,var(--ink,#1f2937));--gg-muted:var(--guide-muted,var(--muted,#6b7280));--gg-line:var(--guide-line,var(--line,rgba(0,0,0,.1)));--gg-bg:var(--guide-bg,var(--bg,#fff));--gg-soft:var(--guide-soft,color-mix(in srgb,var(--gg-accent) 9%,var(--gg-bg)));--gg-on-accent:var(--guide-on-accent,var(--btn-text,#fff));--gg-head:var(--guide-font-head,var(--font-head,inherit));--gg-r:var(--guide-radius,18px);
max-width:760px;margin:0 auto;padding:0 16px;color:var(--gg-ink);display:flex;flex-direction:column;gap:16px}
.gg h1,.gg h2{font-family:var(--gg-head);margin:0;line-height:1.2}
.gg h1{font-size:clamp(1.6rem,6vw,2.3rem)}.gg h2{font-size:1.1rem}
.gg small{display:block;font-size:.78rem;color:var(--gg-muted);text-transform:none;letter-spacing:0}
.gg a{color:inherit}
.gg-top{display:flex;align-items:center;justify-content:space-between;gap:12px;min-height:36px}.gg-top-end{justify-content:flex-end}
.gg-langs{display:flex;gap:4px;flex-wrap:wrap;margin-left:auto}
.gg-langs a{font-size:.75rem;font-weight:700;text-decoration:none;padding:5px 9px;border-radius:999px;border:1px solid var(--gg-line);color:var(--gg-muted)!important}
.gg-langs a.is-on{background:var(--gg-accent);border-color:var(--gg-accent);color:var(--gg-on-accent)!important}
.gg-app{padding-top:12px}
.gg-hero-logo{display:block;max-height:54px;max-width:60%;margin-bottom:12px;background:#fff;border-radius:10px;padding:6px 10px}
.gg-back{display:inline-flex;align-items:center;gap:6px;text-decoration:none;font-weight:600;color:var(--gg-accent)!important;padding:8px 0}
.gg-hero{position:relative;border-radius:var(--gg-r);overflow:hidden;background:linear-gradient(135deg,var(--gg-accent),color-mix(in srgb,var(--gg-accent) 55%,#000));color:#fff;min-height:200px;display:flex;align-items:flex-end;background-size:cover;background-position:center}
.gg-hero-img::before{content:"";position:absolute;inset:0;background:linear-gradient(180deg,rgba(0,0,0,0) 25%,rgba(0,0,0,.65))}
.gg-hero-in{position:relative;padding:24px 22px}.gg-hero h1{color:#fff}
.gg-kicker{margin:0 0 4px;font-size:.8rem;font-weight:700;letter-spacing:.08em;text-transform:uppercase;opacity:.9}
.gg-lead{margin:8px 0 0;opacity:.95;max-width:46ch}
.gg-quickbar{display:grid;gap:10px;grid-template-columns:1fr}
@media(min-width:640px){.gg-quickbar{grid-template-columns:repeat(auto-fit,minmax(220px,1fr))}}
.gg-quick{display:flex;gap:12px;align-items:flex-start;background:var(--gg-bg);border:1px solid var(--gg-line);border-radius:var(--gg-r);padding:14px 16px}
.gg-quick>.ti{font-size:24px;color:var(--gg-accent);background:var(--gg-soft);border-radius:12px;padding:8px;flex:none}
.gg-quick>div{min-width:0;flex:1;display:flex;flex-direction:column;gap:4px}
.gg-times>div{flex-direction:row;gap:22px}.gg-times b{font-size:1.15rem}
.gg-ssid{font-size:1.05rem;word-break:break-all}
.gg-pass{display:flex;align-items:baseline;gap:8px;flex-wrap:wrap}.gg-pass code{font-size:1.05rem;font-weight:700;background:var(--gg-soft);padding:3px 8px;border-radius:8px;word-break:break-all;color:var(--gg-ink)}
.gg-wifi .gg-btn{align-self:flex-start;margin-top:4px}
.gg-locked{margin:4px 0 0;font-size:.88rem;color:var(--gg-muted)}
.gg-tiles{display:grid;grid-template-columns:repeat(2,1fr);gap:12px}
@media(min-width:640px){.gg-tiles{grid-template-columns:repeat(3,1fr)}}
.gg-tile{display:flex;flex-direction:column;justify-content:space-between;gap:18px;min-height:118px;padding:16px;border-radius:var(--gg-r);background:var(--gg-bg);border:1px solid var(--gg-line);text-decoration:none;color:var(--gg-ink)!important;transition:transform .15s,box-shadow .15s}
.gg-tile:hover,.gg-tile:focus-visible{transform:translateY(-2px);box-shadow:0 10px 24px -14px rgba(0,0,0,.35)}
.gg-tile-icon .ti{font-size:26px;color:var(--gg-accent);background:var(--gg-soft);border-radius:14px;padding:10px;display:inline-block}
.gg-tile-title{font-family:var(--gg-head);font-weight:700;font-size:1.02rem;line-height:1.25}
.gg-tile-help .gg-tile-icon .ti{color:#c0392b;background:color-mix(in srgb,#c0392b 10%,var(--gg-bg))}
.gg-units h2{margin-bottom:10px}.gg-unit-list{display:flex;flex-direction:column;gap:10px}
.gg-unit{display:flex;align-items:center;gap:14px;padding:10px;border-radius:var(--gg-r);border:1px solid var(--gg-line);background:var(--gg-bg);text-decoration:none;color:var(--gg-ink)!important}
.gg-unit-img{width:72px;height:72px;border-radius:14px;background-size:cover;background-position:center;flex:none;display:grid;place-items:center}
.gg-unit-noimg{background:var(--gg-soft)}.gg-unit-noimg .ti{font-size:28px;color:var(--gg-accent)}
.gg-unit-txt{flex:1;min-width:0;display:flex;flex-direction:column;gap:2px}.gg-unit>.ti{color:var(--gg-muted)}
.gg-head{display:flex;align-items:center;gap:14px}
.gg-head-icon .ti{font-size:28px;color:var(--gg-accent);background:var(--gg-soft);border-radius:14px;padding:10px;display:inline-block}
.gg-text p{margin:0 0 .6em}.gg-text p:last-child{margin-bottom:0}.gg-text ul{margin:.2em 0 .6em;padding-left:1.2em}.gg-text a{color:var(--gg-accent)}
.gg-card{background:var(--gg-bg);border:1px solid var(--gg-line);border-radius:var(--gg-r);padding:16px}
.gg-card h2{display:flex;align-items:center;gap:8px;margin-bottom:8px}.gg-card h2 .ti{color:var(--gg-accent)}
.gg-address,.gg-secret,.gg-info{display:flex;gap:14px;align-items:flex-start}
.gg-address>.ti,.gg-secret>.ti,.gg-info>.ti{font-size:24px;color:var(--gg-accent);background:var(--gg-soft);border-radius:12px;padding:8px;flex:none}
.gg-address>div,.gg-secret>div,.gg-info>div{flex:1;min-width:0}.gg-address p{margin:2px 0 8px;font-weight:600}
.gg-pair{display:grid;grid-template-columns:1fr 1fr;gap:12px}.gg-stat b{font-size:1.4rem;font-family:var(--gg-head)}
.gg-btns{display:flex;flex-wrap:wrap;gap:8px;margin-top:8px}
.gg-btn{display:inline-flex;align-items:center;justify-content:center;gap:6px;min-height:40px;padding:8px 14px;border-radius:999px;border:1px solid var(--gg-line);background:var(--gg-bg);color:var(--gg-ink)!important;font:inherit;font-weight:600;font-size:.9rem;text-decoration:none;cursor:pointer}
.gg-btn .ti{font-size:18px}
.gg-btn-primary{background:var(--gg-accent);border-color:var(--gg-accent);color:var(--gg-on-accent)!important}
.gg-btn-block{display:flex;width:100%;min-height:48px}
.gg-btn.is-done{background:#15803d;border-color:#15803d;color:#fff!important}
.gg-stack{display:flex;flex-direction:column;gap:8px}
.gg-rules{list-style:none;margin:0;padding:0;display:grid;gap:10px;grid-template-columns:1fr}
@media(min-width:640px){.gg-rules{grid-template-columns:1fr 1fr}}
.gg-rules li{display:flex;gap:12px;align-items:flex-start;background:var(--gg-bg);border:1px solid var(--gg-line);border-radius:var(--gg-r);padding:14px}
.gg-rule-icon .ti{font-size:24px;color:var(--gg-accent);background:var(--gg-soft);border-radius:12px;padding:8px;display:inline-block}
.gg-rules .gg-text{margin-top:2px;color:var(--gg-muted);font-size:.92rem}
.gg-help{display:grid;gap:10px}
.gg-big{display:flex;align-items:center;gap:14px;padding:16px;border-radius:var(--gg-r);background:var(--gg-accent);color:var(--gg-on-accent)!important;text-decoration:none}
.gg-big .ti{font-size:28px}.gg-big b{display:block;font-size:1.08rem}.gg-big small{color:inherit;opacity:.85}
.gg-big-wa{background:#128c4a;color:#fff!important}.gg-big-sos{background:#c0392b;color:#fff!important}
.gg-chips{display:flex;gap:8px;overflow-x:auto;padding-bottom:2px;scrollbar-width:none}
.gg-chip{flex:none;border:1px solid var(--gg-line);background:var(--gg-bg);color:var(--gg-ink);border-radius:999px;padding:7px 14px;font:inherit;font-size:.88rem;font-weight:600;cursor:pointer}
.gg-chip.is-on{background:var(--gg-accent);border-color:var(--gg-accent);color:var(--gg-on-accent)}
.gg-places{display:grid;gap:14px;grid-template-columns:1fr}
@media(min-width:640px){.gg-places{grid-template-columns:1fr 1fr}}
.gg-place{background:var(--gg-bg);border:1px solid var(--gg-line);border-radius:var(--gg-r);overflow:hidden;display:flex;flex-direction:column}
.gg-place[hidden]{display:none}
.gg-place-img{position:relative;aspect-ratio:16/9;background-size:cover;background-position:center}
.gg-place-img .gg-badge{position:absolute;left:10px;bottom:10px}
.gg-place-body{padding:14px 16px 16px;display:flex;flex-direction:column;gap:6px;flex:1}
.gg-place-body p{margin:0}.gg-meta{font-size:.8rem;font-weight:700;letter-spacing:.04em;text-transform:uppercase;color:var(--gg-accent)}
.gg-hours,.gg-addr{font-size:.9rem;color:var(--gg-muted)}
.gg-badge{display:inline-flex;align-items:center;gap:4px;background:#f59e0b;color:#1f1300;border-radius:999px;padding:4px 10px;font-size:.8rem;font-weight:700}
.gg-place .gg-btns{margin-top:auto;padding-top:6px}
.gg-code{display:flex;align-items:center;gap:10px;flex-wrap:wrap;margin:6px 0 12px;padding:12px;border:1px dashed var(--gg-accent);border-radius:12px}
.gg-code b{font-size:1.2rem;letter-spacing:.06em}
.gg-wifiqr summary{cursor:pointer;color:var(--gg-accent);font-weight:600;margin-top:8px}.gg-wifiqr svg{width:180px;max-width:100%;margin-top:8px;border-radius:8px}
.gg-empty{color:var(--gg-muted)}
.gg-host-name{font-size:1.05rem}
.gg-scan{display:flex;gap:14px;align-items:center}.gg-scan .ti{font-size:34px;color:var(--gg-accent);background:var(--gg-soft);border-radius:14px;padding:10px;flex:none}.gg-scan p{margin:0;font-weight:600}
.gg-body{margin-top:4px}
""";
}
