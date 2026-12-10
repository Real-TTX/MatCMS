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

    public static void Register(IPluginBuilder b)
    {
        b.Admin.Section("guestguide.nav", "ti-book-2", AdminGroup.Content, 45)
            .Page("units", null, UnitsAsync)
            .Page("units/{id}", null, UnitAsync)
            .Page("units/{id}/card", null, CardAsync)
            .Page("units/{id}/qr", null, QrAsync)
            .Page("access", null, AccessAsync)
            .Page("guests", null, GuestsAsync)
            .Page("guests/{id}", null, GuestAsync)
            .Page("onboarding", null, OnboardingAsync)
            .Page("sections", null, SectionsAsync)
            .Page("sections/{id}", null, SectionAsync)
            .Page("entries/{id}", null, EntryAsync)
            .Page("translations", null, TranslationsAsync)
            .Page("languages", null, LanguagesAsync)
            .Page("print", null, PrintAsync)
            .Link("guestguide.admin.units", "units", "ti-home", "guestguide.nav.content", false, "units/{id}", "units/{id}/card")
            .Link("guestguide.admin.sections", "sections", "ti-layout-grid", null, false, "sections/{id}", "entries/{id}")
            .Link("guestguide.admin.translations", "translations", "ti-language")
            .Link("guestguide.admin.guests", "guests", "ti-users", "guestguide.nav.guests", false, "guests/{id}")
            .Link("guestguide.admin.onboardingNav", "onboarding", "ti-list-numbers")
            .Link("guestguide.admin.access", "access", "ti-wifi", "guestguide.nav.onsite")
            .Link("guestguide.admin.print", "print", "ti-printer")
            // the settings' groups are the host's sub-menu of that page (one group at a time); the languages depend on the site and are a page of their own
            .Link("guestguide.admin.settingsNav", "_settings", "ti-settings", "guestguide.nav.settings")
            .Link("guestguide.admin.languages", "languages", "ti-world");
        b.Admin.Tile(TileAsync);
    }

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

    // ---- units ----------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> UnitsAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var req = ctx.Request;
        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "up" or "down" when long.TryParse(req.F("id"), out var mid):
                    await GuideActions.MoveAsync(store.Units, DataQuery.Everything, mid, req.Action == "up" ? -1 : 1, ct);
                    return PluginResult.Redirect(Section + "/units");
                case "import":
                {
                    var chosen = req.Form.Where(kv => kv.Key.StartsWith("src_", StringComparison.Ordinal) && On(kv.Value)).Select(kv => kv.Key[4..]).ToHashSet();
                    if (chosen.Count == 0) return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.importNone"), true);
                    var (created, updated) = await GuideActions.ImportAsync(ctx, chosen, ct);
                    return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.imported", created, updated));
                }
            }
            return PluginResult.Redirect(Section + "/units");
        }

        var units = await store.UnitsAsync(ct);
        var rows = units.Select((u, i) => Ui.RowFor(u.Name + " " + u.Slug,
            Ui.Stack(Ui.Link(u.Name, UnitUrl(u.Id)), u.Summary.Length > 0 ? Ui.Muted(u.Summary) : null),
            Ui.Text("/guide/" + u.Slug) with { Inline = true, Mono = true },
            Ui.Text(TimesLabel(ctx, u)) with { Inline = true },
            Ui.Text(u.WifiName.Length > 0 ? u.WifiName : "—") with { Inline = true },
            u.Active ? Ui.Badge(ctx.T("guestguide.admin.on"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.admin.off")),
            Ui.Inline(
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", I(u.Id), icon: "ti-arrow-up") : null,
                i < units.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", I(u.Id), icon: "ti-arrow-down") : null,
                Ui.Button(ctx.T("guestguide.admin.cardA6"), UnitUrl(u.Id) + "/card", UiButtonKind.Ghost, "ti-qrcode", small: true) with { IconOnly = true, NewTab = true },
                Ui.Button(ctx.T("guestguide.admin.edit"), UnitUrl(u.Id), UiButtonKind.Ghost, "ti-pencil", small: true))));
        var table = Ui.Table(new[]
            {
                Ui.Column(ctx.T("guestguide.field.name")), Ui.Column(ctx.T("guestguide.admin.address")), Ui.Column(ctx.T("guestguide.admin.times")),
                Ui.Column(ctx.T("guestguide.field.wifiName")) with { Phone = false }, Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true)
            },
            rows, searchPlaceholder: units.Count > 8 ? ctx.T("guestguide.admin.search") : null, emptyText: ctx.T("guestguide.admin.noUnits")) with
        {
            Below = new UiNode[] { Ui.Button(ctx.T("guestguide.admin.newUnit"), UnitUrl(0), icon: "ti-plus") }
        };

        var nodes = new List<UiNode?>
        {
            Ui.PageHead(null, null, Ui.Button(ctx.T("guestguide.admin.open"), GuidePublic.Root, UiButtonKind.Ghost, "ti-external-link") with { NewTab = true }),
            table
        };
        var offered = await GuideActions.OfferedAsync(ctx, ct);
        if (offered.Count > 0)
        {
            var known = units.Select(u => u.Source).Where(s => s.Length > 0).ToHashSet();
            var boxes = offered.Select(o => (UiNode)Ui.Checkbox("src_" + o.Origin, o.Name + (o.House.Length > 0 ? " · " + o.House : "") + (known.Contains(o.Origin) ? " (" + ctx.T("guestguide.admin.importKnown") + ")" : ""),
                !known.Contains(o.Origin))).ToList();
            boxes.Insert(0, Ui.Muted(ctx.T("guestguide.admin.importHelp")));
            boxes.Add(Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.importButton"), name: "action", value: "import", icon: "ti-download")));
            nodes.Add(Ui.Card(ctx.T("guestguide.admin.importTitle"), Ui.Form(boxes.ToArray())));
        }
        return PluginResult.Page(Ui.Stack(nodes.ToArray()), ctx.T("guestguide.admin.units"));
    }

    /// <summary>The times a guest sees, for the list: "14:00 – 10:00", with the house's or "—".</summary>
    private static string TimesLabel(IPluginContext ctx, Unit u)
    {
        var shown = GuideChoices.WithTimes(ctx, u);
        var times = shown.CheckIn.Length == 0 && shown.CheckOut.Length == 0 ? "—" : (shown.CheckIn.Length > 0 ? shown.CheckIn : "…") + " – " + (shown.CheckOut.Length > 0 ? shown.CheckOut : "…");
        return GuideChoices.TimesMode(u) switch
        {
            GuideChoices.TimesHouse => times + " (" + ctx.T("guestguide.admin.timesOfHouse") + ")",
            GuideChoices.TimesNone => ctx.T("guestguide.times.none"),
            _ => times
        };
    }

    public static async Task<PluginResult> UnitAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var id = Id(ctx);
        var unit = id > 0 ? await store.UnitAsync(id, ct) : null;
        if (id > 0 && unit is null) return PluginResult.Redirect(Section + "/units");
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var (lang, def, isDefault) = Language(ctx, langs);
        if (unit is null) (lang, isDefault) = (def, true);
        var req = ctx.Request;
        string? error = null;
        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "save":
                {
                    var values = isDefault
                        ? Posted(ctx, GuideActions.UnitFieldNames, "wifi_qr", "active")
                        : Posted(ctx, GuideStore.Translatable["unit"]);
                    var r = await GuideActions.SaveUnitAsync(ctx, unit?.Id ?? 0, values, lang, ct);
                    if (r.Error is null) return PluginResult.Redirect(UnitUrl(r.Id) + (isDefault ? "" : "?lang=" + lang), ctx.T("guestguide.admin.saved"));
                    error = r.Error;
                    break;
                }
                case "newKey" when unit is not null:
                    await GuideActions.NewQrKeyAsync(ctx, unit.Id, ct);
                    return PluginResult.Redirect(UnitUrl(unit.Id), ctx.T("guestguide.admin.keyRenewed"));
                case "delete" when unit is not null:
                    await GuideActions.DeleteUnitAsync(ctx, unit.Id, ct);
                    return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.deleted", unit.Name));
            }
        }

        string V(string field, string current) => req.IsPost && req.Form.ContainsKey(field) ? req.F(field) : current;
        bool B(string field, bool current) => req.IsPost ? On(req.F(field)) : current;
        var alert = error is null ? null : Ui.Alert(error, UiTone.Error);

        if (!isDefault)
        {
            var tr = (await store.TextsOfAsync("unit", unit!.Id, ct)).GetValueOrDefault(lang) ?? new Dictionary<string, string>();
            string T(string f) => V(f, tr.GetValueOrDefault(f) ?? "");
            var translated = Ui.Form(
                alert, Ui.Hidden("lang", lang),
                Ui.Columns(new UiNode?[]
                {
                    LanguageTabs(ctx, langs, UnitUrl(unit.Id), lang, def),
                    Ui.Alert(ctx.T("guestguide.admin.translateHelp", GuideLanguages.Name(lang))),
                    Ui.Card(ctx.T("guestguide.admin.cardGeneral"),
                        Ui.Input("name", ctx.T("guestguide.field.name"), T("name")) with { MaxLength = 120, Placeholder = unit.Name },
                        Ui.Input("summary", ctx.T("guestguide.field.summary"), T("summary")) with { MaxLength = 300, Placeholder = unit.Summary }),
                    Ui.Card(ctx.T("guestguide.admin.stay"),
                        Ui.TextArea("checkout_notes", ctx.T("guestguide.field.checkoutNotes"), T("checkout_notes"), 3) with { Placeholder = unit.CheckoutNotes },
                        Ui.TextArea("appliances", ctx.T("guestguide.field.appliances"), T("appliances"), 5) with { Placeholder = unit.Appliances }),
                    Ui.Card(ctx.T("guestguide.admin.secrets"),
                        Ui.TextArea("access", ctx.T("guestguide.field.access"), T("access"), 3) with { Placeholder = unit.Access }),
                    Ui.Card(ctx.T("guestguide.admin.onboardingCard"),
                        Ui.TextArea("ob_travel", ctx.T("guestguide.field.obTravel"), T("ob_travel"), 3) with { Placeholder = unit.ObTravel },
                        Ui.TextArea("ob_checkin", ctx.T("guestguide.field.obCheckin"), T("ob_checkin"), 2) with { Placeholder = unit.ObCheckin },
                        Ui.TextArea("ob_keys", ctx.T("guestguide.field.obKeys"), T("ob_keys"), 2) with { Placeholder = unit.ObKeys })
                }, new UiNode?[] { FormatHelp(ctx) }),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                    Ui.Button(ctx.T("guestguide.admin.backToUnits"), Section + "/units", UiButtonKind.Ghost)));
            return PluginResult.Page(translated, unit.Name);
        }

        var houseIn = ctx.Settings.Get(GuideChoices.HouseCheckInKey);
        var houseOut = ctx.Settings.Get(GuideChoices.HouseCheckOutKey);
        var houseTimes = houseIn.Length == 0 && houseOut.Length == 0 ? ctx.T("guestguide.times.houseEmpty")
            : (houseIn.Length > 0 ? houseIn : "…") + " – " + (houseOut.Length > 0 ? houseOut : "…");
        var main = new UiNode?[]
        {
            Ui.Card(ctx.T("guestguide.admin.cardGeneral"),
                Ui.Input("name", ctx.T("guestguide.field.name"), V("name", unit?.Name ?? "")) with { Required = true, MaxLength = 120, Placeholder = ctx.T("guestguide.field.namePlaceholder") },
                Ui.Input("summary", ctx.T("guestguide.field.summary"), V("summary", unit?.Summary ?? "")) with { MaxLength = 300, Help = ctx.T("guestguide.field.summaryHelp") },
                Ui.Image("image", ctx.T("guestguide.field.image"), V("image", unit?.Image ?? "")),
                Ui.Input("slug", ctx.T("guestguide.field.slug"), V("slug", unit?.Slug ?? "")) with { MaxLength = 60, Help = ctx.T("guestguide.field.slugHelp") },
                Ui.Checkbox("active", ctx.T("guestguide.field.active"), B("active", unit?.Active ?? true))),
            Ui.Card(ctx.T("guestguide.admin.stay"),
                Ui.Select("times_mode", ctx.T("guestguide.field.timesMode"), V("times_mode", unit is null ? GuideChoices.TimesHouse : GuideChoices.TimesMode(unit)),
                    Ui.Option(GuideChoices.TimesHouse, ctx.T("guestguide.times.house", houseTimes)), Ui.Option(GuideChoices.TimesOwn, ctx.T("guestguide.times.own")),
                    Ui.Option(GuideChoices.TimesNone, ctx.T("guestguide.times.none"))) with { Help = ctx.T("guestguide.field.timesModeHelp") },
                Ui.Input("check_in", ctx.T("guestguide.field.checkIn"), V("check_in", unit?.CheckIn ?? "")) with { MaxLength = 40, Placeholder = "15:00", Help = ctx.T("guestguide.field.ownTimesHelp") },
                Ui.Input("check_out", ctx.T("guestguide.field.checkOut"), V("check_out", unit?.CheckOut ?? "")) with { MaxLength = 40, Placeholder = "10:00" },
                Ui.TextArea("checkout_notes", ctx.T("guestguide.field.checkoutNotes"), V("checkout_notes", unit?.CheckoutNotes ?? ""), 3),
                Ui.TextArea("appliances", ctx.T("guestguide.field.appliances"), V("appliances", unit?.Appliances ?? ""), 5) with { Help = ctx.T("guestguide.field.appliancesHelp") }),
            Ui.Card(ctx.T("guestguide.admin.secrets"),
                Ui.Input("wifi_name", ctx.T("guestguide.field.wifiName"), V("wifi_name", unit?.WifiName ?? "")) with { MaxLength = 100 },
                Ui.Input("wifi_pass", ctx.T("guestguide.field.wifiPass"), V("wifi_pass", unit?.WifiPass ?? "")) with { MaxLength = 100, Help = ctx.T("guestguide.field.wifiPassHelp") },
                Ui.Checkbox("wifi_qr", ctx.T("guestguide.field.wifiQr"), B("wifi_qr", unit?.WifiQr ?? true)),
                Ui.TextArea("access", ctx.T("guestguide.field.access"), V("access", unit?.Access ?? ""), 3) with { Help = ctx.T("guestguide.field.accessHelp") },
                Ui.Select("secret_mode", ctx.T("guestguide.field.secretMode"), V("secret_mode", unit?.SecretMode ?? "key"),
                    Ui.Option("key", ctx.T("guestguide.field.secretKey")), Ui.Option("open", ctx.T("guestguide.field.secretOpen"))) with { Help = ctx.T("guestguide.field.secretHelp") }),
            Ui.Card(ctx.T("guestguide.admin.onboardingCard"),
                Ui.Muted(ctx.T("guestguide.admin.onboardingHelp")),
                Ui.TextArea("ob_travel", ctx.T("guestguide.field.obTravel"), V("ob_travel", unit?.ObTravel ?? ""), 3) with { Help = ctx.T("guestguide.field.obTravelHelp") },
                Ui.TextArea("ob_checkin", ctx.T("guestguide.field.obCheckin"), V("ob_checkin", unit?.ObCheckin ?? ""), 2) with { Help = ctx.T("guestguide.field.obCheckinHelp") },
                Ui.TextArea("ob_keys", ctx.T("guestguide.field.obKeys"), V("ob_keys", unit?.ObKeys ?? ""), 2) with { Help = ctx.T("guestguide.field.obKeysHelp") })
        };
        // the side is OUTSIDE the form: "new QR key" is an action of its own and must not post (and lose) what is typed on the left
        var side = new List<UiNode?>();
        if (unit is not null)
        {
            var cardUrl = GuidePrint.CardUrl(ctx, unit, def);
            side.Add(Ui.Card(ctx.T("guestguide.admin.qr"),
                Ui.Img(UnitUrl(unit.Id) + "/qr", ctx.T("guestguide.admin.qr"), 200),
                Ui.KeyValue((ctx.T("guestguide.admin.qrLink"), cardUrl)),
                Ui.Muted(ctx.T("guestguide.admin.qrHelp")),
                Ui.Inline(
                    Ui.Button(ctx.T("guestguide.admin.cardA6"), UnitUrl(unit.Id) + "/card", UiButtonKind.Primary, "ti-file-type-pdf", small: true) with { NewTab = true },
                    Ui.Button(ctx.T("guestguide.admin.cardTent"), UnitUrl(unit.Id) + "/card?format=tent", UiButtonKind.Ghost, "ti-file-type-pdf", small: true) with { NewTab = true },
                    Ui.Button(ctx.T("guestguide.admin.view"), GuidePublic.Url(ctx, unit.Slug, null, def) + "?k=" + Uri.EscapeDataString(unit.QrKey), UiButtonKind.Ghost, "ti-external-link", small: true) with { NewTab = true }),
                Ui.Action(ctx.T("guestguide.admin.newKey"), "newKey", null, UiButtonKind.Ghost, ctx.T("guestguide.admin.newKeyConfirm"), "ti-refresh") with { WithLabel = true }));
            if (unit.Source.Length > 0) side.Add(Ui.Card(ctx.T("guestguide.admin.source"), Ui.Muted(ctx.T("guestguide.admin.fromSource", SourceName(ctx, unit.Source)))));
        }
        side.Add(FormatHelp(ctx));
        var form = Ui.Form(
            new UiNode?[] { alert, Ui.Hidden("lang", lang) }.Concat(main).Append(
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                Ui.Button(ctx.T("guestguide.admin.backToUnits"), Section + "/units", UiButtonKind.Ghost),
                unit is null ? null : Ui.Submit(ctx.T("guestguide.admin.delete"), UiButtonKind.Danger, "action", "delete", ctx.T("guestguide.admin.deleteUnitConfirm", unit.Name), "ti-trash"))).ToArray())
            with { Action = UnitUrl(unit?.Id ?? 0) };
        return PluginResult.Page(Ui.Columns(new UiNode?[] { unit is null ? null : LanguageTabs(ctx, langs, UnitUrl(unit.Id), lang, def), form }, side),
            unit?.Name ?? ctx.T("guestguide.admin.newUnit"));
    }

    /// <summary>"booking:nada" → "Buchungen · nada": the other plugin by its name, the unit by its key there.</summary>
    private static string SourceName(IPluginContext ctx, string source)
    {
        var i = source.IndexOf(':');
        var plugin = i > 0 ? source[..i] : source;
        var name = plugin == "booking" ? ctx.T("guestguide.admin.sourceBooking") : plugin;
        return i > 0 ? name + " · " + source[(i + 1)..] : name;
    }

    /// <summary>The QR code of a unit's card as a picture (the card's link with its key — back office only).</summary>
    public static async Task<PluginResult> QrAsync(IPluginContext ctx, CancellationToken ct)
    {
        var unit = await new GuideStore(ctx.Data).UnitAsync(Id(ctx), ct);
        if (unit is null) return PluginResult.NotFound();
        var svg = QrCode.Encode(GuidePrint.CardUrl(ctx, unit, GuideView.DefaultLocale(ctx))).ToSvg();
        return PluginResult.File(System.Text.Encoding.UTF8.GetBytes(svg), "image/svg+xml").WithHeader("Cache-Control", "no-store");
    }

    /// <summary>The PDF of one unit's card (<c>?format=tent</c> the tent card, <c>?lang=</c> its language, <c>?en=1</c> with English underneath).</summary>
    public static async Task<PluginResult> CardAsync(IPluginContext ctx, CancellationToken ct)
    {
        var unit = await new GuideStore(ctx.Data).UnitAsync(Id(ctx), ct);
        if (unit is null) return PluginResult.NotFound();
        return await PdfAsync(ctx, new[] { unit }, "guestguide-" + unit.Slug, ct);
    }

    private static async Task<PluginResult> PdfAsync(IPluginContext ctx, IReadOnlyList<Unit> units, string name, CancellationToken ct)
    {
        var format = ctx.Request.Q("format") == GuidePrint.FormatTent ? GuidePrint.FormatTent : GuidePrint.FormatCard;
        var def = GuideView.DefaultLocale(ctx);
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var lang = langs.Contains(ctx.Request.Q("lang")) ? ctx.Request.Q("lang") : def;
        var bytes = await GuidePrint.PdfAsync(ctx, units, format, lang, On(ctx.Request.Q("en")), ct);
        return PluginResult.File(bytes, "application/pdf").WithHeader("Content-Disposition", $"inline; filename=\"{name}-{format}.pdf\"").WithHeader("Cache-Control", "no-store");
    }

    // ---- Wi-Fi and access, for the phone ---------------------------------------------------------------------------------

    /// <summary>
    /// Every unit as one small card with what changes most and is typed on the spot, standing in the apartment with the phone: Wi-Fi name and password,
    /// the way in. Each card saves on its own (a guest guide of eight apartments is filled in one after another). The default language only — the access
    /// text in other languages is on the unit's own page.
    /// </summary>
    public static async Task<PluginResult> AccessAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var req = ctx.Request;
        if (req.IsPost && req.Action == "save" && long.TryParse(req.F("id"), out var id) && await store.UnitAsync(id, ct) is { } unit)
        {
            var values = Posted(ctx, new[] { "wifi_name", "wifi_pass", "access" });
            values["wifi_qr"] = On(req.F("wifi_qr")) ? "1" : "0";
            var r = await GuideActions.SaveUnitAsync(ctx, unit.Id, values, GuideView.DefaultLocale(ctx), ct);
            return PluginResult.Redirect(Section + "/access", r.Error ?? ctx.T("guestguide.admin.savedUnit", unit.Name), r.Error is not null);
        }
        var units = await store.UnitsAsync(ct);
        var nodes = new List<UiNode?>();
        if (units.Count == 0) nodes.Add(Ui.Empty(ctx.T("guestguide.admin.noUnits")));
        foreach (var u in units)
            nodes.Add(Ui.Card(u.Name + (u.Active ? "" : " · " + ctx.T("guestguide.admin.off")),
                Ui.Form(
                    Ui.Hidden("id", I(u.Id)),
                    Ui.Input("wifi_name", ctx.T("guestguide.field.wifiName"), u.WifiName) with { MaxLength = 100, Id = "wn" + I(u.Id) },
                    Ui.Input("wifi_pass", ctx.T("guestguide.field.wifiPass"), u.WifiPass) with { MaxLength = 100, Id = "wp" + I(u.Id) },
                    Ui.Checkbox("wifi_qr", ctx.T("guestguide.field.wifiQr"), u.WifiQr) with { Id = "wq" + I(u.Id) },
                    Ui.TextArea("access", ctx.T("guestguide.field.access"), u.Access, 3) with { Help = ctx.T("guestguide.field.accessHelp"), Id = "ac" + I(u.Id) },
                    Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                        Ui.Button(ctx.T("guestguide.admin.openUnit"), UnitUrl(u.Id), UiButtonKind.Ghost, "ti-pencil")))));
        return PluginResult.Page(Ui.Stack(nodes.ToArray()), ctx.T("guestguide.admin.access"));
    }

    // ---- print all ------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> PrintAsync(IPluginContext ctx, CancellationToken ct)
    {
        var units = (await new GuideStore(ctx.Data).UnitsAsync(ct)).Where(u => u.Active).ToList();
        // the form posts (every back-office form does); the PDF itself is the GET address it leads to
        if (ctx.Request.IsPost)
            return PluginResult.Redirect(Section + "/print?pdf=1&format=" + Uri.EscapeDataString(ctx.Request.F("format")) + "&lang=" + Uri.EscapeDataString(ctx.Request.F("lang"))
                                         + (On(ctx.Request.F("en")) ? "&en=1" : ""));
        if (ctx.Request.Q("pdf") == "1")
        {
            if (units.Count == 0) return PluginResult.Redirect(Section + "/print", ctx.T("guestguide.admin.noUnits"), true);
            return await PdfAsync(ctx, units, "guestguide-all", ct);
        }
        var def = GuideView.DefaultLocale(ctx);
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var form = Ui.Form(
            Ui.Select("format", ctx.T("guestguide.admin.format"), GuidePrint.FormatCard,
                Ui.Option(GuidePrint.FormatCard, ctx.T("guestguide.admin.cardA6")), Ui.Option(GuidePrint.FormatTent, ctx.T("guestguide.admin.cardTent"))),
            langs.Count > 1 ? Ui.Select("lang", ctx.T("guestguide.admin.cardLang"), def, langs.Select(l => Ui.Option(l, GuideLanguages.Name(l))).ToArray()) : Ui.Hidden("lang", def),
            Ui.Checkbox("en", ctx.T("guestguide.admin.cardEnglish"), false),
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.makePdf"), icon: "ti-file-type-pdf"))) with { Action = Section + "/print" };
        return PluginResult.Page(Ui.Columns(
                new UiNode?[] { Ui.Card(ctx.T("guestguide.admin.printAll", units.Count), Ui.Muted(ctx.T("guestguide.admin.printHelp")), form) },
                new UiNode?[]
                {
                    Ui.Card(ctx.T("guestguide.admin.guestUrl"), Ui.KeyValue((ctx.T("guestguide.admin.qrLinkBase"), GuidePrint.GuestBase(ctx, def))),
                        Ui.Muted(ctx.T("guestguide.admin.guestUrlHelp")),
                        Ui.Button(ctx.T("guestguide.admin.cardSettings"), Section + "/" + SettingsUrl(GuestGuidePlugin.GroupCards), UiButtonKind.Ghost, "ti-settings", small: true))
                }),
            ctx.T("guestguide.admin.print"));
    }

    // ---- sections -------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> SectionsAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var req = ctx.Request;
        if (req.IsPost && long.TryParse(req.F("id"), out var sid) && await store.SectionAsync(sid, ct) is { } target)
        {
            switch (req.Action)
            {
                case "up" or "down":
                    await GuideActions.MoveAsync(store.Sections, DataQuery.Everything, target.Id, req.Action == "up" ? -1 : 1, ct);
                    break;
                case "toggle":
                    await store.Sections.UpdateAsync(target.Id, new Dictionary<string, object?> { ["active"] = target.Active ? 0L : 1L }, ct);
                    break;
            }
            return PluginResult.Redirect(Section + "/sections");
        }

        var sections = await store.SectionsAsync(ct);
        var units = await store.UnitsAsync(ct);
        var entries = await store.AllEntriesAsync(ct);
        var rows = sections.Select((s, i) => Ui.RowFor(GuidePublic.TitleOf(ctx, s) + " " + s.Kind,
            Ui.Link(GuidePublic.TitleOf(ctx, s), SectionUrl(s.Id)),
            Ui.Text(ctx.T("guestguide.kind." + s.Kind + ".name")) with { Inline = true },
            Ui.Text(s.Units.Count == 0 ? ctx.T("guestguide.admin.allUnits") : string.Join(", ", units.Where(u => s.Units.Contains(u.Id)).Select(u => u.Name))) with { Inline = true },
            SectionKind.HasEntries(s.Kind) ? I(entries.Count(e => e.SectionId == s.Id)) : "—",
            s.Active ? Ui.Badge(ctx.T("guestguide.admin.on"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.admin.off")),
            Ui.Inline(
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", I(s.Id), icon: "ti-arrow-up") : null,
                i < sections.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", I(s.Id), icon: "ti-arrow-down") : null,
                Ui.Action(s.Active ? ctx.T("guestguide.admin.switchOff") : ctx.T("guestguide.admin.switchOn"), "toggle", I(s.Id), icon: s.Active ? "ti-eye-off" : "ti-eye"),
                Ui.Button(ctx.T("guestguide.admin.edit"), SectionUrl(s.Id), UiButtonKind.Ghost, "ti-pencil", small: true))));
        var table = Ui.Table(new[]
            {
                Ui.Column(ctx.T("guestguide.field.title")), Ui.Column(ctx.T("guestguide.field.kind")), Ui.Column(ctx.T("guestguide.admin.forUnits")),
                Ui.Column(ctx.T("guestguide.admin.entries"), right: true), Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true)
            },
            rows, emptyText: ctx.T("guestguide.admin.noSections")) with
        {
            Below = new UiNode[] { Ui.Button(ctx.T("guestguide.admin.newSection"), "#", icon: "ti-plus") with { Opens = "gg-new-section" } }
        };
        var add = Ui.Form(
            Ui.Select("kind", ctx.T("guestguide.field.kind"), SectionKind.Places, SectionKind.All.Select(k => Ui.Option(k, ctx.T("guestguide.kind." + k + ".name"))).ToArray())
                with { Help = ctx.T("guestguide.admin.kindsHelp") },
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.newSection"), icon: "ti-plus"))) with { Action = SectionUrl(0) };
        return PluginResult.Page(Ui.Stack(table, Ui.Dialog("gg-new-section", ctx.T("guestguide.admin.newSection"), add)), ctx.T("guestguide.admin.sections"));
    }

    public static async Task<PluginResult> SectionAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var id = Id(ctx);
        var section = id > 0 ? await store.SectionAsync(id, ct) : null;
        if (id > 0 && section is null) return PluginResult.Redirect(Section + "/sections");
        var req = ctx.Request;
        var kind = section?.Kind ?? (SectionKind.IsKnown(req.F("kind")) ? req.F("kind") : SectionKind.IsKnown(req.Q("kind")) ? req.Q("kind") : SectionKind.Text);
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var (lang, def, isDefault) = Language(ctx, langs);
        if (section is null) (lang, isDefault) = (def, true);
        var units = await store.UnitsAsync(ct);
        string? error = null;
        if (req.IsPost && req.Action is "save" or "delete" or "up" or "down" or "deleteEntry")
        {
            switch (req.Action)
            {
                case "save":
                {
                    Dictionary<string, string> values;
                    if (isDefault)
                    {
                        values = Posted(ctx, GuideActions.SectionFieldNames.Where(f => f != "units"), "active");
                        if (PostedUnits(ctx, units) is { } chosen) values["units"] = chosen;
                        else { error = ctx.T("guestguide.err.noUnitChosen"); break; }
                    }
                    else values = Posted(ctx, GuideStore.Translatable["section"]);
                    var r = await GuideActions.SaveSectionAsync(ctx, section?.Id ?? 0, kind, values, lang, ct);
                    if (r.Error is null) return PluginResult.Redirect(SectionUrl(r.Id) + (isDefault ? "" : "?lang=" + lang), ctx.T("guestguide.admin.saved"));
                    error = r.Error;
                    break;
                }
                case "delete" when section is not null:
                    await GuideActions.DeleteSectionAsync(ctx, section.Id, ct);
                    return PluginResult.Redirect(Section + "/sections", ctx.T("guestguide.admin.deleted", GuidePublic.TitleOf(ctx, section)));
                case "up" or "down" when section is not null && long.TryParse(req.F("id"), out var eid):
                    await GuideActions.MoveAsync(store.Entries, DataQuery.Everything.Eq("section_id", section.Id), eid, req.Action == "up" ? -1 : 1, ct);
                    return PluginResult.Redirect(SectionUrl(section.Id) + (isDefault ? "" : "?lang=" + lang));
                case "deleteEntry" when section is not null && long.TryParse(req.F("id"), out var did):
                    await GuideActions.DeleteEntryAsync(ctx, did, ct);
                    return PluginResult.Redirect(SectionUrl(section.Id), ctx.T("guestguide.admin.entryDeleted"));
            }
        }
        // a POST from the "new section" form of the list carries only the kind: show the empty form for it
        var fromList = req.IsPost && req.Action.Length == 0;
        var posted = req.IsPost && !fromList;
        string V(string field, string current) => posted && req.Form.ContainsKey(field) ? req.F(field) : current;
        var title = section is null ? ctx.T("guestguide.admin.newSectionOf", ctx.T("guestguide.kind." + kind + ".name")) : GuidePublic.TitleOf(ctx, section);
        var alert = error is null ? null : Ui.Alert(error, UiTone.Error);

        // the entries (the restaurants, the rules …) FIRST: they are what is added most, and on a phone the section's own form below would mean scrolling past it every time
        var main = new List<UiNode?> { section is null ? null : LanguageTabs(ctx, langs, SectionUrl(section.Id), lang, def) };
        if (section is not null && SectionKind.HasEntries(kind))
        {
            var entries = await store.EntriesAsync(section.Id, ct);
            var texts = isDefault ? GuideTexts.None : await store.TextsAsync(lang, ct);
            var rows = entries.Select((e, i) => Ui.RowFor(e.Name + " " + e.Category,
                Ui.Link(e.Name, EntryUrl(e.Id) + (isDefault ? "" : "?lang=" + lang)),
                !isDefault && !texts.Has("entry", e.Id, lang, "name") ? Ui.Badge(ctx.T("guestguide.admin.untranslated"), UiTone.Warning) : Ui.Text(e.Category) with { Inline = true },
                e.Active ? Ui.Badge(ctx.T("guestguide.admin.on"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.admin.off")),
                Ui.Inline(
                    i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", I(e.Id), icon: "ti-arrow-up") : null,
                    i < entries.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", I(e.Id), icon: "ti-arrow-down") : null,
                    Ui.Button(ctx.T("guestguide.admin.edit"), EntryUrl(e.Id) + (isDefault ? "" : "?lang=" + lang), UiButtonKind.Ghost, "ti-pencil", small: true),
                    Ui.Action(ctx.T("guestguide.admin.delete"), "deleteEntry", I(e.Id), UiButtonKind.Danger, ctx.T("guestguide.admin.deleteEntryConfirm", e.Name), "ti-trash"))));
            main.Add(Ui.Card(ctx.T("guestguide.kind." + kind + ".entries"), Ui.Table(new[]
                {
                    Ui.Column(ctx.T("guestguide.field.name")), Ui.Column(isDefault ? ctx.T("guestguide.field.category") : ctx.T("guestguide.admin.translation")),
                    Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true)
                }, rows, searchPlaceholder: entries.Count > 10 ? ctx.T("guestguide.admin.search") : null, emptyText: ctx.T("guestguide.admin.noEntries")) with
            {
                Below = new UiNode[] { Ui.Button(ctx.T("guestguide.kind." + kind + ".add"), EntryUrl(0) + "?section=" + I(section.Id), icon: "ti-plus") }
            }));
        }

        var side = new List<UiNode?>();
        if (isDefault)
        {
            var cards = new List<UiNode?>
            {
                Ui.Card(ctx.T("guestguide.admin.cardContent"),
                    Ui.Muted(ctx.T("guestguide.kind." + kind + ".help")),
                    Ui.Input("title", ctx.T("guestguide.field.title"), V("title", section?.Title ?? "")) with
                    {
                        MaxLength = 120, Placeholder = section is null ? ctx.T("guestguide.kind." + kind) : GuidePublic.TitleOf(ctx, section with { Title = "" }), Help = ctx.T("guestguide.field.titleHelp")
                    },
                    Ui.TextArea("intro", ctx.T("guestguide.field.intro"), V("intro", section?.Intro ?? ""), 2) with { Help = ctx.T("guestguide.field.introHelp") },
                    Ui.TextArea("body", ctx.T("guestguide.field.body"), V("body", section?.Body ?? ""), 6) with { Help = ctx.T("guestguide.field.bodyHelp") })
            };
            string D(string key, string fallback) => V(key, section is null ? fallback : section.Get(key));
            var probe = section ?? new Section(0, kind, "", "", "", "", "", new System.Text.Json.Nodes.JsonObject(), Array.Empty<long>(), 0, true);
            switch (kind)
            {
                case SectionKind.Arrival:
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardRoute"),
                        Ui.TextArea("address", ctx.T("guestguide.field.address"), D("address", ""), 2) with { Help = ctx.T("guestguide.field.houseAddressHelp") },
                        MapModeField(ctx, V("map_mode", GuideChoices.MapMode(probe))),
                        Ui.Input("map_url", ctx.T("guestguide.field.mapUrl"), D("map_url", "")) with { Help = ctx.T("guestguide.field.mapUrlHelp") }));
                    break;
                case SectionKind.Help:
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardHost"),
                        Ui.Input("host_name", ctx.T("guestguide.field.hostName"), D("host_name", "")) with { MaxLength = 60, Placeholder = "Andrea", Help = ctx.T("guestguide.field.hostNameHelp") },
                        Ui.Input("host_phone", ctx.T("guestguide.field.hostPhone"), D("host_phone", "")) with { Placeholder = "+385 91 234 5678", Help = ctx.T("guestguide.field.phoneHelp") },
                        Ui.Select("host_whatsapp_mode", ctx.T("guestguide.field.whatsappMode"), V("host_whatsapp_mode", GuideChoices.WhatsappMode(probe)),
                            Options(ctx, "guestguide.wa.", GuideChoices.WhatsappModes)) with { Help = ctx.T("guestguide.field.whatsappModeHelp") },
                        Ui.Input("host_whatsapp", ctx.T("guestguide.field.hostWhatsapp"), D("host_whatsapp", "")) with { Placeholder = "+385 91 234 5678", Help = ctx.T("guestguide.field.whatsappHelp") }));
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEmergency"),
                        Ui.Select("emergency_mode", ctx.T("guestguide.field.emergencyMode"), V("emergency_mode", GuideChoices.EmergencyMode(probe)),
                            Options(ctx, "guestguide.sos.", GuideChoices.EmergencyModes)),
                        Ui.Input("emergency", ctx.T("guestguide.field.emergency"), D("emergency", GuideChoices.DefaultEmergency)) with { MaxLength = 20, Help = ctx.T("guestguide.field.emergencyHelp") }));
                    break;
                case SectionKind.Closing:
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardRebook"),
                        Ui.Muted(ctx.T("guestguide.admin.rebookHelp")),
                        Ui.Input("book_url", ctx.T("guestguide.field.bookUrl"), D("book_url", "")) with { Help = ctx.T("guestguide.field.bookUrlHelp") },
                        Ui.Input("code", ctx.T("guestguide.field.code"), D("code", "")) with { MaxLength = 40, Help = ctx.T("guestguide.field.codeHelp") }));
                    break;
            }
            side.Add(Ui.Card(ctx.T("guestguide.admin.cardShown"),
                new UiNode?[]
                {
                    Ui.Checkbox("active", ctx.T("guestguide.field.activeSection"), posted ? On(req.F("active")) : section?.Active ?? true),
                    Ui.Select("icon", ctx.T("guestguide.field.icon"), V("icon", section?.Icon ?? ""), IconOptions(ctx, GuideIcons.Section, ctx.T("guestguide.admin.iconDefault"))),
                    section is null ? null : Ui.Input("slug", ctx.T("guestguide.field.slug"), V("slug", section.Slug)) with { MaxLength = 60, Help = ctx.T("guestguide.field.slugHelp") }
                }.Concat(UnitChoice(ctx, units, ShownUnits(ctx, units, posted, section?.Units ?? Array.Empty<long>()), ctx.T("guestguide.admin.forUnitsHelp")))
                .Append(section is null ? null : Ui.Button(ctx.T("guestguide.admin.viewSection"),
                    GuidePublic.Url(ctx, section.Units.Count == 0 ? GuidePublic.NoUnit : units.FirstOrDefault(u => section.Units.Contains(u.Id))?.Slug ?? GuidePublic.NoUnit, section.Slug, def),
                    UiButtonKind.Ghost, "ti-external-link", small: true) with { NewTab = true }).ToArray()));
            side.Add(FormatHelp(ctx));
            // the side's fields (status, icon, units) belong to the same form: the form spans both columns, the entries' list (forms of its own) stays above
            // it, and the buttons come after BOTH columns (on a phone the side's fields stand under the left column)
            main.Add(Ui.Form(new UiNode?[]
            {
                alert, Ui.Hidden("lang", lang), Ui.Hidden("kind", kind), Ui.Columns(cards, side),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                    Ui.Button(ctx.T("guestguide.admin.backToSections"), Section + "/sections", UiButtonKind.Ghost),
                    section is null ? null : Ui.Submit(ctx.T("guestguide.admin.delete"), UiButtonKind.Danger, "action", "delete", ctx.T("guestguide.admin.deleteSectionConfirm", title), "ti-trash"))
            }) with { Action = SectionUrl(section?.Id ?? 0) });
            return PluginResult.Page(Ui.Stack(main.ToArray()), title);
        }

        var tr = (await store.TextsOfAsync("section", section!.Id, ct)).GetValueOrDefault(lang) ?? new Dictionary<string, string>();
        string T(string f) => V(f, tr.GetValueOrDefault(f) ?? "");
        main.Add(Ui.Form(
            alert, Ui.Hidden("lang", lang),
            Ui.Columns(new UiNode?[]
                {
                    Ui.Alert(ctx.T("guestguide.admin.translateHelp", GuideLanguages.Name(lang))),
                    Ui.Card(ctx.T("guestguide.admin.cardContent"),
                        Ui.Input("title", ctx.T("guestguide.field.title"), T("title")) with { MaxLength = 120, Placeholder = section.Title.Length > 0 ? section.Title : ctx.T("guestguide.admin.titleFollows") },
                        Ui.TextArea("intro", ctx.T("guestguide.field.intro"), T("intro"), 2) with { Placeholder = section.Intro },
                        Ui.TextArea("body", ctx.T("guestguide.field.body"), T("body"), 6) with { Placeholder = section.Body }),
                },
                new UiNode?[] { FormatHelp(ctx) }),
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"))) with { Action = SectionUrl(section.Id) });
        return PluginResult.Page(Ui.Stack(main.ToArray()), title);
    }

    /// <summary>The route button's choice; "from the address" names the map service of the settings.</summary>
    private static UiSelect MapModeField(IPluginContext ctx, string value)
    {
        var provider = ctx.Settings.Get(GuideChoices.MapProviderKey) switch { "apple" => "Apple Maps", "osm" => "OpenStreetMap", _ => "Google Maps" };
        return Ui.Select("map_mode", ctx.T("guestguide.field.mapMode"), value,
            Ui.Option(GuideChoices.MapAddress, ctx.T("guestguide.map.address", provider)), Ui.Option(GuideChoices.MapOwn, ctx.T("guestguide.map.own")),
            Ui.Option(GuideChoices.MapNone, ctx.T("guestguide.map.none"))) with { Help = ctx.T("guestguide.field.mapModeHelp") };
    }

    private static UiOption[] IconOptions(IPluginContext ctx, IEnumerable<(string Icon, string Key)> icons, string none) =>
        new[] { Ui.Option("", none) }.Concat(icons.Select(i => Ui.Option(i.Icon, ctx.T(i.Key)))).ToArray();

    // ---- entries --------------------------------------------------------------------------------------------------------

    public static async Task<PluginResult> EntryAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var id = Id(ctx);
        var entry = id > 0 ? await store.EntryAsync(id, ct) : null;
        if (id > 0 && entry is null) return PluginResult.Redirect(Section + "/sections");
        var req = ctx.Request;
        var sectionId = entry?.SectionId ?? (long.TryParse(req.IsPost ? req.F("section") : req.Q("section"), out var sid) ? sid : 0);
        var section = await store.SectionAsync(sectionId, ct);
        if (section is null || !SectionKind.HasEntries(section.Kind)) return PluginResult.Redirect(Section + "/sections");
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);
        var (lang, def, isDefault) = Language(ctx, langs);
        if (entry is null) (lang, isDefault) = (def, true);
        var units = await store.UnitsAsync(ct);
        string? error = null;
        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "save" or "saveNew":
                {
                    Dictionary<string, string> values;
                    if (isDefault)
                    {
                        values = Posted(ctx, GuideActions.EntryFieldNames.Where(f => f != "units"), "active");
                        if (PostedUnits(ctx, units) is { } chosen) values["units"] = chosen;
                        else { error = ctx.T("guestguide.err.noUnitChosen"); break; }
                        if (req.Form.ContainsKey("section_id")) values["section_id"] = req.F("section_id");
                    }
                    else values = Posted(ctx, GuideStore.Translatable["entry"]);
                    var r = await GuideActions.SaveEntryAsync(ctx, entry?.Id ?? 0, section.Id, values, lang, ct);
                    if (r.Error is null)
                        return PluginResult.Redirect(req.Action == "saveNew" ? EntryUrl(0) + "?section=" + I(section.Id) : SectionUrl(section.Id) + (isDefault ? "" : "?lang=" + lang),
                            ctx.T("guestguide.admin.saved"));
                    error = r.Error;
                    break;
                }
                case "delete" when entry is not null:
                    await GuideActions.DeleteEntryAsync(ctx, entry.Id, ct);
                    return PluginResult.Redirect(SectionUrl(section.Id), ctx.T("guestguide.admin.entryDeleted"));
            }
        }

        string V(string field, string current) => req.IsPost && req.Form.ContainsKey(field) ? req.F(field) : current;
        var kind = section.Kind;
        var sectionTitle = GuidePublic.TitleOf(ctx, section);
        var alert = error is null ? null : Ui.Alert(error, UiTone.Error);
        var back = Ui.Button(ctx.T("guestguide.admin.backTo", sectionTitle), SectionUrl(section.Id) + (isDefault ? "" : "?lang=" + lang), UiButtonKind.Ghost, "ti-arrow-left");
        var head = Ui.PageHead(sectionTitle, null);

        if (!isDefault)
        {
            var tr = (await store.TextsOfAsync("entry", entry!.Id, ct)).GetValueOrDefault(lang) ?? new Dictionary<string, string>();
            string T(string fld) => V(fld, tr.GetValueOrDefault(fld) ?? "");
            var places = kind is SectionKind.Places or SectionKind.Help;
            return PluginResult.Page(Ui.Stack(head, Ui.Form(
                alert, Ui.Hidden("lang", lang), Ui.Hidden("section", I(section.Id)),
                Ui.Columns(new UiNode?[]
                    {
                        LanguageTabs(ctx, langs, EntryUrl(entry.Id), lang, def),
                        Ui.Alert(ctx.T("guestguide.admin.translateHelp", GuideLanguages.Name(lang))),
                        Ui.Card(ctx.T("guestguide.admin.cardEntry"),
                            Ui.Input("name", ctx.T("guestguide.kind." + kind + ".entryName"), T("name")) with { MaxLength = 160, Placeholder = entry.Name },
                            places ? Ui.Input("category", ctx.T("guestguide.field.category"), T("category")) with { Placeholder = entry.Category } : null,
                            kind == SectionKind.Closing ? null : Ui.TextArea("text", ctx.T("guestguide.field.text"), T("text"), 4) with { Placeholder = entry.Text }),
                        places
                            ? Ui.Card(ctx.T("guestguide.admin.cardPlace"),
                                Ui.Input("distance", ctx.T("guestguide.field.distance"), T("distance")) with { Placeholder = entry.Distance },
                                Ui.TextArea("hours", ctx.T("guestguide.field.hours"), T("hours"), 2) with { Placeholder = entry.Hours },
                                kind == SectionKind.Places ? Ui.Input("discount", ctx.T("guestguide.field.discount"), T("discount")) with { Placeholder = entry.Discount } : null)
                            : null
                    },
                    new UiNode?[] { FormatHelp(ctx) }),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"), back)) with { Action = EntryUrl(entry.Id) }), entry.Name);
        }

        var cards = new List<UiNode?>();
        UiNode? Icon(IEnumerable<(string, string)> icons, string none) => Ui.Select("icon", ctx.T("guestguide.field.icon"), V("icon", entry?.Icon ?? ""), IconOptions(ctx, icons, none));
        UiNode? iconField;
        var name = Ui.Input("name", ctx.T("guestguide.kind." + kind + ".entryName"), V("name", entry?.Name ?? "")) with { Required = true, MaxLength = 160 };
        var mapMode = V("map_mode", entry is null ? GuideChoices.MapAddress : GuideChoices.MapMode(entry));
        switch (kind)
        {
            case SectionKind.Rules:
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEntry"), name,
                    Ui.TextArea("text", ctx.T("guestguide.field.text"), V("text", entry?.Text ?? ""), 3)));
                iconField = Icon(GuideIcons.Rules, ctx.T("guestguide.admin.iconNone"));
                break;
            case SectionKind.Arrival:
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEntry"), name,
                    Ui.TextArea("text", ctx.T("guestguide.field.text"), V("text", entry?.Text ?? ""), 5)));
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardRoute"),
                    Ui.Input("address", ctx.T("guestguide.field.address"), V("address", entry?.Address ?? "")) with { Help = ctx.T("guestguide.field.entryAddressHelp") },
                    MapModeField(ctx, mapMode),
                    Ui.Input("map_url", ctx.T("guestguide.field.mapUrl"), V("map_url", entry?.MapUrl ?? "")) with { Help = ctx.T("guestguide.field.mapUrlHelp") }));
                iconField = Icon(GuideIcons.Info, ctx.T("guestguide.admin.iconNone"));
                break;
            case SectionKind.Closing:
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEntry"), name,
                    Ui.Input("web_url", ctx.T("guestguide.field.reviewUrl"), V("web_url", entry?.WebUrl ?? "")) with { Required = true, Help = ctx.T("guestguide.field.reviewUrlHelp") }));
                iconField = Icon(GuideIcons.Review, ctx.T("guestguide.admin.iconDefault"));
                break;
            default: // places and help contacts
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEntry"), name,
                    Ui.Input("category", ctx.T("guestguide.field.category"), V("category", entry?.Category ?? "")) with { MaxLength = 60, Help = ctx.T("guestguide.kind." + kind + ".categoryHelp") },
                    Ui.TextArea("text", ctx.T("guestguide.field.text"), V("text", entry?.Text ?? ""), 4),
                    Ui.Image("image", ctx.T("guestguide.field.image"), V("image", entry?.Image ?? ""))));
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardPlace"),
                    Ui.TextArea("address", ctx.T("guestguide.field.address"), V("address", entry?.Address ?? ""), 2),
                    MapModeField(ctx, mapMode),
                    Ui.Input("map_url", ctx.T("guestguide.field.mapUrl"), V("map_url", entry?.MapUrl ?? "")) with { Help = ctx.T("guestguide.field.mapUrlHelp") },
                    Ui.Input("distance", ctx.T("guestguide.field.distance"), V("distance", entry?.Distance ?? "")) with { MaxLength = 80, Placeholder = ctx.T("guestguide.field.distancePlaceholder") },
                    Ui.TextArea("hours", ctx.T("guestguide.field.hours"), V("hours", entry?.Hours ?? ""), 2) with { Placeholder = ctx.T("guestguide.field.hoursPlaceholder") }));
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardContact"),
                    Ui.Input("phone", ctx.T("guestguide.field.phone"), V("phone", entry?.Phone ?? "")) with { MaxLength = 40, Help = ctx.T("guestguide.field.phoneHelp") },
                    Ui.Input("whatsapp", ctx.T("guestguide.field.whatsapp"), V("whatsapp", entry?.Whatsapp ?? "")) with { MaxLength = 40, Help = ctx.T("guestguide.field.entryWhatsappHelp") },
                    Ui.Input("web_url", ctx.T("guestguide.field.webUrl"), V("web_url", entry?.WebUrl ?? "")),
                    kind == SectionKind.Places ? Ui.Input("discount", ctx.T("guestguide.field.discount"), V("discount", entry?.Discount ?? "")) with { MaxLength = 120, Help = ctx.T("guestguide.field.discountHelp") } : null));
                iconField = Ui.Select("icon", ctx.T("guestguide.field.icon"), V("icon", entry?.Icon ?? ""), IconOptions(ctx, GuideIcons.Section, ctx.T("guestguide.admin.iconNone"))) with { Help = ctx.T("guestguide.field.iconHelp") };
                break;
        }
        var side = new UiNode?[]
        {
            Ui.Card(ctx.T("guestguide.admin.cardShown"),
                new UiNode?[] { Ui.Checkbox("active", ctx.T("guestguide.field.activeEntry"), req.IsPost ? On(req.F("active")) : entry?.Active ?? true), iconField }
                    .Concat(UnitChoice(ctx, units, ShownUnits(ctx, units, req.IsPost, entry?.Units ?? Array.Empty<long>()), ctx.T("guestguide.admin.forUnitsEntryHelp"))).ToArray()),
            FormatHelp(ctx)
        };
        var form = Ui.Form(
            alert, Ui.Hidden("lang", lang), Ui.Hidden("section", I(section.Id)),
            Ui.Columns(new UiNode?[] { entry is null ? null : LanguageTabs(ctx, langs, EntryUrl(entry.Id), lang, def) }.Concat(cards), side),
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                entry is null ? Ui.Submit(ctx.T("guestguide.admin.saveAndNew"), UiButtonKind.Ghost, "action", "saveNew") : null,
                back,
                entry is null ? null : Ui.Submit(ctx.T("guestguide.admin.delete"), UiButtonKind.Danger, "action", "delete", ctx.T("guestguide.admin.deleteEntryConfirm", entry.Name), "ti-trash")))
            with { Action = EntryUrl(entry?.Id ?? 0) };
        return PluginResult.Page(Ui.Stack(head, form), entry?.Name ?? ctx.T("guestguide.kind." + kind + ".add"));
    }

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
