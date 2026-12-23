using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>Back office: units, their QR cards, Wi-Fi and access, printing (GuideAdmin).</summary>
public static partial class GuideAdmin
{
    // ---- units ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What another plugin offers, split by whether it is here already: the NEW ones are offered for taking over (ticked), the linked ones only for
    /// updating. A check list posts by position, so GET and POST must build both lists the same way.
    /// </summary>
    private static (List<GuideActions.Offered> Fresh, List<GuideActions.Offered> Linked) Offers(IReadOnlyList<GuideActions.Offered> offered, IReadOnlyList<Unit> units)
    {
        var known = units.Select(u => u.Source).Where(s => s.Length > 0).ToHashSet();
        return (offered.Where(o => !known.Contains(o.Origin)).ToList(), offered.Where(o => known.Contains(o.Origin)).ToList());
    }

    private static string OfferLabel(GuideActions.Offered o) => o.Name + (o.House.Length > 0 ? " · " + o.House : "");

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
                case "import" or "sync":
                {
                    // "import" posts the new ones, "sync" the linked ones — each check list by its own positions
                    var (fresh, linked) = Offers(await GuideActions.OfferedAsync(ctx, ct), await store.UnitsAsync(ct));
                    var list = req.Action == "import" ? fresh : linked;
                    var chosen = list.Where((o, i) => On(req.F("src~" + I(i)))).Select(o => o.Origin).ToHashSet();
                    if (chosen.Count == 0) return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.importNone"), true);
                    var (created, updated) = await GuideActions.ImportAsync(ctx, chosen, ct);
                    return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.imported", created, updated));
                }
            }
            return PluginResult.Redirect(Section + "/units");
        }

        var units = await store.UnitsAsync(ct);
        var (newOnes, linkedOnes) = Offers(await GuideActions.OfferedAsync(ctx, ct), units);
        var rows = units.Select((u, i) => Ui.RowFor(u.Name + " " + u.Slug,
            Ui.Stack(
                Ui.Inline(Ui.Link(u.Name, UnitUrl(u.Id)), u.Source.Length > 0 ? Ui.Badge(ctx.T("guestguide.unit.fromSource", SourcePlugin(ctx, u.Source)), UiTone.Info) : null),
                u.Summary.Length > 0 ? Ui.Muted(u.Summary) : null),
            Ui.Text(TimesLabel(ctx, u)) with { Inline = true },
            SecretsState(ctx, u),
            VisibleBadge(ctx, u),
            Ui.Inline(
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", I(u.Id), icon: "ti-arrow-up") : null,
                i < units.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", I(u.Id), icon: "ti-arrow-down") : null,
                Ui.Button(ctx.T("guestguide.admin.edit"), UnitUrl(u.Id), UiButtonKind.Ghost, "ti-pencil", small: true))));
        var syncPlugin = linkedOnes.Count > 0 ? SourcePlugin(ctx, linkedOnes[0].Origin) : "";
        var table = Ui.Table(new[]
            {
                Ui.Column(ctx.T("guestguide.field.name")), Ui.Column(ctx.T("guestguide.admin.times")), Ui.Column(ctx.T("guestguide.unit.secretsCol")),
                Ui.Column(ctx.T("guestguide.admin.state")), Ui.Column("", actions: true)
            },
            rows, searchPlaceholder: units.Count > 8 ? ctx.T("guestguide.admin.search") : null, emptyText: ctx.T("guestguide.admin.noUnits")) with
        {
            Below = new UiNode?[]
            {
                Ui.Button(ctx.T("guestguide.admin.newUnit"), UnitUrl(0), icon: "ti-plus"),
                // after the first take-over the list is all there is: updating from the other plugin is a button, not a card that stays forever
                linkedOnes.Count > 0 ? Ui.Button(ctx.T("guestguide.unit.sync", syncPlugin), "#", UiButtonKind.Ghost, "ti-refresh") with { Opens = "gg-sync" } : null
            }.OfType<UiNode>().ToArray()
        };

        var nodes = new List<UiNode?>
        {
            Ui.PageHead(null, null, Ui.Button(ctx.T("guestguide.admin.open"), GuidePublic.Root, UiButtonKind.Ghost, "ti-external-link") with { NewTab = true }),
            table
        };
        if (newOnes.Count > 0)
            nodes.Add(Ui.Card(ctx.T("guestguide.unit.importNew", SourcePlugin(ctx, newOnes[0].Origin), newOnes.Count), Ui.Form(
                OfferList(ctx, newOnes),
                Ui.Muted(ctx.T("guestguide.unit.importNewHelp")),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.importButton"), name: "action", value: "import", icon: "ti-download")))));
        if (linkedOnes.Count > 0)
            nodes.Add(Ui.Dialog("gg-sync", ctx.T("guestguide.unit.sync", syncPlugin), Ui.Form(
                OfferList(ctx, linkedOnes),
                Ui.Muted(ctx.T("guestguide.unit.syncHelp")),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.unit.syncButton"), name: "action", value: "sync", icon: "ti-refresh")))));
        return PluginResult.Page(Ui.Stack(nodes.ToArray()), ctx.T("guestguide.admin.units"));
    }

    /// <summary>The offered units as one check list, all ticked (posts <c>src~{position}</c>).</summary>
    private static UiCheckList OfferList(IPluginContext ctx, IReadOnlyList<GuideActions.Offered> list) =>
        new("src", ctx.T("guestguide.unit.printUnits"))
        {
            Options = list.Select(o => Ui.Option(o.Origin, OfferLabel(o))).ToList(), Checked = list.Select(o => o.Origin).ToList()
        };

    /// <summary>What a unit still lacks for its guests — the list's one sign that something is missing, so it stays on the phone.</summary>
    private static UiBadge SecretsState(IPluginContext ctx, Unit u)
    {
        var noWifi = u.WifiName.Trim().Length == 0;   // an open network has no password — the same rule as the overview and the Wi-Fi page
        var noAccess = u.Access.Length == 0;
        return (noWifi, noAccess) switch
        {
            (true, true) => Ui.Badge(ctx.T("guestguide.unit.bothMissing"), UiTone.Warning),
            (true, false) => Ui.Badge(ctx.T("guestguide.unit.wifiMissing"), UiTone.Warning),
            (false, true) => Ui.Badge(ctx.T("guestguide.unit.accessMissing"), UiTone.Warning),
            _ => Ui.Badge(ctx.T("guestguide.unit.complete"), UiTone.Success)
        };
    }

    private static UiBadge VisibleBadge(IPluginContext ctx, Unit u) =>
        u.Active ? Ui.Badge(ctx.T("guestguide.unit.visible"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.unit.hidden"), UiTone.Muted);

    /// <summary>Who sees the secrets: protected by the card's key (or a guest link), or anybody with the address.</summary>
    private static UiBadge ProtectionBadge(IPluginContext ctx, Unit u) =>
        u.Open ? Ui.Badge(ctx.T("guestguide.unit.protOpen"), UiTone.Warning) : Ui.Badge(ctx.T("guestguide.unit.protKey"), UiTone.Success);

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
        var unitTexts = unit is null || langs.Count < 2 ? GuideTexts.None : await store.TextsAsync(null, ct);
        // 0.9: the host's own fields with this unit's values
        var fields = await GuideFields.ActiveAsync(ctx.Data, ct);
        var extras = await GuideFields.ValuesAsync(ctx.Data, GuideFields.OwnerUnit, unit?.Id ?? 0, ct);
        var req = ctx.Request;
        string? error = null;
        if (req.IsPost)
        {
            switch (req.Action)
            {
                case "save":
                {
                    var values = isDefault
                        ? Posted(ctx, GuideActions.UnitFieldNames.Concat(FieldKeys(fields)), "wifi_qr", "active")
                        : Posted(ctx, GuideStore.Translatable["unit"].Concat(FieldKeys(fields)));
                    var r = await GuideActions.SaveUnitAsync(ctx, unit?.Id ?? 0, values, lang, ct);
                    if (r.Error is null) return PluginResult.Redirect(UnitUrl(r.Id) + (isDefault ? "" : "?lang=" + lang), ctx.T("guestguide.admin.saved"));
                    error = r.Error;
                    break;
                }
                // the side's buttons belong to the unit's form: what was typed is saved first, so pressing one of them never loses it
                case "newKey" when unit is not null:
                    error = await SaveFirstAsync(ctx, unit, ct);
                    if (error is not null) break;
                    await GuideActions.NewQrKeyAsync(ctx, unit.Id, ct);
                    return PluginResult.Redirect(UnitUrl(unit.Id), ctx.T("guestguide.admin.keyRenewed"));
                case "sync" when unit is not null && unit.Source.Length > 0:
                {
                    error = await SaveFirstAsync(ctx, unit, ct);
                    if (error is not null) break;
                    if (!(await GuideActions.OfferedAsync(ctx, ct)).Any(o => o.Origin == unit.Source))
                        return PluginResult.Redirect(UnitUrl(unit.Id), ctx.T("guestguide.unit.linkedGone", SourcePlugin(ctx, unit.Source)), true);
                    var (_, updated) = await GuideActions.ImportAsync(ctx, new[] { unit.Source }, ct);
                    var now = await store.UnitAsync(unit.Id, ct);
                    return updated > 0
                        ? PluginResult.Redirect(UnitUrl(unit.Id), ctx.T("guestguide.unit.synced", now?.Name ?? unit.Name))
                        : PluginResult.Redirect(UnitUrl(unit.Id), ctx.T("guestguide.admin.imported", 0, 0), true);
                }
                case "delete" when unit is not null:
                    await GuideActions.DeleteUnitAsync(ctx, unit.Id, ct);
                    return PluginResult.Redirect(Section + "/units", ctx.T("guestguide.admin.deleted", unit.Name));
            }
        }

        string V(string field, string current) => req.IsPost && req.Form.ContainsKey(field) ? req.F(field) : current;
        bool B(string field, bool current) => req.IsPost && req.Form.ContainsKey("name") ? On(req.F(field)) : current;
        var alert = error is null ? null : Ui.Alert(error, UiTone.Error);

        if (!isDefault)
        {
            var tr = (await store.TextsOfAsync("unit", unit!.Id, ct)).GetValueOrDefault(lang) ?? new Dictionary<string, string>();
            string T(string f) => V(f, tr.GetValueOrDefault(f) ?? "");
            // the same cards as the default language's form, with only what is translated in them
            var translated = Ui.Form(
                alert, Ui.Hidden("lang", lang),
                LanguageTabs(ctx, langs, UnitUrl(unit.Id), lang, def, l => Untranslated(unitTexts, "unit", unit.Id, l, TextsOf(unit, fields, extras))),
                Ui.Alert(ctx.T("guestguide.admin.translateHelp", GuideLanguages.Name(lang))),
                Ui.Card(ctx.T("guestguide.admin.cardGeneral"),
                    Ui.Input("name", ctx.T("guestguide.field.name"), T("name")) with { MaxLength = 120, Placeholder = unit.Name },
                    Ui.Input("summary", ctx.T("guestguide.field.summary"), T("summary")) with { MaxLength = 300, Placeholder = unit.Summary }),
                Ui.Card(ctx.T("guestguide.unit.cardArrival"),
                    Ui.TextArea("checkout_notes", ctx.T("guestguide.field.checkoutNotes"), T("checkout_notes"), 3) with { Placeholder = unit.CheckoutNotes }),
                Ui.Card(ctx.T("guestguide.unit.cardEquipment"),
                    Ui.TextArea("appliances", ctx.T("guestguide.field.appliances"), T("appliances"), 5) with { Placeholder = unit.Appliances }),
                Ui.Card(ctx.T("guestguide.admin.secrets"),
                    Ui.TextArea("access", ctx.T("guestguide.field.access"), T("access"), 3) with { Placeholder = unit.Access }),
                // only the fields with a value: without one there is nothing to translate
                fields.Any(f => extras.ContainsKey(f.Id))
                    ? Ui.Card(ctx.T("guestguide.admin.fields"), FieldInputs(fields.Where(f => extras.ContainsKey(f.Id)).ToList(), f => T(f.Key), f => extras[f.Id]))
                    : null,
                Ui.Card(ctx.T("guestguide.admin.onboardingCard"),
                    Ui.TextArea("ob_travel", ctx.T("guestguide.field.obTravel"), T("ob_travel"), 3) with { Placeholder = unit.ObTravel },
                    Ui.TextArea("ob_checkin", ctx.T("guestguide.field.obCheckin"), T("ob_checkin"), 2) with { Placeholder = unit.ObCheckin },
                    Ui.TextArea("ob_keys", ctx.T("guestguide.field.obKeys"), T("ob_keys"), 2) with { Placeholder = unit.ObKeys }),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                    Ui.Button(ctx.T("guestguide.admin.backToUnits"), Section + "/units", UiButtonKind.Ghost),
                    FormatButton(ctx))) with { Action = UnitUrl(unit.Id) };
            return PluginResult.Page(Ui.Stack(translated, FormatDialog(ctx)), unit.Name);
        }

        var houseIn = ctx.Settings.Get(GuideChoices.HouseCheckInKey);
        var houseOut = ctx.Settings.Get(GuideChoices.HouseCheckOutKey);
        var houseTimes = houseIn.Length == 0 && houseOut.Length == 0 ? ctx.T("guestguide.times.houseEmpty")
            : (houseIn.Length > 0 ? houseIn : "…") + " – " + (houseOut.Length > 0 ? houseOut : "…");
        var main = new UiNode?[]
        {
            unit is null ? null : LanguageTabs(ctx, langs, UnitUrl(unit.Id), lang, def, l => Untranslated(unitTexts, "unit", unit.Id, l, TextsOf(unit, fields, extras))),
            Ui.Card(ctx.T("guestguide.admin.cardGeneral"),
                Ui.Input("name", ctx.T("guestguide.field.name"), V("name", unit?.Name ?? "")) with { Required = true, MaxLength = 120, Placeholder = ctx.T("guestguide.field.namePlaceholder") },
                Ui.Input("summary", ctx.T("guestguide.field.summary"), V("summary", unit?.Summary ?? "")) with { MaxLength = 300, Help = ctx.T("guestguide.field.summaryHelp") },
                Ui.Image("image", ctx.T("guestguide.field.image"), V("image", unit?.Image ?? ""))),
            // the two times only while "own times" is chosen (hidden, they post nothing and the stored ones stay)
            Ui.Card(ctx.T("guestguide.unit.cardArrival"),
                Ui.Select("times_mode", ctx.T("guestguide.field.timesMode"), V("times_mode", unit is null ? GuideChoices.TimesHouse : GuideChoices.TimesMode(unit)),
                    Ui.Option(GuideChoices.TimesHouse, ctx.T("guestguide.times.house", houseTimes)), Ui.Option(GuideChoices.TimesOwn, ctx.T("guestguide.times.own")),
                    Ui.Option(GuideChoices.TimesNone, ctx.T("guestguide.times.none"))) with { Help = ctx.T("guestguide.field.timesModeHelp") },
                Ui.Inline(HouseTimesButton(ctx)),
                Ui.Grid(160,
                    GuideUi.When(Ui.Input("check_in", ctx.T("guestguide.field.checkIn"), V("check_in", unit?.CheckIn ?? "")) with { MaxLength = 40, Placeholder = "15:00" },
                        "times_mode", GuideChoices.TimesOwn),
                    GuideUi.When(Ui.Input("check_out", ctx.T("guestguide.field.checkOut"), V("check_out", unit?.CheckOut ?? "")) with { MaxLength = 40, Placeholder = "10:00" },
                        "times_mode", GuideChoices.TimesOwn)),
                Ui.TextArea("checkout_notes", ctx.T("guestguide.field.checkoutNotes"), V("checkout_notes", unit?.CheckoutNotes ?? ""), 3) with { Help = ctx.T("guestguide.unit.checkoutNotesHelp") }),
            Ui.Card(ctx.T("guestguide.unit.cardEquipment"),
                Ui.TextArea("appliances", ctx.T("guestguide.field.appliances"), V("appliances", unit?.Appliances ?? ""), 5) with { Help = ctx.T("guestguide.field.appliancesHelp") }),
            // who sees the secrets comes FIRST: it is what the fields below depend on
            Ui.Card(ctx.T("guestguide.admin.secrets"),
                Ui.Select("secret_mode", ctx.T("guestguide.field.secretMode"), V("secret_mode", unit?.SecretMode ?? "key"),
                    Ui.Option("key", ctx.T("guestguide.field.secretKey")), Ui.Option("open", ctx.T("guestguide.field.secretOpen"))) with { Help = ctx.T("guestguide.field.secretHelp") },
                Ui.Grid(200,
                    Ui.Input("wifi_name", ctx.T("guestguide.field.wifiName"), V("wifi_name", unit?.WifiName ?? "")) with { MaxLength = 100 },
                    Ui.Input("wifi_pass", ctx.T("guestguide.field.wifiPass"), V("wifi_pass", unit?.WifiPass ?? "")) with { MaxLength = 100 }),
                Ui.Checkbox("wifi_qr", ctx.T("guestguide.field.wifiQr"), B("wifi_qr", unit?.WifiQr ?? true)) with { Help = ctx.T("guestguide.unit.wifiQrHelp") },
                Ui.TextArea("access", ctx.T("guestguide.field.access"), V("access", unit?.Access ?? ""), 3) with { Help = ctx.T("guestguide.field.accessHelp") }),
            FieldsCard(ctx, fields, f => V(f.Key, extras.GetValueOrDefault(f.Id) ?? "")),
            Ui.Card(ctx.T("guestguide.admin.onboardingCard"),
                Ui.Link(ctx.T("guestguide.unit.stepsLink"), Section + "/onboarding"),
                Ui.TextArea("ob_travel", ctx.T("guestguide.field.obTravel"), V("ob_travel", unit?.ObTravel ?? ""), 3) with { Help = ctx.T("guestguide.field.obTravelHelp") },
                Ui.TextArea("ob_checkin", ctx.T("guestguide.field.obCheckin"), V("ob_checkin", unit?.ObCheckin ?? ""), 2) with { Help = ctx.T("guestguide.field.obCheckinHelp") },
                Ui.TextArea("ob_keys", ctx.T("guestguide.field.obKeys"), V("ob_keys", unit?.ObKeys ?? ""), 2) with { Help = ctx.T("guestguide.field.obKeysHelp") })
        };

        // the side is part of the form (address and visibility are fields; "lock old cards" and "update" save first), so on a phone every card comes
        // before the buttons — and the delete is a form of its own after everything
        var guestBase = GuidePrint.GuestBase(ctx, def);
        var side = new List<UiNode?>
        {
            Ui.Card(ctx.T("guestguide.unit.cardShown"),
                Ui.Checkbox("active", ctx.T("guestguide.field.active"), B("active", unit?.Active ?? true)) with { Help = ctx.T("guestguide.unit.activeHelp") },
                Ui.Input("slug", ctx.T("guestguide.unit.address"), V("slug", unit?.Slug ?? "")) with
                {
                    MaxLength = 60,
                    Help = unit is null ? ctx.T("guestguide.unit.addressNewHelp", guestBase) : ctx.T("guestguide.unit.addressHelp", guestBase + "/" + unit.Slug)
                })
        };
        // the side's acting buttons ask in a dialog that sits in the form AFTER its "Save": the form's first submit — what Enter presses — stays "Save"
        var dialogs = new List<UiNode?>();
        if (unit is null) side.Add(Ui.Card(ctx.T("guestguide.admin.qr"), Ui.Muted(ctx.T("guestguide.unit.qrAfterSave"))));
        else
        {
            side.Add(Ui.Card(ctx.T("guestguide.admin.qr"),
                Ui.Img(UnitUrl(unit.Id) + "/qr", ctx.T("guestguide.admin.qr"), 200),
                Ui.Inline(
                    Ui.Button(ctx.T("guestguide.admin.cardA6"), UnitUrl(unit.Id) + "/card", UiButtonKind.Primary, "ti-file-type-pdf", small: true) with { NewTab = true },
                    Ui.Button(ctx.T("guestguide.admin.cardTent"), UnitUrl(unit.Id) + "/card?format=tent", UiButtonKind.Ghost, "ti-tent", small: true) with { NewTab = true },
                    Ui.Button(ctx.T("guestguide.unit.viewAsGuest"), GuidePublic.Url(ctx, unit.Slug, null, def) + "?k=" + Uri.EscapeDataString(unit.QrKey), UiButtonKind.Ghost, "ti-external-link", small: true) with { NewTab = true }),
                Ui.KeyValue((ctx.T("guestguide.unit.cardAddress"), GuidePrint.CardUrl(ctx, unit, def))),
                // open to everybody, the key protects nothing now — but locking stays possible, for switching back to "key"
                unit.Open ? Ui.Alert(ctx.T("guestguide.unit.openWarning"), UiTone.Warning) : null,
                Ui.Muted(ctx.T("guestguide.unit.lockHelp")),
                // a button that OPENS the question: a submit here would come before "Save" in the form and Enter in any field would press it
                Ui.Button(ctx.T("guestguide.admin.newKey"), "#", UiButtonKind.Danger, "ti-lock", small: true) with { Opens = "gg-lock" }));
            dialogs.Add(Ui.Dialog("gg-lock", ctx.T("guestguide.admin.newKey"), Ui.Text(ctx.T("guestguide.admin.newKeyConfirm", unit.Name)),
                Ui.Submit(ctx.T("guestguide.admin.newKey"), UiButtonKind.Danger, "action", "newKey", icon: "ti-lock")));
            if (unit.Source.Length > 0)
            {
                var plugin = SourcePlugin(ctx, unit.Source);
                var there = (await GuideActions.OfferedAsync(ctx, ct)).FirstOrDefault(o => o.Origin == unit.Source);
                side.Add(Ui.Card(ctx.T("guestguide.unit.linked", plugin),
                    Ui.KeyValue((ctx.T("guestguide.unit.linkedThere"), there is null ? SourceKey(unit.Source) : OfferLabel(there))),
                    there is null ? Ui.Alert(ctx.T("guestguide.unit.linkedGone", plugin), UiTone.Warning) : Ui.Muted(ctx.T("guestguide.unit.syncHelp")),
                    there is null ? null : Ui.Button(ctx.T("guestguide.unit.syncNow"), "#", UiButtonKind.Ghost, "ti-refresh", small: true) with { Opens = "gg-sync-one" }));
                if (there is not null)
                    dialogs.Add(Ui.Dialog("gg-sync-one", ctx.T("guestguide.unit.syncNow"), Ui.Text(ctx.T("guestguide.unit.syncHelp")),
                        Ui.Submit(ctx.T("guestguide.unit.syncNow"), UiButtonKind.Primary, "action", "sync", icon: "ti-refresh")));
            }
        }
        var form = Ui.Form(
            alert, Ui.Hidden("lang", lang),
            Ui.Columns(main, side),
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                Ui.Button(ctx.T("guestguide.admin.backToUnits"), Section + "/units", UiButtonKind.Ghost),
                FormatButton(ctx)),
            dialogs.Count > 0 ? Ui.Stack(dialogs.ToArray()) : null)
            with { Action = UnitUrl(unit?.Id ?? 0) };
        // deleting is away from "Save" and its own form: posts nothing typed, asks first
        var delete = unit is null ? null : Ui.Inline(Ui.Action(ctx.T("guestguide.unit.delete"), "delete", null, UiButtonKind.Danger,
            ctx.T("guestguide.admin.deleteUnitConfirm", unit.Name), "ti-trash") with { WithLabel = true });
        return PluginResult.Page(Ui.Stack(form, FormatDialog(ctx), delete), unit?.Name ?? ctx.T("guestguide.admin.newUnit"));
    }

    /// <summary>Saves the posted unit form before another button of it acts (a post without the form's fields — a script, an old page — saves nothing).</summary>
    private static async Task<string?> SaveFirstAsync(IPluginContext ctx, Unit unit, CancellationToken ct)
    {
        if (!ctx.Request.Form.ContainsKey("name")) return null;
        var r = await GuideActions.SaveUnitAsync(ctx, unit.Id, Posted(ctx,
            GuideActions.UnitFieldNames.Concat(FieldKeys(await GuideFields.ActiveAsync(ctx.Data, ct))), "wifi_qr", "active"), GuideView.DefaultLocale(ctx), ct);
        return r.Error;
    }

    /// <summary>"booking:nada" → "Buchungen": the other plugin by its name.</summary>
    private static string SourcePlugin(IPluginContext ctx, string source)
    {
        var i = source.IndexOf(':');
        var plugin = i > 0 ? source[..i] : source;
        return plugin == "booking" ? ctx.T("guestguide.admin.sourceBooking") : plugin;
    }

    /// <summary>"booking:nada" → "nada": the unit by its key there.</summary>
    private static string SourceKey(string source) => source.IndexOf(':') is var i and > 0 ? source[(i + 1)..] : source;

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
    /// the way in. Each card saves on its own (a guest guide of eight apartments is filled in one after another); after a save the page comes back with
    /// THAT card first, next to its message — a redirect cannot carry a #fragment. The default language only — the access text in other languages is on
    /// the unit's own page.
    /// </summary>
    public static async Task<PluginResult> AccessAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var fields = await GuideFields.ActiveAsync(ctx.Data, ct);
        var req = ctx.Request;
        if (req.IsPost && req.Action == "save" && long.TryParse(req.F("id"), out var id) && await store.UnitAsync(id, ct) is { } unit)
        {
            var values = Posted(ctx, new[] { "wifi_name", "wifi_pass", "access" }.Concat(FieldKeys(fields)));
            values["wifi_qr"] = On(req.F("wifi_qr")) ? "1" : "0";
            var r = await GuideActions.SaveUnitAsync(ctx, unit.Id, values, GuideView.DefaultLocale(ctx), ct);
            return PluginResult.Redirect(Section + "/access?u=" + I(unit.Id), r.Error ?? ctx.T("guestguide.admin.savedUnit", unit.Name), r.Error is not null);
        }
        var units = await store.UnitsAsync(ct);
        var extras = await GuideFields.AllValuesAsync(ctx.Data, GuideFields.OwnerUnit, ct);
        var first = long.TryParse(req.Q("u"), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && units.Any(u => u.Id == f) ? f : 0;
        var ordered = units.OrderBy(u => u.Id == first ? 0 : 1).ToList();
        var nodes = new List<UiNode?>();
        if (units.Count == 0) nodes.Add(Ui.Empty(ctx.T("guestguide.admin.noUnits")));
        for (var i = 0; i < ordered.Count; i++)
        {
            var u = ordered[i];
            if (i == 1 && first > 0) nodes.Add(Ui.Heading(ctx.T("guestguide.unit.others"), 3));
            nodes.Add(Ui.Card(u.Name,
                Ui.Inline(ProtectionBadge(ctx, u), u.WifiName.Length == 0 ? Ui.Badge(ctx.T("guestguide.unit.wifiMissing"), UiTone.Warning) : null,
                    u.Active ? null : Ui.Badge(ctx.T("guestguide.unit.hidden"), UiTone.Muted)),
                Ui.Form(
                    Ui.Hidden("id", I(u.Id)),
                    Ui.Grid(200,
                        Ui.Input("wifi_name", ctx.T("guestguide.field.wifiName"), u.WifiName) with { MaxLength = 100, Id = "wn" + I(u.Id) },
                        Ui.Input("wifi_pass", ctx.T("guestguide.field.wifiPass"), u.WifiPass) with { MaxLength = 100, Id = "wp" + I(u.Id) }),
                    Ui.Checkbox("wifi_qr", ctx.T("guestguide.field.wifiQr"), u.WifiQr) with { Id = "wq" + I(u.Id) },
                    Ui.TextArea("access", ctx.T("guestguide.field.access"), u.Access, 3) with { Id = "ac" + I(u.Id) },
                    FieldInputs(fields, x => extras.GetValueOrDefault(u.Id)?.GetValueOrDefault(x.Id) ?? "", idSuffix: "u" + I(u.Id)),
                    Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                        Ui.Button(ctx.T("guestguide.admin.openUnit"), UnitUrl(u.Id), UiButtonKind.Ghost, "ti-pencil")))));
        }
        if (units.Count > 0 && (await GuideChoices.LanguagesAsync(ctx, ct)).Count > 1) nodes.Add(Ui.Muted(ctx.T("guestguide.unit.accessLanguages")));
        return PluginResult.Page(Ui.Stack(nodes.ToArray()), ctx.T("guestguide.admin.access"));
    }

    // ---- printing --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Every unit with what its card will carry (a Wi-Fi code or not, protected or open) and its own PDFs, then several cards in one PDF — the units
    /// ticked (the visible ones to begin with). The form posts; the PDF itself is the GET address it leads to (<c>&amp;units=1,2</c>; without it, every
    /// visible unit).
    /// </summary>
    public static async Task<PluginResult> PrintAsync(IPluginContext ctx, CancellationToken ct)
    {
        var all = await new GuideStore(ctx.Data).UnitsAsync(ct);
        var req = ctx.Request;
        if (req.IsPost)
        {
            var to = Section + "/print?pdf=1&format=" + Uri.EscapeDataString(req.F("format")) + "&lang=" + Uri.EscapeDataString(req.F("lang")) + (On(req.F("en")) ? "&en=1" : "");
            // "pick": the form carried the check list (by position, as drawn) — a post without it prints every visible unit, as before
            if (req.Form.ContainsKey("pick"))
            {
                var ids = all.Where((u, i) => On(req.F("units~" + I(i)))).Select(u => I(u.Id)).ToList();
                if (ids.Count == 0) return PluginResult.Redirect(Section + "/print", ctx.T("guestguide.admin.importNone"), true);
                to += "&units=" + string.Join(",", ids);
            }
            return PluginResult.Redirect(to);
        }
        if (req.Q("pdf") == "1")
        {
            var wanted = req.Q("units").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var x) ? x : 0).Where(x => x > 0).ToHashSet();
            var units = (wanted.Count > 0 ? all.Where(u => wanted.Contains(u.Id)) : all.Where(u => u.Active)).ToList();
            if (units.Count == 0) return PluginResult.Redirect(Section + "/print", ctx.T("guestguide.admin.noUnits"), true);
            return await PdfAsync(ctx, units, "guestguide-all", ct);
        }
        var def = GuideView.DefaultLocale(ctx);
        var langs = await GuideChoices.LanguagesAsync(ctx, ct);

        var rows = all.Select(u => Ui.RowFor(u.Name + " " + u.Slug,
            Ui.Inline(Ui.Link(u.Name, UnitUrl(u.Id)), u.Active ? null : Ui.Badge(ctx.T("guestguide.unit.hidden"), UiTone.Muted)),
            !u.WifiQr ? (UiNode)(Ui.Muted(ctx.T("guestguide.unit.no")) with { Inline = true })
                : u.WifiName.Length == 0 ? Ui.Badge(ctx.T("guestguide.unit.noWifi"), UiTone.Warning)
                : Ui.Badge(ctx.T("guestguide.unit.yes"), UiTone.Success),
            ProtectionBadge(ctx, u),
            Ui.Inline(
                Ui.Button(ctx.T("guestguide.admin.cardA6"), UnitUrl(u.Id) + "/card", UiButtonKind.Ghost, "ti-file-type-pdf", small: true) with { NewTab = true },
                Ui.Button(ctx.T("guestguide.admin.cardTent"), UnitUrl(u.Id) + "/card?format=tent", UiButtonKind.Ghost, "ti-tent", small: true) with { NewTab = true })));
        var table = Ui.Table(new[]
            {
                Ui.Column(ctx.T("guestguide.unit.col")), Ui.Column(ctx.T("guestguide.unit.wifiOnCard")), Ui.Column(ctx.T("guestguide.unit.protection")),
                Ui.Column("", actions: true)
            }, rows, emptyText: ctx.T("guestguide.admin.noUnits"));

        // the English line only where it adds something: with the card in English it would say the same twice
        UiNode? english = langs.Count > 1
            ? GuideUi.When(Ui.Checkbox("en", ctx.T("guestguide.admin.cardEnglish"), false), "lang", langs.Where(l => l != "en").ToArray())
            : def != "en" ? Ui.Checkbox("en", ctx.T("guestguide.admin.cardEnglish"), false) : null;
        var several = all.Count == 0 ? null : Ui.Card(ctx.T("guestguide.unit.printSeveral"), Ui.Form(
            Ui.Hidden("pick", "1"),
            new UiCheckList("units", ctx.T("guestguide.unit.printUnits"))
            {
                Options = all.Select(u => Ui.Option(I(u.Id), u.Name)).ToList(), Checked = all.Where(u => u.Active).Select(u => I(u.Id)).ToList()
            },
            Ui.Select("format", ctx.T("guestguide.admin.format"), GuidePrint.FormatCard,
                Ui.Option(GuidePrint.FormatCard, ctx.T("guestguide.admin.cardA6")), Ui.Option(GuidePrint.FormatTent, ctx.T("guestguide.admin.cardTent"))) with { Help = ctx.T("guestguide.admin.printHelp") },
            langs.Count > 1 ? Ui.Select("lang", ctx.T("guestguide.admin.cardLang"), def, langs.Select(l => Ui.Option(l, GuideLanguages.Name(l))).ToArray()) : Ui.Hidden("lang", def),
            english,
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.makePdf"), icon: "ti-file-type-pdf"))) with { Action = Section + "/print" });
        return PluginResult.Page(Ui.Columns(
                new UiNode?[] { table, several },
                new UiNode?[]
                {
                    Ui.Card(ctx.T("guestguide.admin.guestUrl"), GuestUrlWarning(ctx), Ui.Text(GuidePrint.GuestBase(ctx, def)) with { Mono = true },
                        Ui.Button(ctx.T("guestguide.admin.cardSettings"), Section + "/" + SettingsUrl(GuestGuidePlugin.GroupCards), UiButtonKind.Ghost, "ti-settings", small: true))
                }),
            ctx.T("guestguide.admin.print"));
    }
}
