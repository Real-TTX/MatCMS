using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>Back office: units, their QR cards, Wi-Fi and access, printing (GuideAdmin).</summary>
public static partial class GuideAdmin
{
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
}
