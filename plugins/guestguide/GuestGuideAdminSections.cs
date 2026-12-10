using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Back office: sections and their entries (GuideAdmin). The list says what a guest really sees (switched on AND with something to show), a new section
/// is made at once from the list's dialog (so its entries can be added straight away), a section's own fields come before its generic texts, and a
/// field that only matters for one choice shows only while that choice is made (<see cref="GuideUi.When{T}"/>).
/// </summary>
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
        var view = AdminView(ctx, units, sections, entries);
        // "Gilt für" only when it says something: names for a section meant for some units, nothing for "all" (most rows)
        var restricted = units.Count > 1 && sections.Any(s => s.Units.Count > 0);
        var rows = sections.Select((s, i) =>
        {
            var title = GuidePublic.TitleOf(ctx, s);
            var kindName = ctx.T("guestguide.kind." + s.Kind + ".name");
            var cells = new List<object?>
            {
                // the kind as a second line under the title, only where the title does not already say it ("Ankommen" / "Ankommen")
                Ui.Stack(Ui.Link(title, SectionUrl(s.Id)), kindName == title ? null : Ui.Text(kindName) with { Muted = true, Inline = true })
            };
            if (restricted) cells.Add(Ui.Text(string.Join(", ", units.Where(u => s.Units.Contains(u.Id)).Select(u => u.Name))) with { Inline = true });
            cells.Add(SectionKind.HasEntries(s.Kind) ? I(entries.Count(e => e.SectionId == s.Id)) : "");
            cells.Add(SectionState(ctx, view, s));
            cells.Add(Ui.Inline(
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", I(s.Id), icon: "ti-arrow-up") : null,
                i < sections.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", I(s.Id), icon: "ti-arrow-down") : null,
                ToggleAction(ctx, s.Active, "toggle", s.Id),
                Ui.Button(ctx.T("guestguide.admin.edit"), SectionUrl(s.Id), UiButtonKind.Ghost, "ti-pencil", small: true)));
            return Ui.RowFor(title + " " + kindName, cells.ToArray());
        });
        var columns = new List<UiColumn> { Ui.Column(ctx.T("guestguide.field.title")) };
        if (restricted) columns.Add(Ui.Column(ctx.T("guestguide.admin.forUnits")) with { Phone = false });
        columns.Add(Ui.Column(ctx.T("guestguide.admin.entries"), right: true) with { Phone = false });
        columns.Add(Ui.Column(ctx.T("guestguide.admin.state")));
        columns.Add(Ui.Column("", actions: true));
        var table = Ui.Table(columns, rows, emptyText: ctx.T("guestguide.admin.noSections")) with
        {
            Below = new UiNode[] { Ui.Button(ctx.T("guestguide.admin.newSection"), "#", icon: "ti-plus") with { Opens = "gg-new-section" } }
        };
        // the dialog MAKES the section (an empty one is not shown to guests): its page then opens with the list of entries and "add a place" at hand
        var add = Ui.Form(
            Ui.Select("kind", ctx.T("guestguide.field.kind"), SectionKind.Places, SectionKind.All.Select(k => Ui.Option(k, ctx.T("guestguide.kind." + k + ".name"))).ToArray())
                with { Help = ctx.T("guestguide.admin.kindsHelp") },
            new UiKeyValue(SectionKind.All.Select(k => new UiKeyValueItem(ctx.T("guestguide.kind." + k + ".name"), ctx.T("guestguide.kind." + k + ".help"))).ToList()),
            Ui.Input("title", ctx.T("guestguide.field.title")) with { MaxLength = 120, Help = ctx.T("guestguide.field.titleHelp") },
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.sec.create"), name: "action", value: "create", icon: "ti-plus"))) with { Action = SectionUrl(0) };
        var head = Ui.PageHead(null, null, Ui.Button(ctx.T("guestguide.admin.open"), GuidePublic.Root, UiButtonKind.Ghost, "ti-external-link") with { NewTab = true });
        return PluginResult.Page(Ui.Stack(head, table, Ui.Dialog("gg-new-section", ctx.T("guestguide.admin.newSection"), add)), ctx.T("guestguide.admin.sections"));
    }

    /// <summary>
    /// What guests see, built from the lists the page has read anyway (default language, switched-on units and entries): "sichtbar" must mean what
    /// <see cref="GuideView.Visible"/> means — a switched-on section with nothing in it is hidden from guests too.
    /// </summary>
    private static GuideView AdminView(IPluginContext ctx, IReadOnlyList<Unit> units, IReadOnlyList<Section> sections, IReadOnlyList<Entry> entries) => new()
    {
        Units = units.Where(u => u.Active).Select(u => GuideChoices.WithTimes(ctx, u)).ToList(),
        Sections = sections.Where(s => s.Active).ToList(),
        Entries = entries.Where(e => e.Active).ToList(),
        Locale = GuideView.DefaultLocale(ctx)
    };

    /// <summary>Some guest sees the section: on the house page (a section for every unit) or on the page of a unit it is meant for — what it shows depends on the unit.</summary>
    private static bool SeenByGuests(GuideView view, Section s) =>
        (s.Units.Count == 0 && view.HasContent(s, null)) || view.Units.Any(u => s.AppliesTo(u.Id) && view.HasContent(s, u));

    private static UiBadge SectionState(IPluginContext ctx, GuideView view, Section s) =>
        !s.Active ? Ui.Badge(ctx.T("guestguide.sec.hidden"), UiTone.Muted)
        : SeenByGuests(view, s) ? Ui.Badge(ctx.T("guestguide.sec.visible"), UiTone.Success)
        : Ui.Badge(ctx.T("guestguide.sec.empty"), UiTone.Warning);

    private static UiAction ToggleAction(IPluginContext ctx, bool active, string action, long id) =>
        Ui.Action(ctx.T(active ? "guestguide.sec.hide" : "guestguide.sec.show"), action, I(id), icon: active ? "ti-eye-off" : "ti-eye");

    /// <summary>A row action posts to the page's address, <c>?lang=</c> included (it carries no field of its own): back to the language it came from.</summary>
    private static string RowLang(IPluginContext ctx, IReadOnlyList<string> langs, string def) =>
        ctx.Request.Q("lang") is var l && l != def && langs.Contains(l) ? "?lang=" + l : "";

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
        if (req.IsPost && section is null && req.Action is "create" or "")
        {
            // "Neuer Abschnitt" of the list: made at once (switched on — an empty section is not shown to guests anyway)
            var r = await GuideActions.SaveSectionAsync(ctx, 0, kind, new Dictionary<string, string> { ["title"] = req.F("title"), ["active"] = "1" }, def, ct);
            if (r.Error is null && await store.SectionAsync(r.Id, ct) is { } made)
                return PluginResult.Redirect(SectionUrl(made.Id),
                    ctx.T(SectionKind.HasEntries(kind) ? "guestguide.sec.created" : "guestguide.sec.createdPlain", GuidePublic.TitleOf(ctx, made)));
            error = r.Error;
        }
        else if (req.IsPost && req.Action is "save" or "delete" or "up" or "down" or "toggleEntry" or "deleteEntry")
        {
            var rowLang = RowLang(ctx, langs, def);
            switch (req.Action)
            {
                case "save":
                {
                    Dictionary<string, string> values;
                    if (isDefault)
                    {
                        // a field hidden by its choice (an own WhatsApp number while "the phone's" is chosen) posts nothing: what is not posted stays as stored
                        values = Posted(ctx, GuideActions.SectionFieldNames.Where(f => f != "units"), "active");
                        if (PostedUnits(ctx, units) is { } chosen) values["units"] = chosen;
                        else { error = ctx.T("guestguide.err.noUnitChosen"); break; }
                    }
                    else values = Posted(ctx, GuideStore.Translatable["section"]);
                    var r = await GuideActions.SaveSectionAsync(ctx, section?.Id ?? 0, kind, values, lang, ct);
                    if (r.Error is null)
                    {
                        if (isDefault && PostedPosition(ctx) is { } after) await GuideActions.MoveToAsync(store.Sections, DataQuery.Everything, r.Id, after, ct);
                        return PluginResult.Redirect(SectionUrl(r.Id) + (isDefault ? "" : "?lang=" + lang), ctx.T("guestguide.admin.saved"));
                    }
                    error = r.Error;
                    break;
                }
                case "delete" when section is not null:
                    await GuideActions.DeleteSectionAsync(ctx, section.Id, ct);
                    return PluginResult.Redirect(Section + "/sections", ctx.T("guestguide.admin.deleted", GuidePublic.TitleOf(ctx, section)));
                case "up" or "down" when section is not null && long.TryParse(req.F("id"), out var eid):
                    await GuideActions.MoveAsync(store.Entries, DataQuery.Everything.Eq("section_id", section.Id), eid, req.Action == "up" ? -1 : 1, ct);
                    return PluginResult.Redirect(SectionUrl(section.Id) + rowLang);
                case "toggleEntry" when section is not null && long.TryParse(req.F("id"), out var tid):
                    // hiding a place (closed in winter) is far more common than deleting it — one click in the list, no trip through the editor
                    if (await store.EntryAsync(tid, ct) is { } te && te.SectionId == section.Id)
                        await store.Entries.UpdateAsync(te.Id, new Dictionary<string, object?> { ["active"] = te.Active ? 0L : 1L }, ct);
                    return PluginResult.Redirect(SectionUrl(section.Id) + rowLang);
                case "deleteEntry" when section is not null && long.TryParse(req.F("id"), out var did):
                    // no longer offered in the list (deleting is in the entry's editor); kept for a page that was open during an update
                    await GuideActions.DeleteEntryAsync(ctx, did, ct);
                    return PluginResult.Redirect(SectionUrl(section.Id), ctx.T("guestguide.admin.entryDeleted"));
            }
        }
        var posted = req.IsPost;
        string V(string field, string current) => posted && req.Form.ContainsKey(field) ? req.F(field) : current;
        var title = section is null ? ctx.T("guestguide.admin.newSectionOf", ctx.T("guestguide.kind." + kind + ".name")) : GuidePublic.TitleOf(ctx, section);
        var alert = error is null ? null : Ui.Alert(error, UiTone.Error);
        var toList = Ui.Button(ctx.T("guestguide.admin.backTo", ctx.T("guestguide.admin.sections")), Section + "/sections", UiButtonKind.Ghost, "ti-arrow-left");
        var head = Ui.PageHead(null, null, toList with { Small = true },
            section is null ? null : Ui.Button(ctx.T("guestguide.admin.viewSection"), SectionPublicUrl(ctx, section, units, def), UiButtonKind.Ghost, "ti-external-link", small: true) with { NewTab = true });

        var entries = section is not null && SectionKind.HasEntries(kind) ? await store.EntriesAsync(section.Id, ct) : Array.Empty<Entry>();
        var texts = section is null || langs.Count < 2 ? GuideTexts.None : await store.TextsAsync(null, ct);
        int Open(string l) => Untranslated(texts, "section", section!.Id, l, TextsOf(section)) + entries.Sum(e => Untranslated(texts, "entry", e.Id, l, TextsOf(e)));
        // the entries (the restaurants, the rules …) FIRST: they are what is added most, and on a phone the section's own form below would mean scrolling past it every time
        var main = new List<UiNode?> { head, section is null ? null : LanguageTabs(ctx, langs, SectionUrl(section.Id), lang, def, Open) };
        if (section is not null && SectionKind.HasEntries(kind)) main.Add(EntriesCard(ctx, section, entries, texts, lang, isDefault));

        if (isDefault)
        {
            // the kind's own fields (the host, the route …) are why the section exists: they come before the texts every kind has
            var cards = new List<UiNode?>();
            string D(string key, string fallback) => V(key, section is null ? fallback : section.Get(key));
            var probe = section ?? new Section(0, kind, "", "", "", "", "", new System.Text.Json.Nodes.JsonObject(), Array.Empty<long>(), 0, true);
            switch (kind)
            {
                case SectionKind.Arrival:
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardRoute"),
                        Ui.TextArea("address", ctx.T("guestguide.field.address"), D("address", ""), 2) with { Help = ctx.T("guestguide.field.houseAddressHelp") },
                        MapModeField(ctx, V("map_mode", GuideChoices.MapMode(probe))), Ui.Inline(MapServiceButton(ctx)),
                        GuideUi.When(Ui.Input("map_url", ctx.T("guestguide.field.mapUrl"), D("map_url", "")) with { Help = ctx.T("guestguide.field.mapUrlHelp") }, "map_mode", GuideChoices.MapOwn)));
                    break;
                case SectionKind.Help:
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardHost"),
                        Ui.Input("host_name", ctx.T("guestguide.field.hostName"), D("host_name", "")) with { MaxLength = 60, Placeholder = "Andrea", Help = ctx.T("guestguide.field.hostNameHelp") },
                        Ui.Input("host_phone", ctx.T("guestguide.field.hostPhone"), D("host_phone", "")) with { Placeholder = "+385 91 234 5678", Help = ctx.T("guestguide.field.phoneHelp") },
                        Ui.Select("host_whatsapp_mode", ctx.T("guestguide.field.whatsappMode"), V("host_whatsapp_mode", GuideChoices.WhatsappMode(probe)),
                            Options(ctx, "guestguide.wa.", GuideChoices.WhatsappModes)) with { Help = ctx.T("guestguide.field.whatsappModeHelp") },
                        GuideUi.When(Ui.Input("host_whatsapp", ctx.T("guestguide.field.hostWhatsapp"), D("host_whatsapp", "")) with { Placeholder = "+385 91 234 5678", Help = ctx.T("guestguide.field.whatsappHelp") },
                            "host_whatsapp_mode", GuideChoices.WaOwn)));
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEmergency"),
                        Ui.Select("emergency_mode", ctx.T("guestguide.field.emergencyMode"), V("emergency_mode", GuideChoices.EmergencyMode(probe)),
                            Options(ctx, "guestguide.sos.", GuideChoices.EmergencyModes)),
                        GuideUi.When(Ui.Input("emergency", ctx.T("guestguide.field.emergency"), D("emergency", GuideChoices.DefaultEmergency)) with { MaxLength = 20, Help = ctx.T("guestguide.field.emergencyHelp") },
                            "emergency_mode", GuideChoices.EmergencyOn)));
                    break;
                case SectionKind.Closing:
                    cards.Add(Ui.Card(ctx.T("guestguide.admin.cardRebook"),
                        Ui.Muted(ctx.T("guestguide.admin.rebookHelp")),
                        Ui.Input("book_url", ctx.T("guestguide.field.bookUrl"), D("book_url", "")) with { Help = ctx.T("guestguide.field.bookUrlHelp") },
                        Ui.Input("code", ctx.T("guestguide.field.code"), D("code", "")) with { MaxLength = 40, Help = ctx.T("guestguide.field.codeHelp") }));
                    break;
            }
            cards.Add(Ui.Card(ctx.T("guestguide.admin.cardContent"),
                Ui.Input("title", ctx.T("guestguide.field.title"), V("title", section?.Title ?? "")) with
                {
                    MaxLength = 120, Placeholder = section is null ? ctx.T("guestguide.kind." + kind) : GuidePublic.TitleOf(ctx, section with { Title = "" }), Help = ctx.T("guestguide.field.titleHelp")
                },
                Ui.TextArea("intro", ctx.T("guestguide.field.intro"), V("intro", section?.Intro ?? ""), 3) with { Help = ctx.T("guestguide.field.introHelp") },
                Ui.TextArea("body", ctx.T("guestguide.field.body"), V("body", section?.Body ?? ""), 3) with { Help = ctx.T("guestguide.field.bodyHelp") }));

            var order = (await store.SectionsAsync(ct)).Select(s => (s.Id, GuidePublic.TitleOf(ctx, s))).ToList();
            var side = new List<UiNode?>
            {
                // shown first: visible to guests, for which units — then the icon and the place in the list
                Ui.Card(ctx.T("guestguide.admin.cardShown"),
                    new UiNode?[]
                    {
                        Ui.KeyValue((ctx.T("guestguide.field.kind"), ctx.T("guestguide.kind." + kind + ".name"))),
                        // the apartment's section shows each unit's own data (Wi-Fi, times, appliances): they are edited there, not here
                        kind == SectionKind.Apartment ? Ui.Button(ctx.T("guestguide.sec.unitData"), Section + "/units", UiButtonKind.Ghost, "ti-home", small: true) : null,
                        Ui.Checkbox("active", ctx.T("guestguide.field.activeSection"), posted ? On(req.F("active")) : section?.Active ?? true)
                    }
                    .Concat(UnitChoice(ctx, units, ShownUnits(ctx, units, posted, section?.Units ?? Array.Empty<long>())))
                    .Concat(new UiNode?[]
                    {
                        Ui.Select("icon", ctx.T("guestguide.field.icon"), V("icon", section?.Icon ?? ""), IconOptions(ctx, GuideIcons.Section, ctx.T("guestguide.admin.iconDefault"))),
                        PositionField(ctx, order, section?.Id ?? 0, posted ? req.F("position") : "")
                    }).ToArray()),
                // the address part: rarely needed, and a change makes the links guests already have lead nowhere — below, with the address it gives
                section is null ? null : Ui.Card(ctx.T("guestguide.sec.cardAddress"),
                    Ui.Input("slug", ctx.T("guestguide.sec.slug"), V("slug", section.Slug)) with
                    {
                        MaxLength = 60, Help = ctx.T("guestguide.sec.slugHelp", GuidePrint.GuestBase(ctx, def) + "/" + SectionPublicUnit(section, units) + "/" + section.Slug)
                    }),
                FormatHelp(ctx)
            };
            // the side's fields (status, icon, units) belong to the same form: the form spans both columns, the entries' list (forms of its own) stays above
            // it, and the buttons come after BOTH columns (on a phone the side's fields stand under the left column)
            main.Add(Ui.Form(new UiNode?[]
            {
                alert, Ui.Hidden("lang", lang), Ui.Hidden("kind", kind), Ui.Columns(cards, side),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"), toList,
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
                        Ui.TextArea("intro", ctx.T("guestguide.field.intro"), T("intro"), 3) with { Placeholder = section.Intro },
                        Ui.TextArea("body", ctx.T("guestguide.field.body"), T("body"), 3) with { Placeholder = section.Body }),
                },
                new UiNode?[] { FormatHelp(ctx) }),
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"), toList)) with { Action = SectionUrl(section.Id) });
        return PluginResult.Page(Ui.Stack(main.ToArray()), title);
    }

    /// <summary>The list of a section's entries: what one recognises a place by (picture, distance; a contact's number), its state and the row's actions.</summary>
    private static UiNode EntriesCard(IPluginContext ctx, Section section, IReadOnlyList<Entry> entries, GuideTexts texts, string lang, bool isDefault)
    {
        var kind = section.Kind;
        var q = isDefault ? "" : "?lang=" + lang;
        var places = kind is SectionKind.Places or SectionKind.Help;
        var pictures = kind == SectionKind.Places && entries.Any(e => e.Image.Length > 0);
        var columns = new List<UiColumn>();
        if (pictures) columns.Add(Ui.Column("") with { Phone = false });
        columns.Add(Ui.Column(ctx.T("guestguide.field.name")));
        if (!isDefault) columns.Add(Ui.Column(ctx.T("guestguide.admin.translation")));
        else if (places) columns.Add(Ui.Column(ctx.T("guestguide.field.category")));
        if (kind == SectionKind.Places) columns.Add(Ui.Column(ctx.T("guestguide.field.distance")) with { Phone = false });
        if (kind == SectionKind.Help) columns.Add(Ui.Column(ctx.T("guestguide.field.phone")));
        columns.Add(Ui.Column(ctx.T("guestguide.admin.state")));
        columns.Add(Ui.Column("", actions: true));
        var rows = entries.Select((e, i) =>
        {
            var cells = new List<object?>();
            if (pictures) cells.Add(e.Image.Length > 0 ? Ui.Img(Thumb(ctx, e.Image), e.Name, 40) : "");
            cells.Add(Ui.Link(e.Name, EntryUrl(e.Id) + q));
            if (!isDefault)
                cells.Add(Untranslated(texts, "entry", e.Id, lang, TextsOf(e)) > 0 ? Ui.Badge(ctx.T("guestguide.admin.untranslated"), UiTone.Warning) : Ui.Badge(ctx.T("guestguide.sec.translated"), UiTone.Success));
            else if (places) cells.Add(Ui.Text(e.Category) with { Inline = true });
            if (kind == SectionKind.Places) cells.Add(Ui.Text(e.Distance) with { Inline = true });
            if (kind == SectionKind.Help) cells.Add(Ui.Text(e.Phone) with { Inline = true });
            cells.Add(e.Active ? Ui.Badge(ctx.T("guestguide.sec.visible"), UiTone.Success) : Ui.Badge(ctx.T("guestguide.sec.hidden"), UiTone.Muted));
            cells.Add(Ui.Inline(
                i > 0 ? Ui.Action(ctx.T("guestguide.admin.up"), "up", I(e.Id), icon: "ti-arrow-up") : null,
                i < entries.Count - 1 ? Ui.Action(ctx.T("guestguide.admin.down"), "down", I(e.Id), icon: "ti-arrow-down") : null,
                ToggleAction(ctx, e.Active, "toggleEntry", e.Id),
                Ui.Button(ctx.T("guestguide.admin.edit"), EntryUrl(e.Id) + q, UiButtonKind.Ghost, "ti-pencil", small: true)));
            return Ui.RowFor(e.Name + " " + e.Category, cells.ToArray());
        });
        return Ui.Card(ctx.T("guestguide.kind." + kind + ".entries"),
            Ui.Table(columns, rows, searchPlaceholder: entries.Count > 10 ? ctx.T("guestguide.admin.search") : null, emptyText: ctx.T("guestguide.admin.noEntries")) with
            {
                Below = new UiNode[] { Ui.Button(ctx.T("guestguide.kind." + kind + ".add"), EntryUrl(0) + "?section=" + I(section.Id), icon: "ti-plus") }
            });
    }

    /// <summary>The unit part of a section's address: the house page for a section for every unit, else the first unit it is for.</summary>
    private static string SectionPublicUnit(Section s, IReadOnlyList<Unit> units) =>
        s.Units.Count == 0 ? GuidePublic.NoUnit : units.FirstOrDefault(u => s.Units.Contains(u.Id))?.Slug ?? GuidePublic.NoUnit;

    private static string SectionPublicUrl(IPluginContext ctx, Section s, IReadOnlyList<Unit> units, string def) => GuidePublic.Url(ctx, SectionPublicUnit(s, units), s.Slug, def);

    /// <summary>
    /// "Position in der Liste": at the top, or after one of the others — one save puts a row anywhere, where the arrows took a page load per place.
    /// Preselected is where the row stands now (a new one: at the end). Null when there is nothing to stand next to.
    /// </summary>
    private static UiSelect? PositionField(IPluginContext ctx, IReadOnlyList<(long Id, string Name)> order, long self, string posted)
    {
        var others = order.Where(o => o.Id != self).ToList();
        if (others.Count == 0) return null;
        var i = order.ToList().FindIndex(o => o.Id == self);
        var current = i == 0 ? "first" : "after:" + I(i < 0 ? others[^1].Id : order[i - 1].Id);
        var options = new[] { Ui.Option("first", ctx.T("guestguide.sec.posFirst")) }
            .Concat(others.Select(o => Ui.Option("after:" + I(o.Id), ctx.T("guestguide.sec.posAfter", o.Name)))).ToArray();
        return Ui.Select("position", ctx.T("guestguide.sec.position"), options.Any(o => o.Value == posted) ? posted : current, options);
    }

    /// <summary>The posted position: 0 = at the top, else the row to stand after; null = not posted (or not one of ours).</summary>
    private static long? PostedPosition(IPluginContext ctx)
    {
        var p = ctx.Request.F("position");
        if (p == "first") return 0;
        return p.StartsWith("after:", StringComparison.Ordinal) && long.TryParse(p[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var after) ? after : null;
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
                        // a field hidden by its choice (an own map link while "route from the address" is chosen) posts nothing and stays as stored
                        values = Posted(ctx, GuideActions.EntryFieldNames.Where(f => f != "units"), "active");
                        if (PostedUnits(ctx, units) is { } chosen) values["units"] = chosen;
                        else { error = ctx.T("guestguide.err.noUnitChosen"); break; }
                        if (req.Form.ContainsKey("section_id")) values["section_id"] = req.F("section_id");
                    }
                    else values = Posted(ctx, GuideStore.Translatable["entry"]);
                    var r = await GuideActions.SaveEntryAsync(ctx, entry?.Id ?? 0, section.Id, values, lang, ct);
                    if (r.Error is null)
                    {
                        // moved to another section: back to THAT one (the place in the old list means nothing there)
                        var at = (await store.EntryAsync(r.Id, ct))?.SectionId ?? section.Id;
                        if (isDefault && at == section.Id && PostedPosition(ctx) is { } after)
                            await GuideActions.MoveToAsync(store.Entries, DataQuery.Everything.Eq("section_id", section.Id), r.Id, after, ct);
                        var flash = at != section.Id && await store.SectionAsync(at, ct) is { } to
                            ? ctx.T("guestguide.sec.movedTo", GuidePublic.TitleOf(ctx, to)) : ctx.T("guestguide.admin.saved");
                        return PluginResult.Redirect(req.Action == "saveNew" ? EntryUrl(0) + "?section=" + I(at) : SectionUrl(at) + (isDefault ? "" : "?lang=" + lang), flash);
                    }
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
        // the way up and the guests' view at the top (the topbar's crumb ends at the guide) — the section is named on the button, not in a loose line
        var head = Ui.PageHead(null, null, back with { Small = true },
            Ui.Button(ctx.T("guestguide.admin.viewSection"), SectionPublicUrl(ctx, section, units, def), UiButtonKind.Ghost, "ti-external-link", small: true) with { NewTab = true });
        var texts = entry is null || langs.Count < 2 ? GuideTexts.None : await store.TextsAsync(null, ct);
        var tabs = entry is null ? null : LanguageTabs(ctx, langs, EntryUrl(entry.Id), lang, def, l => Untranslated(texts, "entry", entry.Id, l, TextsOf(entry)));
        // a review button has a label and a link only: nothing to format
        var format = kind == SectionKind.Closing ? null : FormatHelp(ctx);

        if (!isDefault)
        {
            var tr = (await store.TextsOfAsync("entry", entry!.Id, ct)).GetValueOrDefault(lang) ?? new Dictionary<string, string>();
            string T(string fld) => V(fld, tr.GetValueOrDefault(fld) ?? "");
            var places = kind is SectionKind.Places or SectionKind.Help;
            var fields = new UiNode?[]
            {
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
            };
            return PluginResult.Page(Ui.Stack(head, tabs, Ui.Form(
                alert, Ui.Hidden("lang", lang), Ui.Hidden("section", I(section.Id)),
                format is null ? Ui.Stack(fields) : Ui.Columns(fields, new[] { format }),
                Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"), back)) with { Action = EntryUrl(entry.Id) }), entry.Name);
        }

        var siblings = await store.EntriesAsync(section.Id, ct);
        var cards = new List<UiNode?>();
        UiNode? Icon(IEnumerable<(string, string)> icons, string none) => Ui.Select("icon", ctx.T("guestguide.field.icon"), V("icon", entry?.Icon ?? ""), IconOptions(ctx, icons, none));
        UiNode? iconField;
        var name = Ui.Input("name", ctx.T("guestguide.kind." + kind + ".entryName"), V("name", entry?.Name ?? "")) with { Required = true, MaxLength = 160 };
        var mapMode = V("map_mode", entry is null ? GuideChoices.MapAddress : GuideChoices.MapMode(entry));
        UiNode MapUrl() => GuideUi.When(Ui.Input("map_url", ctx.T("guestguide.field.mapUrl"), V("map_url", entry?.MapUrl ?? "")) with { Help = ctx.T("guestguide.field.mapUrlHelp") },
            "map_mode", GuideChoices.MapOwn);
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
                    MapModeField(ctx, mapMode), Ui.Inline(MapServiceButton(ctx)), MapUrl()));
                iconField = Icon(GuideIcons.Info, ctx.T("guestguide.admin.iconNone"));
                break;
            case SectionKind.Closing:
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEntry"), name,
                    Ui.Input("web_url", ctx.T("guestguide.field.reviewUrl"), V("web_url", entry?.WebUrl ?? "")) with { Required = true, Help = ctx.T("guestguide.field.reviewUrlHelp") }));
                iconField = Icon(GuideIcons.Review, ctx.T("guestguide.admin.iconDefault"));
                break;
            default: // places and help contacts
                // every spelling of a category is a filter button of its own for guests: the ones in use are named, so "Strand" is not typed as "Sandstrand"
                var used = siblings.Select(e => e.Category.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardEntry"), name,
                    Ui.Input("category", ctx.T("guestguide.field.category"), V("category", entry?.Category ?? "")) with
                    {
                        MaxLength = 60, Help = used.Count > 0 ? ctx.T("guestguide.sec.categoryUsed", string.Join(" · ", used)) : ctx.T("guestguide.kind." + kind + ".categoryHelp")
                    },
                    Ui.TextArea("text", ctx.T("guestguide.field.text"), V("text", entry?.Text ?? ""), 4),
                    Ui.Image("image", ctx.T("guestguide.field.image"), V("image", entry?.Image ?? ""))));
                cards.Add(Ui.Card(ctx.T("guestguide.admin.cardPlace"),
                    Ui.TextArea("address", ctx.T("guestguide.field.address"), V("address", entry?.Address ?? ""), 2),
                    MapModeField(ctx, mapMode), Ui.Inline(MapServiceButton(ctx)), MapUrl(),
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

        // another section of the same kind (a bakery entered under "Essen & Bars" that belongs under "Einkaufen"); the fields differ per kind, so only the same kind
        var sameKind = (await store.SectionsAsync(ct)).Where(s => s.Kind == kind).ToList();
        var moveTo = entry is not null && sameKind.Count > 1
            ? Ui.Select("section_id", ctx.T("guestguide.sec.section"), V("section_id", I(section.Id)), sameKind.Select(s => Ui.Option(I(s.Id), GuidePublic.TitleOf(ctx, s))).ToArray())
            : null;
        var position = PositionField(ctx, siblings.Select(e => (e.Id, e.Name)).ToList(), entry?.Id ?? 0, req.IsPost ? req.F("position") : "");
        // the place in THIS section's list means nothing once another section is chosen
        if (position is not null && moveTo is not null) position = GuideUi.When(position, "section_id", I(section.Id));
        var side = new UiNode?[]
        {
            Ui.Card(ctx.T("guestguide.admin.cardShown"),
                new UiNode?[] { Ui.Checkbox("active", ctx.T("guestguide.field.activeEntry"), req.IsPost ? On(req.F("active")) : entry?.Active ?? true) }
                    .Concat(UnitChoice(ctx, units, ShownUnits(ctx, units, req.IsPost, entry?.Units ?? Array.Empty<long>())))
                    .Concat(new UiNode?[] { iconField, moveTo, position }).ToArray()),
            format
        };
        var form = Ui.Form(
            alert, Ui.Hidden("lang", lang), Ui.Hidden("section", I(section.Id)),
            Ui.Columns(cards, side),
            Ui.FormActions(Ui.Submit(ctx.T("guestguide.admin.save"), name: "action", value: "save"),
                entry is null ? Ui.Submit(ctx.T("guestguide.admin.saveAndNew"), UiButtonKind.Ghost, "action", "saveNew") : null,
                back,
                entry is null ? null : Ui.Submit(ctx.T("guestguide.admin.delete"), UiButtonKind.Danger, "action", "delete", ctx.T("guestguide.admin.deleteEntryConfirm", entry.Name), "ti-trash")))
            with { Action = EntryUrl(entry?.Id ?? 0) };
        return PluginResult.Page(Ui.Stack(head, tabs, form), entry?.Name ?? ctx.T("guestguide.kind." + kind + ".add"));
    }
}
