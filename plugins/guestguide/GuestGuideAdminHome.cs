using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Back office: the overview — the section's first page (GuideAdmin). What guests see right now and what is still missing, each with the one button that
/// leads to where it is filled in: a unit without Wi-Fi or access, a help section without the host's phone, a switched-on section guests do not see
/// because it is empty, the shared times, the cards' address, the open translations. Read through the store and the choices only, never written here.
/// The two things guests notice at once (Wi-Fi, the way in) also go to the CMS dashboard's "Braucht Aufmerksamkeit".
/// </summary>
public static partial class GuideAdmin
{
    /// <summary>What the overview, the dashboard tile and the attention lines read — once, already as guests see it (GuideView's own rules).</summary>
    private sealed record Overview(IReadOnlyList<Unit> All, IReadOnlyList<Unit> Active, IReadOnlyList<Section> Sections, GuideView View)
    {
        /// <summary>
        /// A switched-on section guests see somewhere: for the house page when it is for every unit, or for at least one unit it is for. "Has content"
        /// for no unit alone would be wrong — the apartment's and the arrival's section take their content from the unit.
        /// </summary>
        public bool Shown(Section s) => s.Active && ((s.Units.Count == 0 && View.HasContent(s, null)) || View.Units.Any(u => s.AppliesTo(u.Id) && View.HasContent(s, u)));
    }

