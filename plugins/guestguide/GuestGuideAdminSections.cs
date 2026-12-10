using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>Back office: sections and their entries (GuideAdmin).</summary>
public static partial class GuideAdmin
{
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
}
