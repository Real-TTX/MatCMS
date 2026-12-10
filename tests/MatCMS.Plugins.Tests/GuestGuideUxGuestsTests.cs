using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MatCMS.Plugin.GuestGuide;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Guest Guide 0.6, the guest links in the back office: a reload of the share page makes no second guest, the list by state (tabs), whether the guest
/// opened the link (a guest's visit counts, the admin's does not), unblocking without a new link, a direct booking's dates locked, a changed language
/// said, the preview of the guest's page (admin only, no token, nothing written), the steps that guests really see, and the greeting of a booking's name.
/// </summary>
public class GuestGuideUxGuestsTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideUxGuestsTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string Day(int offset) => GuideGuests.DayText(GuideGuests.Today.AddDays(offset));
    private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    private static string TokenIn(string page) => Regex.Match(page, @"/guide/g/([A-Za-z0-9_-]{20,64})").Groups[1].Value;

    private async Task<long> UnitAsync(string name, string wifiPass = "", string extra = "")
    {
        await _f.InstallAsync();
        var res = await _f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = name, ["check_in"] = "15:00", ["check_out"] = "10:00", ["wifi_name"] = "Netz-" + name, ["wifi_pass"] = wifiPass,
            ["secret_mode"] = "key", ["wifi_qr"] = "true", ["active"] = "true", ["ob_travel"] = "Parken am Tor " + name + "." + extra
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return long.Parse(Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
    }

    private long GuestIdOf(string token) =>
        _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT guest_id AS Value FROM p_guestguide_guest_keys WHERE hash = {0}", Sha(token)).AsEnumerable().Single());

    private Dictionary<string, string> NewLink(long unit, string name, int arrivalIn, int nights, string locale = "de") => new()
    {
        ["action"] = "save", ["first_name"] = name, ["unit_id"] = unit.ToString(CultureInfo.InvariantCulture), ["arrival"] = Day(arrivalIn), ["departure"] = Day(arrivalIn + nights), ["locale"] = locale
    };

    private async Task<(long Id, string Token)> LinkAsync(long unit, string name, int arrivalIn, int nights, string locale = "de")
    {
        var res = await _f.PostAsync("/admin/p/guestguide/guests/0", NewLink(unit, name, arrivalIn, nights, locale));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var token = TokenIn(await res.Content.ReadAsStringAsync());
        return (GuestIdOf(token), token);
    }

    [Fact]
    public void A_bookings_name_greets_a_family_and_a_title_with_its_name()
    {
        Assert.Equal("Familie Müller", GuideGuests.FirstName("Familie Müller"));
        Assert.Equal("Fam. Müller", GuideGuests.FirstName(" Fam.  Müller "));
        Assert.Equal("family Smith", GuideGuests.FirstName("family Smith"));                      // kept as typed
        Assert.Equal("Herr Müller", GuideGuests.FirstName("Herr Müller"));
        Assert.Equal("Mr Smith", GuideGuests.FirstName("Mr Smith"));
        Assert.Equal("Herr Dr. Müller", GuideGuests.FirstName("Herr Dr. Müller"));
        Assert.Equal("Anna", GuideGuests.FirstName("Dr. Anna Muster"));
        Assert.Equal("Anna", GuideGuests.FirstName("Frau Anna Muster"));
        Assert.Equal("Ivana", GuideGuests.FirstName("Ivana Gost"));
        Assert.Equal("", GuideGuests.FirstName("   "));
        Assert.True(GuideGuests.FirstName("Familie " + new string('x', 200)).Length <= GuideGuests.NameMax);
    }

    [Fact]
    public async Task A_reload_of_the_share_page_makes_no_second_guest_and_only_the_newest_link_opens()
    {
        var unit = await UnitAsync("Once");
        var form = await _f.Admin.GetStringAsync("/admin/p/guestguide/guests/0");
        var once = Regex.Match(form, "name=\"once\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        Assert.Equal(32, once.Length);
        var fields = NewLink(unit, "Familie Einmal", 4, 3);
        fields["once"] = once;
        fields["__RequestVerificationToken"] = AppFactory.Token(form)!;
        var first = await _f.Admin.PostAsync("/admin/p/guestguide/guests/0", new FormUrlEncodedContent(fields));
        var firstPage = await first.Content.ReadAsStringAsync();
        var firstToken = TokenIn(firstPage);
        Assert.Contains("is ready", Decode(firstPage));
        // the browser sends the same form again (F5, pull to refresh)
        var again = await _f.Admin.PostAsync("/admin/p/guestguide/guests/0", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var againPage = Decode(await again.Content.ReadAsStringAsync());
        Assert.Contains("This guest link already existed", againPage);
        var againToken = TokenIn(againPage);
        Assert.NotEqual(firstToken, againToken);
        Assert.Equal(1, _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_guestguide_guests WHERE first_name = 'Familie Einmal'").AsEnumerable().Single()));
        // only the hash of the one-time value is kept
        Assert.Equal(Sha(once), _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT once AS Value FROM p_guestguide_guests WHERE first_name = 'Familie Einmal'").AsEnumerable().Single()));
        var guest = _f.App.Browser();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/g/" + firstToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/g/" + againToken)).StatusCode);
        // the page to share: the message and the link to copy, the preview instead of the token in the host's browser
        Assert.Contains("data-copy=\"#f-message\"", againPage);
        Assert.Contains("data-copy=\"#f-link\"", againPage);
        Assert.Contains("/guide/g/vorschau?guest=", againPage);
        Assert.DoesNotContain("href=\"" + "http://localhost/guide/g/" + againToken, againPage);
        // a form without the one-time value (an older page, a script) still makes its link
        Assert.Equal(HttpStatusCode.OK, (await _f.PostAsync("/admin/p/guestguide/guests/0", NewLink(unit, "Ohne Einmal", 4, 3))).StatusCode);
    }

    [Fact]
    public async Task The_list_has_tabs_by_state_and_shows_whether_the_guest_opened_the_link()
    {
        var unit = await UnitAsync("Liste");
        var (coming, comingToken) = await LinkAsync(unit, "Kommt-Bald", 6, 2);
        var (past, _) = await LinkAsync(unit, "War-Schon-Da", -6, 3);
        var (blocked, _) = await LinkAsync(unit, "Gesperrt-Gast", 3, 2);
        await _f.PostAsync("/admin/p/guestguide/guests/" + blocked, new Dictionary<string, string> { ["action"] = "revoke" });

        var current = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests"));
        Assert.Contains("Kommt-Bald", current);
        Assert.DoesNotContain("War-Schon-Da", current);
        Assert.DoesNotContain("Gesperrt-Gast", current);
        Assert.Contains("Arrives in 6 days", current);
        Assert.Contains("?state=past", current);
        var pastPage = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests?state=past"));
        Assert.Contains("War-Schon-Da", pastPage);
        Assert.DoesNotContain("Kommt-Bald", pastPage);
        Assert.Contains("Left · link until", pastPage);
        Assert.Contains("Gesperrt-Gast", Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests?state=revoked")));
        var all = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests?state=all"));
        Assert.True(all.IndexOf("Kommt-Bald", StringComparison.Ordinal) < all.IndexOf("War-Schon-Da", StringComparison.Ordinal));

        // not opened yet; the host's own look (signed in) does not count, the guest's does
        Assert.Null(Opened(coming));
        Assert.Equal(HttpStatusCode.OK, (await _f.Admin.GetAsync("/guide/g/" + comingToken)).StatusCode);
        Assert.Null(Opened(coming));
        // a link preview (WhatsApp fetches the page when the host sends it) and a fetch that is not a navigation are not the guest either
        Assert.Equal(HttpStatusCode.OK, (await Get(comingToken, "WhatsApp/2.24.1 A", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(comingToken, Edge, "cors")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _f.App.Browser().GetAsync("/guide/g/" + comingToken)).StatusCode);   // no user agent at all
        Assert.Null(Opened(coming));
        Assert.Equal(HttpStatusCode.OK, (await Get(comingToken, Edge, "navigate")).StatusCode);
        Assert.NotNull(Opened(coming));
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests/" + coming));
        Assert.Contains("First opened", page);
        Assert.Contains("Create and share a new link", page);
        Assert.Null(Opened(past));
    }

    private const string Edge = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 Edg/131.0";

    private Task<HttpResponseMessage> Get(string token, string ua, string? fetchMode)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/guide/g/" + token);
        req.Headers.TryAddWithoutValidation("User-Agent", ua);
        if (fetchMode is not null) req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", fetchMode);
        return _f.App.Browser().SendAsync(req);
    }

    private DateTime? Opened(long id) =>
        _f.Db(db => db.Database.SqlQueryRaw<DateTime?>("SELECT opened_first AS Value FROM p_guestguide_guests WHERE id = {0}", id).AsEnumerable().Single());

    [Fact]
    public async Task A_blocked_link_can_be_unblocked_and_the_link_already_sent_opens_again()
    {
        var unit = await UnitAsync("Frei");
        var (id, token) = await LinkAsync(unit, "Bea", 2, 2);
        var guest = _f.App.Browser();
        await _f.PostAsync("/admin/p/guestguide/guests/" + id, new Dictionary<string, string> { ["action"] = "revoke" });
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/g/" + token)).StatusCode);
        Assert.Contains("Unblock", Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests/" + id)));
        var res = await _f.PostAsync("/admin/p/guestguide/guests/" + id, new Dictionary<string, string> { ["action"] = "unrevoke" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/g/" + token)).StatusCode);   // the same link, no new one
    }

    [Fact]
    public async Task A_direct_bookings_dates_are_not_changed_here_and_a_changed_language_is_said()
    {
        var unit = await UnitAsync("Buchung");
        var (id, _) = await LinkAsync(unit, "Ida", 8, 4);
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_guestguide_guests SET ref = 'booking:999999', source = 'booking' WHERE id = {0}", id));
        var form = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests/" + id));
        Assert.Contains("Comes from the booking and follows it", form);
        Assert.Matches("name=\"arrival\"[^>]*disabled", form);
        Assert.DoesNotContain("value=\"delete\"", form);                                          // blocking is the one way for such a link
        var res = await _f.PostAsync("/admin/p/guestguide/guests/" + id, new Dictionary<string, string>
        {
            ["action"] = "save", ["first_name"] = "Familie Ida", ["arrival"] = Day(20), ["departure"] = Day(22), ["locale"] = "en"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(Day(8), _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT arrival AS Value FROM p_guestguide_guests WHERE id = {0}", id).AsEnumerable().Single()));
        Assert.Equal("Familie Ida", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT first_name AS Value FROM p_guestguide_guests WHERE id = {0}", id).AsEnumerable().Single()));
        Assert.True(_f.Db(db => db.Database.SqlQueryRaw<bool>("SELECT name_set AS Value FROM p_guestguide_guests WHERE id = {0}", id).AsEnumerable().Single()));
        Assert.Contains("Language changed", Decode(await _f.Admin.GetStringAsync(res.Headers.Location!.ToString())));
    }

    [Fact]
    public async Task The_preview_shows_the_guests_page_to_the_admin_only_and_writes_nothing()
    {
        var unit = await UnitAsync("Vorschau", "Geheim-2027");
        var (id, _) = await LinkAsync(unit, "Familie Vorschau", 7, 4);
        var res = await _f.Admin.GetAsync("/guide/g/vorschau?guest=" + id);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var page = Decode(await res.Content.ReadAsStringAsync());
        Assert.Contains("Willkommen, Familie Vorschau!", page);
        Assert.Contains("Vorschau – so sieht es ein Gast", page);
        Assert.Contains("Parken am Tor Vorschau.", page);
        Assert.DoesNotContain("Geheim-2027", page);                                            // a week before arrival the guest does not see it — nor does the preview
        Assert.Contains("name=\"time\"", page);
        Assert.Matches("name=\"time\"[^>]*disabled", page);
        Assert.False(res.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("guestguide.guest=")));
        Assert.Null(Opened(id));
        // a sample guest in the stay: the secrets are there, as for a guest then
        var during = Decode(await _f.Admin.GetStringAsync("/guide/g/vorschau?unit=" + Slug(unit) + "&phase=during"));
        Assert.Contains("Geheim-2027", during);
        Assert.Contains("Willkommen, Anna!", during);
        Assert.DoesNotContain("Geheim-2027", Decode(await _f.Admin.GetStringAsync("/guide/g/vorschau?unit=" + Slug(unit) + "&phase=before")));
        // for anybody else it is an unknown link
        Assert.Equal(HttpStatusCode.NotFound, (await _f.App.Browser().GetAsync("/guide/g/vorschau?guest=" + id)).StatusCode);
    }

    private string Slug(long unit) =>
        _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT slug AS Value FROM p_guestguide_units WHERE id = {0}", unit).AsEnumerable().Single());

    [Fact]
    public async Task A_new_link_with_several_units_starts_without_a_unit_and_is_refused_without_one()
    {
        await UnitAsync("Wahl-A");
        await UnitAsync("Wahl-B");
        var form = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests/0"));
        Assert.Contains("<option value=\"\" selected>Choose a unit …</option>", form);
        var res = await _f.PostAsync("/admin/p/guestguide/guests/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["first_name"] = "Ohne Unterkunft", ["unit_id"] = "", ["arrival"] = Day(3), ["departure"] = Day(5), ["locale"] = "de"
        });
        Assert.Contains("Please choose the unit.", Decode(await res.Content.ReadAsStringAsync()));
    }
}

/// <summary>The steps of a personal link say whether guests see them — built like the guest's page (own app: the content of the shared one varies).</summary>
public class GuestGuideUxStepsTests
{
    [Fact]
    public async Task Each_step_says_whether_guests_see_it()
    {
        using var f = new GuestGuideApp();
        await f.InstallAsync();
        var res = await f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = "Leer", ["active"] = "true", ["ob_travel"] = "Parken hinter dem Haus."
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var page = Decode(await f.Admin.GetStringAsync("/admin/p/guestguide/onboarding"));
        Assert.Contains("1. Getting here", page);                                                 // the number in the title (a phone card's head)
        Assert.Contains("Shown", page);
        Assert.Contains("Empty – guests do not see it", page);                                    // keys: no text, no access
        Assert.Contains("Empty – shows only with a direct booking's online check-in", page);
        Assert.Contains("/guide/g/vorschau?unit=leer", page);
        await f.PostAsync("/admin/p/guestguide/onboarding", new Dictionary<string, string> { ["action"] = "toggle", ["id"] = "travel" });
        page = Decode(await f.Admin.GetStringAsync("/admin/p/guestguide/onboarding"));
        Assert.Contains("Hidden", page);
        Assert.Contains(">Show<", page);
    }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
}