    private static async Task<Overview> OverviewAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var all = await store.UnitsAsync(ct);
        var active = all.Where(u => u.Active).ToList();
        var sections = await store.SectionsAsync(ct);
        var view = new GuideView
        {
            Units = active.Select(u => GuideChoices.WithTimes(ctx, u)).ToList(),
            Sections = sections.Where(s => s.Active).ToList(),
            Entries = (await store.AllEntriesAsync(ct)).Where(e => e.Active).ToList(),
            Locale = GuideView.DefaultLocale(ctx)
        };
        return new Overview(all, active, sections, view);
    }

    /// <summary>What a unit's guests miss at once: "WLAN fehlt", "Zugang fehlt", both — or null.</summary>
    private static string? MissingOnSite(IPluginContext ctx, Unit u) => (u.WifiName.Trim().Length == 0, u.Access.Trim().Length == 0) switch
    {
        (true, true) => ctx.T("guestguide.home.missBoth"),
        (true, false) => ctx.T("guestguide.home.missWifi"),
        (false, true) => ctx.T("guestguide.home.missAccess"),
        _ => null
    };

    private sealed record Todo(string Text, string Url, string Button);

    public static async Task<PluginResult> StartAsync(IPluginContext ctx, CancellationToken ct)
    {
        var o = await OverviewAsync(ctx, ct);
        var def = GuideView.DefaultLocale(ctx);
        var others = (await GuideChoices.LanguagesAsync(ctx, ct)).Where(l => l != def).ToList();
        var open = await MissingCountsAsync(ctx, others, ct);
        var today = GuideGuests.Today;
        var week = (await GuideGuests.AllAsync(ctx.Data, ct)).Count(g => !g.Revoked && g.Departure >= today && g.Arrival <= GuideGuests.Plus(today, 7));
        var fill = ctx.T("guestguide.home.fillIn");

        // the open points, the ones guests notice first at the top
        var todo = new List<Todo>();
        if (o.Active.Count == 0) todo.Add(new Todo(ctx.T("guestguide.home.todoNoUnit"), UnitUrl(0), ctx.T("guestguide.home.todoCreate")));
        foreach (var u in o.Active)
            if (MissingOnSite(ctx, u) is { } what) todo.Add(new Todo(u.Name + ": " + what, Section + "/access", fill));
        foreach (var s in o.Sections.Where(s => s.Active && s.Kind == SectionKind.Help && s.Get("host_phone").Trim().Length == 0))
            todo.Add(new Todo(ctx.T("guestguide.home.todoHostPhone", GuidePublic.TitleOf(ctx, s)), SectionUrl(s.Id), fill));
        if (o.Active.Any(u => GuideChoices.TimesMode(u) == GuideChoices.TimesHouse)
            && Line(ctx.Settings.Get(GuideChoices.HouseCheckInKey), 40).Length == 0 && Line(ctx.Settings.Get(GuideChoices.HouseCheckOutKey), 40).Length == 0)
            todo.Add(new Todo(ctx.T("guestguide.home.todoHouseTimes"), Section + "/" + SettingsUrl(GuestGuidePlugin.GroupStay), fill));
        if (GuestUrlUnused(ctx) is not null)
            todo.Add(new Todo(ctx.T("guestguide.home.todoGuestUrl"), Section + "/" + SettingsUrl(GuestGuidePlugin.GroupCards), ctx.T("guestguide.home.change")));
        var empty = o.Sections.Where(s => s.Active && !o.Shown(s)).ToList();
        foreach (var s in empty)
        {
            // covered by the lines above: a help section without a phone, the apartment's section while there is no unit
            if (s.Kind == SectionKind.Help && s.Get("host_phone").Trim().Length == 0) continue;
            if (s.Kind == SectionKind.Apartment && o.Active.Count == 0) continue;
            todo.Add(new Todo(ctx.T("guestguide.home.todoEmpty", GuidePublic.TitleOf(ctx, s)), SectionUrl(s.Id), fill));
        }
        foreach (var (lang, n) in open.Where(x => x.Value > 0))
            todo.Add(new Todo(ctx.T("guestguide.home.todoTranslations", GuideLanguages.Name(lang), n), Section + "/translations?lang=" + lang, ctx.T("guestguide.tr.translate")));

        var hidden = o.All.Count - o.Active.Count;
        var stats = new List<UiStat>
        {
            Ui.Stat(ctx.T("guestguide.home.statUnits"), I(o.Active.Count), hidden > 0 ? ctx.T("guestguide.home.statHidden", hidden) : null, href: Section + "/units"),
            Ui.Stat(ctx.T("guestguide.home.statGuests"), I(week), null, href: Section + "/guests"),
            Ui.Stat(ctx.T("guestguide.home.statEmpty"), I(empty.Count), null, empty.Count > 0 ? UiTone.Warning : UiTone.Default, Section + "/sections")
        };
        if (others.Count > 0)
        {
            var missing = open.Values.Sum();
            stats.Add(Ui.Stat(ctx.T("guestguide.home.statTranslations"), I(missing), null, missing > 0 ? UiTone.Warning : UiTone.Default, Section + "/translations"));
        }

        UiNode list = todo.Count == 0
            ? Ui.Alert(ctx.T("guestguide.home.allReady"), UiTone.Success)
            : Ui.Table(new[] { Ui.Column(ctx.T("guestguide.home.todoWhat")), Ui.Column("", actions: true) },
                todo.Select(t => Ui.Row(Ui.Text(t.Text) with { Inline = true }, Ui.Button(t.Button, t.Url, UiButtonKind.Ghost, small: true))));
        var head = Ui.PageHead(null, null,
            Ui.Button(ctx.T("guestguide.admin.open"), GuidePublic.Root, UiButtonKind.Ghost, "ti-external-link") with { NewTab = true },
            o.Active.Count > 0 ? Ui.Button(ctx.T("guestguide.home.printCards"), Section + "/print", UiButtonKind.Ghost, "ti-printer") : null,
            o.Active.Count > 0 ? Ui.Button(ctx.T("guestguide.admin.newGuest"), GuestUrl(0), icon: "ti-plus") : null);
        return PluginResult.Page(Ui.Stack(head, Ui.Stats(stats.ToArray()), Ui.Card(ctx.T("guestguide.home.todo"), list)), ctx.T("guestguide.home.title"));
    }

    /// <summary>
    /// "Braucht Aufmerksamkeit" on the CMS dashboard: a unit whose guests find no Wi-Fi or no way in. One line for one unit, one line for several (a house
    /// of eight apartments must not fill the dashboard).
    /// </summary>
    public static async Task<IEnumerable<AttentionNote>> AttentionAsync(IPluginContext ctx, CancellationToken ct)
    {
        var missing = (await new GuideStore(ctx.Data).UnitsAsync(ct)).Where(u => u.Active)
            .Select(u => (Unit: u, What: MissingOnSite(ctx, u))).Where(x => x.What is not null).ToList();
        if (missing.Count == 0) return Array.Empty<AttentionNote>();
        var note = missing.Count == 1
            ? new AttentionNote(ctx.T("guestguide.home.attentionOne", missing[0].Unit.Name), missing[0].What!, Section + "/access")
            : new AttentionNote(ctx.T("guestguide.nav"), ctx.T("guestguide.home.attentionMany", missing.Count), Section);
        return new[] { note with { Tone = UiTone.Warning, Icon = "ti-wifi" } };
    }
}
