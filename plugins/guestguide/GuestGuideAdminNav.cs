namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// The back office's menu: the section, its pages and the links of its own sidebar (GuideAdmin). Grouped by what the owner works on — the overview first
/// (the section opens there), then the units with what belongs to them on site (Wi-Fi and access, the printed cards), the contents and their
/// translations, the guests, and the settings: each group of settings a link of its own, so "Allgemein" no longer stands twice (sidebar and sub-menu).
/// </summary>
public static partial class GuideAdmin
{
    public static void Register(IPluginBuilder b)
    {
        b.Admin.Section("guestguide.nav", "ti-book-2", AdminGroup.Content, 45)
            // the FIRST page is where the section opens (the host's rule) — the overview of what is ready and what is missing
            .Page("start", null, StartAsync)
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
            .Page("translations/{kind}/{id}", null, TranslateAsync)
            .Page("fields", null, FieldsAsync)
            .Page("fields/{id}", null, FieldAsync)
            .Page("languages", null, LanguagesAsync)
            .Page("print", null, PrintAsync)
            .Link("guestguide.home.title", "start", "ti-layout-dashboard")
            .Link("guestguide.admin.units", "units", "ti-home", "guestguide.nav.units", false, "units/{id}", "units/{id}/card", "units/{id}/qr")
            .Link("guestguide.admin.access", "access", "ti-wifi")
            .Link("guestguide.admin.print", "print", "ti-printer")
            .Link("guestguide.admin.sections", "sections", "ti-layout-grid", "guestguide.nav.content", false, "sections/{id}", "entries/{id}")
            .Link("guestguide.admin.translations", "translations", "ti-language", null, false, "translations/{kind}/{id}")
            .Link("guestguide.admin.guests", "guests", "ti-users", "guestguide.nav.guests", false, "guests/{id}")
            .Link("guestguide.admin.onboardingNav", "onboarding", "ti-list-numbers")
            // one link per group of settings (the host matches a link with a query exactly, so the right one is marked); the bare _settings still opens the first
            .Link(GuestGuidePlugin.GroupLook, SettingsUrl(GuestGuidePlugin.GroupLook), "ti-device-mobile", "guestguide.nav.settings")
            .Link(GuestGuidePlugin.GroupStay, SettingsUrl(GuestGuidePlugin.GroupStay), "ti-clock")
            .Link(GuestGuidePlugin.GroupCards, SettingsUrl(GuestGuidePlugin.GroupCards), "ti-qrcode")
            .Link("guestguide.admin.fields", "fields", "ti-forms", null, false, "fields/{id}")
            .Link("guestguide.admin.languages", "languages", "ti-world");
        b.Admin.Tile(TileAsync);
        b.Admin.Attention(AttentionAsync);
    }

    // ---- ways into the settings from the pages that depend on them -----------------------------------------------------------

    /// <summary>A small button to the shared check-in/check-out times — for next to a unit's choice "Zeiten für alle Unterkünfte".</summary>
    internal static UiNode HouseTimesButton(IPluginContext ctx) =>
        Ui.Button(ctx.T("guestguide.home.editHouseTimes"), Section + "/" + SettingsUrl(GuestGuidePlugin.GroupStay), UiButtonKind.Ghost, "ti-clock", small: true);

    /// <summary>A small button to the map service — for next to a choice "Route aus der Adresse".</summary>
    internal static UiNode MapServiceButton(IPluginContext ctx) =>
        Ui.Button(ctx.T("guestguide.home.changeMapService"), Section + "/" + SettingsUrl(GuestGuidePlugin.GroupLook), UiButtonKind.Ghost, "ti-map", small: true);

    /// <summary>
    /// The setting "Webadresse der QR-Karten" holds something <see cref="GuidePrint.GuestBase"/> does not use (no scheme, a query): the cards then
    /// silently print the website's address, so the page that shows the cards' address says so. Null while the setting is empty or used.
    /// </summary>
    internal static UiNode? GuestUrlWarning(IPluginContext ctx) =>
        GuestUrlUnused(ctx) is { } value ? Ui.Alert(ctx.T("guestguide.home.guestUrlInvalid", value), UiTone.Warning) : null;

    private static string? GuestUrlUnused(IPluginContext ctx)
    {
        var own = (ctx.Settings.Get(GuidePrint.GuestUrlKey) ?? "").Trim().TrimEnd('/');
        return own.Length == 0 || GuidePrint.GuestBase(ctx, GuideView.DefaultLocale(ctx)) == own ? null : own;
    }
}
