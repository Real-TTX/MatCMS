using System.Globalization;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>The back office's menu: the section, its pages and the links of its own sidebar (GuideAdmin).</summary>
public static partial class GuideAdmin
{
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
}
