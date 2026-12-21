using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Plugin.GuestGuide;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Guest Guide 0.4: personal guest links with onboarding (docs/guestguide-plugin.md §18) — made in the back office or asked for by the booking plugin
/// through <c>lodging.guide_link</c>; the token only as a hash, the secrets from the day before arrival to departure, wrong tokens counted, the guest's
/// name encoded, the end after N days, the check-in step through <c>lodging.checkin</c>.
/// </summary>
public class GuestGuideLinkTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideLinkTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string Day(int offset) => GuideGuests.DayText(GuideGuests.Today.AddDays(offset));
    private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private async Task<long> UnitAsync(string name, string wifiPass, string access)
    {
        await _f.InstallAsync();
        var res = await _f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = name, ["check_in"] = "15:00", ["check_out"] = "10:00", ["wifi_name"] = "Netz-" + name, ["wifi_pass"] = wifiPass,
            ["access"] = access, ["secret_mode"] = "key", ["wifi_qr"] = "true", ["active"] = "true", ["ob_travel"] = "Parken hinter dem Haus.", ["ob_keys"] = "Schlüssel ab 15 Uhr im Café Mira."
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return long.Parse(Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
    }

    /// <summary>Creates a link in the back office; returns its id and the token out of the one answer that shows it.</summary>
    private async Task<(long Id, string Token, string Page)> LinkAsync(long unit, string name, int arrivalIn, int nights, string locale = "de")
    {
        var res = await _f.PostAsync("/admin/p/guestguide/guests/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["first_name"] = name, ["unit_id"] = unit.ToString(CultureInfo.InvariantCulture), ["arrival"] = Day(arrivalIn), ["departure"] = Day(arrivalIn + nights), ["locale"] = locale
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                                             // answered to the POST itself — the token waits nowhere
        var page = await res.Content.ReadAsStringAsync();
        var token = Regex.Match(page, @"/guide/g/([A-Za-z0-9_-]{20,64})").Groups[1].Value;
        Assert.True(token.Length > 0, "no link in the answer");
        var id = _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT guest_id AS Value FROM p_guestguide_guest_keys WHERE hash = {0}", Sha(token)).AsEnumerable().Single());
        return (id, token, page);
    }

    [Fact]
    public void The_rules_of_a_link_are_pure()
    {
        var g = new GuestLink(1, "Anna", 1, new DateOnly(2027, 7, 3), new DateOnly(2027, 7, 10), "de", "", "", "", false, null, false);
        Assert.False(GuideGuests.SecretsOpen(g, new DateOnly(2027, 7, 1)));                       // two days before: not yet
        Assert.True(GuideGuests.SecretsOpen(g, new DateOnly(2027, 7, 2)));                        // the day before arrival
        Assert.True(GuideGuests.SecretsOpen(g, new DateOnly(2027, 7, 10)));                       // the day of departure
        Assert.False(GuideGuests.SecretsOpen(g, new DateOnly(2027, 7, 11)));
        Assert.False(GuideGuests.SecretsOpen(g with { Revoked = true }, new DateOnly(2027, 7, 5)));
        Assert.True(GuideGuests.Valid(g, new DateOnly(2027, 7, 24), 14));
        Assert.False(GuideGuests.Valid(g, new DateOnly(2027, 7, 25), 14));
        Assert.Equal(new DateOnly(2027, 7, 25), GuideGuests.DeleteFrom(g, 14));
        Assert.Equal("16:30", GuideGuests.Time(" 16:30 "));
        Assert.Null(GuideGuests.Time("25:00"));
        Assert.Null(GuideGuests.Time("16:30<script>"));
        Assert.Equal("Anna", GuideGuests.FirstName("  Anna Maria Muster "));
        Assert.Equal("Anna", GuideGuests.FirstName("Dr. Anna Muster"));
        Assert.Equal("Familie Muster", GuideGuests.GuestName("  Familie \n Muster "));
        Assert.Equal(GuideGuests.NameMax, GuideGuests.GuestName(new string('x', 200)).Length);
        // a row near the end of the calendar (a typo, a restore) never throws — the deletion job must keep running
        var far = g with { Arrival = DateOnly.MaxValue.AddDays(-2), Departure = DateOnly.MaxValue };
        Assert.True(GuideGuests.Valid(far, new DateOnly(2027, 7, 1), 14));
        Assert.Equal(DateOnly.MaxValue, GuideGuests.DeleteFrom(far, 14));
        Assert.False(GuideGuests.SecretsOpen(g with { Arrival = DateOnly.MinValue, Departure = DateOnly.MinValue }, new DateOnly(2027, 7, 1)));
        Assert.False(GuideGuests.Plausible(new DateOnly(9999, 1, 1), new DateOnly(2027, 7, 1)));
        Assert.False(GuideGuests.LooksLikeToken("../../etc"));
        Assert.True(GuideGuests.LooksLikeToken(GuideGuests.NewToken()));
        Assert.Equal(32, GuideGuests.NewToken().Length);
        Assert.Equal("03.07.2027", GuideGuests.Shown(g.Arrival, "hr"));
        Assert.Equal("3 Jul 2027", GuideGuests.Shown(g.Arrival, "en"));
    }

    [Fact]
    public async Task A_link_greets_the_guest_and_its_token_is_kept_only_as_a_hash()
    {
        var unit = await UnitAsync("Ruza", "Sun2027!", "Box 4711");
        await _f.OpAsync("entry.create", new JsonObject { ["section"] = "arrival", ["name"] = "Parken", ["text"] = "Parkplatz der Ruza im Hof.", ["units"] = new JsonArray(unit) });
        var (id, token, admin) = await LinkAsync(unit, "  Familie   Muster ", 10, 7);
        Assert.Contains("wa.me/?text=", admin);
        Assert.Contains("Hallo Familie Muster,", Decode(admin));                                  // the WhatsApp message greets the same way                                                       // WhatsApp with the message
        Assert.Contains("<svg", admin);                                                               // the QR code
        // the database holds the hash, never the token
        Assert.Equal(0, _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_guestguide_guest_keys WHERE hash = {0}", token).AsEnumerable().Single()));
        Assert.Equal("Familie Muster", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT first_name AS Value FROM p_guestguide_guests WHERE id = {0}", id).AsEnumerable().Single()));   // the name as typed, one line
        // later the link is not shown again
        Assert.DoesNotContain(token, await _f.Admin.GetStringAsync("/admin/p/guestguide/guests/" + id));
        Assert.DoesNotContain(token, await _f.Admin.GetStringAsync("/admin/p/guestguide/guests"));

        var guest = _f.App.Browser();
        var res = await guest.GetAsync("/guide/g/" + token);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("no-referrer", res.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("noindex", res.Headers.GetValues("X-Robots-Tag").Single());
        var page = Decode(await res.Content.ReadAsStringAsync());
        Assert.Contains("Willkommen, Familie Muster!", page);
        Assert.Contains("Noch 10 Tage bis zur Anreise", page);
        Assert.Contains("Parken hinter dem Haus.", page);                                              // step 1
        Assert.Contains("Parkplatz der Ruza im Hof.", page);                                           // … with the points of "Ankommen"
        Assert.Contains("Ankunftszeit mitteilen", page);                                               // step 2
        Assert.Contains("Café Mira", page);                                                            // step 4, the place — not secret
        Assert.DoesNotContain("Box 4711", page);                                                       // the code: not ten days early
        Assert.DoesNotContain("Sun2027!", page);
        Assert.Contains("Steht hier ab dem " + GuideGuests.Shown(GuideGuests.Today.AddDays(9), "de"), page);
        Assert.False(res.Headers.TryGetValues("Set-Cookie", out var c) && c.Any(x => x.StartsWith("guestguide.guest=")));   // no cookie outside the window
        // English through the language prefix, the same token
        Assert.Contains("Welcome, Familie Muster!", Decode(await guest.GetStringAsync("/en/guide/g/" + token)));
    }

    [Fact]
    public async Task The_secrets_open_the_day_before_arrival_and_the_cookie_opens_the_units_pages_too()
    {
        var unit = await UnitAsync("Maslina", "Olive2027!", "Code 2580");
        var (_, token, _) = await LinkAsync(unit, "Ben", 1, 5);
        var guest = _f.App.Browser();
        var res = await guest.GetAsync("/guide/g/" + token);
        var page = Decode(await res.Content.ReadAsStringAsync());
        Assert.Contains("Morgen geht es los!", page);
        Assert.Contains("Code 2580", page);
        Assert.Contains("Olive2027!", page);
        Assert.Contains(res.Headers.GetValues("Set-Cookie"), x => x.StartsWith("guestguide.guest=") && x.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        var slug = _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT slug AS Value FROM p_guestguide_units WHERE id = {0}", unit).AsEnumerable().Single());
        Assert.Contains("Olive2027!", Decode(await guest.GetStringAsync("/guide/" + slug)));     // the browser keeps the cookie
        Assert.DoesNotContain("Olive2027!", Decode(await _f.App.Browser().GetStringAsync("/guide/" + slug)));   // another visitor without it does not
    }

    [Fact]
    public async Task The_guest_tells_the_arrival_time_and_the_back_office_sees_it()
    {
        var unit = await UnitAsync("Lavanda", "", "");
        var (id, token, _) = await LinkAsync(unit, "Clara", 5, 3);
        var guest = _f.App.Browser();
        var form = await guest.GetStringAsync("/guide/g/" + token);
        var post = await guest.PostAsync("/guide/g/" + token, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(form)!, ["action"] = "arrival", ["time"] = "17:45"
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Contains("Sie kommen gegen 17:45 an", Decode(await guest.GetStringAsync(post.Headers.Location!.ToString())));
        Assert.Contains("17:45", await _f.Admin.GetStringAsync("/admin/p/guestguide/guests"));
        var bad = await guest.PostAsync("/guide/g/" + token, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(form)!, ["action"] = "arrival", ["time"] = "<script>"
        }));
        Assert.EndsWith("?t=bad", bad.Headers.Location!.ToString());
        Assert.Equal("17:45", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT arrival_time AS Value FROM p_guestguide_guests WHERE id = {0}", id).AsEnumerable().Single()));
        // without the antiforgery token the handler never runs
        var forged = await _f.App.Browser().PostAsync("/guide/g/" + token, new FormUrlEncodedContent(new Dictionary<string, string> { ["action"] = "arrival", ["time"] = "03:00" }));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
    }

    [Fact]
    public async Task A_name_with_markup_is_encoded_everywhere()
    {
        var unit = await UnitAsync("Zora", "", "");
        var (_, token, admin) = await LinkAsync(unit, "<img/src=x/onerror=alert(1)>", 3, 2);
        Assert.DoesNotContain("<img/src=x", admin);
        var page = await _f.App.Browser().GetStringAsync("/guide/g/" + token);
        Assert.DoesNotContain("<img/src=x", page);
        Assert.Contains("&lt;img/src=x/onerror=alert(1)&gt;", page);
        Assert.DoesNotContain("<img/src=x", await _f.Admin.GetStringAsync("/admin/p/guestguide/guests"));
    }

    [Fact]
    public async Task Revoked_renewed_and_ended_links_do_not_open_and_the_job_deletes_ended_ones()
    {
        var unit = await UnitAsync("Mir", "", "");
        var (id, token, _) = await LinkAsync(unit, "Dora", 2, 2);
        var guest = _f.App.Browser();
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/g/" + token)).StatusCode);

        await _f.PostAsync("/admin/p/guestguide/guests/" + id, new Dictionary<string, string> { ["action"] = "revoke" });
        var gone = await guest.GetAsync("/guide/g/" + token);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Contains("Dieser Link öffnet nicht", Decode(await gone.Content.ReadAsStringAsync()));

        var renew = await _f.PostAsync("/admin/p/guestguide/guests/" + id, new Dictionary<string, string> { ["action"] = "renew" });
        var fresh = Regex.Match(await renew.Content.ReadAsStringAsync(), @"/guide/g/([A-Za-z0-9_-]{20,64})").Groups[1].Value;
        Assert.NotEqual(token, fresh);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/g/" + token)).StatusCode);        // the old one ended for good
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/g/" + fresh)).StatusCode);

        // past its end (departure + 14 days): no longer opens, and the daily job deletes it with its tokens
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_guestguide_guests SET arrival = {0}, departure = {1} WHERE id = {2}", Day(-30), Day(-20), id));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/g/" + fresh)).StatusCode);
        using (var scope = _f.App.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<PluginJobService>().RunNowAsync("guestguide", "guest-links"));
        Assert.Equal(0, _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_guestguide_guests WHERE id = {0}", id).AsEnumerable().Single()));
        Assert.Equal(0, _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_guestguide_guest_keys WHERE guest_id = {0}", id).AsEnumerable().Single()));
    }

    [Fact]
    public async Task The_operations_are_personal_data_and_can_be_undone()
    {
        var unit = await UnitAsync("Kala", "", "");
        var slug = _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT slug AS Value FROM p_guestguide_units WHERE id = {0}", unit).AsEnumerable().Single());
        var created = await _f.OpAsync("guest.create", new JsonObject { ["name"] = "Familie Eva Muster", ["unit"] = slug, ["arrival"] = Day(4), ["departure"] = Day(9), ["locale"] = "en" });
        Assert.Equal("applied", created["status"]!.GetValue<string>());
        var url = created["data"]!["url"]!.GetValue<string>();
        Assert.Contains("/en/guide/g/", url);
        var id = created["data"]!["id"]!.GetValue<long>();
        var read = await _f.OpAsync("guest.read", new JsonObject { ["id"] = id });
        Assert.Null(read["data"]!["url"]);                                                             // never readable again
        Assert.Equal("coming", read["data"]!["state"]!.GetValue<string>());
        Assert.Equal("Familie Eva Muster", read["data"]!["name"]!.GetValue<string>());
        Assert.Equal("Familie Eva Muster", read["data"]!["first_name"]!.GetValue<string>());   // the shipped field stays
        await _f.OpAsync("guest.update", new JsonObject { ["id"] = id, ["first_name"] = "Eva" });                       // the shipped argument still works
        Assert.Equal("Eva", (await _f.OpAsync("guest.read", new JsonObject { ["id"] = id }))["data"]!["name"]!.GetValue<string>());

        var revoke = await _f.OpAsync("guest.revoke", new JsonObject { ["id"] = id });
        Assert.Equal("revoked", (await _f.OpAsync("guest.read", new JsonObject { ["id"] = id }))["data"]!["state"]!.GetValue<string>());
        await _f.UndoAsync(revoke);
        Assert.Equal("coming", (await _f.OpAsync("guest.read", new JsonObject { ["id"] = id }))["data"]!["state"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await _f.App.Browser().GetAsync(url.StartsWith("http") ? new Uri(url).PathAndQuery : url)).StatusCode);   // the same link opens again

        await _f.UndoAsync(created);
        Assert.Equal("failed", (await _f.OpAsync("guest.read", new JsonObject { ["id"] = id }))["status"]!.GetValue<string>());

        using var scope = _f.App.Services.CreateScope();
        var ops = scope.ServiceProvider.GetRequiredService<PluginContributions>().Catalog();
        foreach (var name in new[] { "guestguide.guest.list", "guestguide.guest.read", "guestguide.guest.create", "guestguide.guest.update", "guestguide.guest.revoke" })
            Assert.True(ops.Single(o => o.Name == name).PersonalData, name);
    }

    [Fact]
    public async Task A_direct_booking_gets_its_guide_and_the_check_in_step_leads_to_the_booking_plugin()
    {
        await _f.InstallAsync();
        _f.Db(db =>
        {
            db.Database.ExecuteSqlRaw("INSERT INTO p_booking_properties (name, slug, address, check_in, check_out, sort) VALUES ('Villa Sogi', 'villa-sogi', 'Ulica 1, Sveti Filip i Jakov', '15:00', '10:00', 0)");
            var house = db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_booking_properties WHERE slug = 'villa-sogi'").AsEnumerable().First();
            db.Database.ExecuteSqlRaw("INSERT INTO p_booking_units (property_id, name, slug, active, wifi, access_info) VALUES ({0}, 'Sogi Galeb', 'galeb', 1, 'Sogi / Galeb2027', 'Box 9911')", house);
            return 0;
        });
        await _f.OpAsync("unit.import", new JsonObject { ["only"] = new JsonArray("booking:galeb") });
        var bookingUnit = Regex.Match(await _f.Admin.GetStringAsync("/admin/p/booking/units"), "/admin/p/booking/units/(\\d+)\">Sogi Galeb").Groups[1].Value;
        var made = await BookingApp.PostAsync(_f.Admin, "/admin/p/booking/bookings/new", new()
        {
            ["unit"] = bookingUnit, ["arrival"] = Day(6), ["departure"] = Day(10), ["adults"] = "2", ["children"] = "0", ["name"] = "Ivana Gost", ["email"] = "ivana@example.org"
        });
        var bookingId = long.Parse(Regex.Match(made.Headers.Location!.OriginalString, "(\\d+)$").Value);
        var key = "mailed-" + Guid.NewGuid().ToString("N");
        _f.Db(db => db.Database.ExecuteSqlRaw("INSERT INTO p_booking_keys (booking_id, hash, created) VALUES ({0}, {1}, '2026-01-01 00:00:00')", bookingId, Sha(key)));

        var guest = _f.App.Browser();
        var bookingPage = Decode(await guest.GetStringAsync("/buchung/gast/" + key));
        Assert.Contains("Gästemappe öffnen", bookingPage);
        var open = await guest.GetAsync("/buchung/gast/" + key + "/mappe");
        Assert.Equal(HttpStatusCode.Redirect, open.StatusCode);
        var link = open.Headers.Location!.OriginalString;
        Assert.Matches("^/guide/g/[A-Za-z0-9_-]{32}$", link);
        var page = Decode(await guest.GetStringAsync(link));
        Assert.Contains("Willkommen, Ivana!", page);                                                  // the first name only
        Assert.DoesNotContain("Gost", page);
        Assert.Contains("Jetzt online einchecken", page);
        Assert.Equal("Ivana", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT first_name AS Value FROM p_guestguide_guests WHERE ref = {0}", "booking:" + bookingId).AsEnumerable().Single()));

        // the check-in step: a fresh key of the booking, marked as the guide's — the check-in form behind it offers no remembered data
        var checkin = await guest.GetAsync(link + "/checkin");
        Assert.Equal(HttpStatusCode.Redirect, checkin.StatusCode);
        var checkinPath = checkin.Headers.Location!.OriginalString;
        Assert.Matches("^/buchung/gast/[A-Za-z0-9_-]+/checkin$", checkinPath);
        Assert.Equal("guide", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT via AS Value FROM p_booking_keys WHERE hash = {0}",
            Sha(checkinPath["/buchung/gast/".Length..^"/checkin".Length])).AsEnumerable().Single()));
        Assert.DoesNotContain("name=\"remember\"", await guest.GetStringAsync(checkinPath));
        Assert.Contains("name=\"remember\"", await guest.GetStringAsync("/buchung/gast/" + key + "/checkin"));   // the mailed link still does
        // the guide's key opens the check-in form ONLY: no booking page, no PDF, no new guide link through it
        var guideKey = checkinPath["/buchung/gast/".Length..^"/checkin".Length];
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/buchung/gast/" + guideKey)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/buchung/gast/" + guideKey + "/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/buchung/gast/" + guideKey + "/mappe")).StatusCode);
        // a second click replaces it (one such key per booking)
        await guest.GetAsync(link + "/checkin");
        Assert.Equal(1, _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_booking_keys WHERE booking_id = {0} AND via = 'guide'", bookingId).AsEnumerable().Single()));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(checkinPath)).StatusCode);

        // the host renames the link in the back office ("Familie Gost"); a second ask for the same stay keeps ONE row (a fresh token, same guest) AND the host's name
        var linkId = _f.Db(db => db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_guestguide_guests WHERE ref = {0}", "booking:" + bookingId).AsEnumerable().Single());
        await _f.PostAsync("/admin/p/guestguide/guests/" + linkId, new Dictionary<string, string> { ["action"] = "save", ["first_name"] = "Familie Gost", ["locale"] = "de" });
        await guest.GetAsync("/buchung/gast/" + key + "/mappe");
        Assert.Equal(1, _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_guestguide_guests WHERE ref = {0}", "booking:" + bookingId).AsEnumerable().Single()));
        Assert.Equal("Familie Gost", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT first_name AS Value FROM p_guestguide_guests WHERE ref = {0}", "booking:" + bookingId).AsEnumerable().Single()));
        // … and stays through every later ask too (the flag must survive the ask that kept the name)
        await guest.GetAsync("/buchung/gast/" + key + "/mappe");
        await guest.GetAsync("/buchung/gast/" + key + "/mappe");
        Assert.Equal("Familie Gost", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT first_name AS Value FROM p_guestguide_guests WHERE ref = {0}", "booking:" + bookingId).AsEnumerable().Single()));

        // moved by the host: the link follows the stay's new dates
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_booking_bookings SET arrival = {0}, departure = {1} WHERE id = {2}", Day(7), Day(12), bookingId));
        Assert.Contains(GuideGuests.Shown(GuideGuests.Today.AddDays(12), "de"), Decode(await guest.GetStringAsync(link)));
        // cancelled: the link stops opening at once (the code must not reach a guest who no longer comes), and the guest page offers no guide
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_booking_bookings SET status = 'cancelled' WHERE id = {0}", bookingId));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(link)).StatusCode);
        Assert.DoesNotContain("Gästemappe öffnen", Decode(await guest.GetStringAsync("/buchung/gast/" + key)));
    }

    // ---- 0.7 ------------------------------------------------------------------------------------------------------------

    private void SetSetting(string key, string? value) => _f.Db(db =>
    {
        var row = db.Plugins.Single(p => p.Key == "guestguide");
        var config = string.IsNullOrWhiteSpace(row.ConfigJson) ? new JsonObject() : JsonNode.Parse(row.ConfigJson) as JsonObject ?? new JsonObject();
        if (value is null) config.Remove(key); else config[key] = value;
        row.ConfigJson = config.ToJsonString();
        return db.SaveChanges();
    });

    private void SetSite(string key, string? value) => _f.Db(db =>
    {
        var row = db.SiteSettings.SingleOrDefault(s => s.Key == key);
        if (value is null) { if (row is not null) db.SiteSettings.Remove(row); }
        else if (row is null) db.SiteSettings.Add(new Models.SiteSetting { Key = key, Value = value });
        else row.Value = value;
        return db.SaveChanges();
    });

    [Fact]
    public void The_notify_setting_takes_only_addresses()
    {
        Assert.Equal(new[] { "andrea@example.org", "neno@example.org" }, GuideNotify.Addresses(" andrea@example.org; neno@example.org,andrea@example.org  nonsense @x "));
        Assert.Empty(GuideNotify.Addresses(""));
        Assert.Empty(GuideNotify.Addresses(null));
    }

    [Fact]
    public async Task Telling_the_arrival_time_mails_the_host_once_per_change()
    {
        var unit = await UnitAsync("Nada", "", "");
        var (_, token, _) = await LinkAsync(unit, "Familie Ovcarik", 4, 4);
        using var smtp = new MatPlatformSiteTests.FakeSmtp();
        SetSite(Services.SettingKeys.SmtpHost, "127.0.0.1");
        SetSite(Services.SettingKeys.SmtpPort, smtp.Port.ToString(CultureInfo.InvariantCulture));
        SetSite(Services.SettingKeys.SmtpFromEmail, "mappe@example.org");
        try
        {
            var guest = _f.App.Browser();
            async Task Tell(string time)
            {
                var form = await guest.GetStringAsync("/guide/g/" + token);
                var post = await guest.PostAsync("/guide/g/" + token, new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = AppFactory.Token(form)!, ["action"] = "arrival", ["time"] = time
                }));
                Assert.EndsWith("?t=ok", post.Headers.Location!.ToString());
            }
            // no address set: the guest's answer is taken, no mail
            await Tell("11:00");
            Assert.Empty(smtp.Messages);

            SetSetting(GuideNotify.NotifyKey, "andrea@example.org");
            await Tell("11:15");
            var mail = Assert.Single(smtp.Messages);
            Assert.Equal(new[] { "andrea@example.org" }, mail.Recipients.Select(r => r.Trim('<', '>')));
            var text = mail.Data.Replace("=\r\n", "");
            Assert.Contains("Familie Ovcarik", text);
            Assert.Contains("11:15", text);
            Assert.Contains("Vorher: 11:00", text);
            Assert.Contains("/admin/p/guestguide/guests/", text);

            await Tell("11:15");                                                                     // the same time again: nothing new to tell
            Assert.Single(smtp.Messages);
        }
        finally
        {
            SetSetting(GuideNotify.NotifyKey, null);
            SetSite(Services.SettingKeys.SmtpHost, null);
            SetSite(Services.SettingKeys.SmtpPort, null);
            SetSite(Services.SettingKeys.SmtpFromEmail, null);
        }
    }

    [Fact]
    public async Task The_door_code_stands_on_site_next_to_the_wifi_once()
    {
        var unit = await UnitAsync("Mir", "Wind2027!", "Türcode 4466");
        var (_, token, _) = await LinkAsync(unit, "Anna", 1, 4);
        var page = Decode(await _f.App.Browser().GetStringAsync("/guide/g/" + token));
        Assert.Single(Regex.Matches(page, "Türcode 4466"));                                         // shown once …
        var onSite = page.IndexOf("Vor Ort", StringComparison.Ordinal);
        Assert.True(onSite > 0 && page.IndexOf("Türcode 4466", StringComparison.Ordinal) > onSite);  // … under "on site"
        Assert.True(page.IndexOf("Türcode 4466", StringComparison.Ordinal) > page.IndexOf("Wind2027!", StringComparison.Ordinal));   // after the Wi-Fi
        Assert.Contains("Café Mira", page);                                                          // the key handover keeps its place and time
    }

    [Fact]
    public async Task A_guest_with_a_link_is_not_offered_another_unit()
    {
        var mine = await UnitAsync("Ljubav", "", "");
        await UnitAsync("Sreca", "", "");
        var slug = _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT slug AS Value FROM p_guestguide_units WHERE id = {0}", mine).AsEnumerable().Single());
        var (_, token, _) = await LinkAsync(mine, "Ben", 20, 4);                                     // long before the window: no secrets, still their unit
        var guest = _f.App.Browser();
        var res = await guest.GetAsync("/guide/g/" + token);
        Assert.Contains(res.Headers.GetValues("Set-Cookie"), c => c.StartsWith("guestguide.mine=" + slug, StringComparison.Ordinal));
        Assert.DoesNotContain("Andere Unterkunft wählen", Decode(await guest.GetStringAsync("/guide/" + slug)));
        Assert.Contains("Andere Unterkunft wählen", Decode(await _f.App.Browser().GetStringAsync("/guide/" + slug)));   // a visitor without a link may choose
        var home = await guest.GetAsync("/guide");                                                   // /guide leads the guest to their unit
        Assert.Equal("/guide/" + slug, home.Headers.Location?.ToString());
    }

    // ---- 0.8: a door code and Wi-Fi of the guest's own ----------------------------------------------------------------

    [Fact]
    public void A_guests_own_secrets_stand_in_for_the_units_field_by_field()
    {
        var unit = new Unit(7, "mir", "Mir", "", "", "Netz-Mir", "Haus2027", "Code 1111", "", "", "", "", "key", "", true, "", 0, true);
        var g = new GuestLink(1, "Anna", 7, new DateOnly(2027, 7, 3), new DateOnly(2027, 7, 10), "de", "", "", "", false, null, false);
        Assert.Same(unit, GuideGuests.ForGuest(unit, g));                                            // nothing of their own: the unit as it is
        Assert.Same(unit, GuideGuests.ForGuest(unit, null));
        var own = GuideGuests.ForGuest(unit, g with { Access = "Code 4711" });
        Assert.Equal(("Code 4711", "Netz-Mir", "Haus2027"), (own.Access, own.WifiName, own.WifiPass));   // only the filled-in field changes
        var wifi = GuideGuests.ForGuest(unit, g with { WifiPass = "Gast-Anna" });
        Assert.Equal(("Code 1111", "Gast-Anna"), (wifi.Access, wifi.WifiPass));
        Assert.Same(unit, GuideGuests.ForGuest(unit, g with { UnitId = 8, Access = "Code 4711" }));   // another unit's guest changes nothing here
    }

    [Fact]
    public async Task A_links_own_door_code_shows_in_place_of_the_units_and_only_in_the_window()
    {
        var unit = await UnitAsync("Nada", "Haus2027!", "Türcode 1111");
        var slug = _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT slug AS Value FROM p_guestguide_units WHERE id = {0}", unit).AsEnumerable().Single());

        // the window is open (arrival tomorrow): the guest's own code and password, not the unit's — on the link's page and on the unit's pages
        var (id, token, _) = await LinkAsync(unit, "Familie Horvat", 1, 4);
        var saved = await _f.PostAsync("/admin/p/guestguide/guests/" + id, new Dictionary<string, string>
        {
            ["action"] = "save", ["first_name"] = "Familie Horvat", ["locale"] = "de", ["access"] = "Türcode 4711", ["wifi_name"] = "", ["wifi_pass"] = "Horvat-WLAN"
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var guest = _f.App.Browser();
        var page = Decode(await guest.GetStringAsync("/guide/g/" + token));
        Assert.Contains("Türcode 4711", page);
        Assert.Contains("Horvat-WLAN", page);
        Assert.Contains("Netz-Nada", page);                                                          // the empty Wi-Fi name keeps the unit's
        Assert.DoesNotContain("Türcode 1111", page);
        Assert.DoesNotContain("Haus2027!", page);
        // the cookie carries it to the unit's pages: the Wi-Fi on the unit's page, the way in under "Ankommen"
        var unitPage = Decode(await guest.GetStringAsync("/guide/" + slug));
        Assert.Contains("Horvat-WLAN", unitPage);
        Assert.DoesNotContain("Haus2027!", unitPage);
        var arrival = Decode(await guest.GetStringAsync("/guide/" + slug + "/arrival"));
        Assert.Contains("Türcode 4711", arrival);
        Assert.DoesNotContain("Türcode 1111", arrival);
        foreach (var path in new[] { "/guide/" + slug, "/guide/" + slug + "/arrival" })          // nobody else ever sees the guest's own
        {
            var other = Decode(await _f.App.Browser().GetStringAsync(path));
            Assert.DoesNotContain("Türcode 4711", other);
            Assert.DoesNotContain("Horvat-WLAN", other);
        }

        // the list says the link has its own access — never the code itself
        var list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/guests"));
        Assert.True(list.Contains("Eigener Zugang") || list.Contains("Own access"), "no hint in the list");
        Assert.DoesNotContain("Türcode 4711", list);

        // long before the window: nothing of it, even on a unit whose secrets are open to everybody
        await _f.PostAsync("/admin/p/guestguide/units/" + unit, new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = "Nada", ["check_in"] = "15:00", ["check_out"] = "10:00", ["wifi_name"] = "Netz-Nada", ["wifi_pass"] = "Haus2027!",
            ["access"] = "Türcode 1111", ["secret_mode"] = "open", ["wifi_qr"] = "true", ["active"] = "true", ["slug"] = slug
        });
        var (later, laterToken, _) = await LinkAsync(unit, "Ben", 20, 4);
        await _f.OpAsync("guest.update", new JsonObject { ["id"] = later, ["access"] = "Türcode 9090" });
        var early = Decode(await _f.App.Browser().GetStringAsync("/guide/g/" + laterToken));
        Assert.DoesNotContain("Türcode 9090", early);
        Assert.DoesNotContain("Türcode 1111", early);                                                 // the page is locked as a whole until the window
    }

    [Fact]
    public async Task The_operations_carry_the_own_access_and_undo_it()
    {
        var unit = await UnitAsync("Ruza", "", "Code 1111");
        var created = await _f.OpAsync("guest.create", new JsonObject
        {
            ["name"] = "Familie Kovac", ["unit"] = unit.ToString(CultureInfo.InvariantCulture), ["arrival"] = Day(3), ["departure"] = Day(6), ["access"] = "Code 5555", ["wifi_pass"] = "Kovac!"
        });
        Assert.Equal("applied", created["status"]!.GetValue<string>());
        var id = created["data"]!["id"]!.GetValue<long>();
        Assert.Equal("Code 5555", created["data"]!["access"]!.GetValue<string>());
        var change = await _f.OpAsync("guest.update", new JsonObject { ["id"] = id, ["access"] = "" });   // "" = the unit's again
        var read = await _f.OpAsync("guest.read", new JsonObject { ["id"] = id });
        Assert.Equal("", read["data"]!["access"]!.GetValue<string>());
        Assert.Equal("Kovac!", read["data"]!["wifi_pass"]!.GetValue<string>());                       // not named, not changed
        await _f.UndoAsync(change);
        Assert.Equal("Code 5555", (await _f.OpAsync("guest.read", new JsonObject { ["id"] = id }))["data"]!["access"]!.GetValue<string>());
    }
}

/// <summary>Wrong links count like wrong card keys: after ten in an hour nothing from that address opens, not even a right link (own app — the counter is the plugin's).</summary>
public class GuestGuideLinkLimitTests
{
    [Fact]
    public async Task Ten_wrong_tokens_block_the_address()
    {
        using var f = new GuestGuideApp();
        await f.InstallAsync();
        var res = await f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string> { ["action"] = "save", ["lang"] = "de", ["name"] = "Solo", ["active"] = "true" });
        var unit = Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value;
        var made = await f.PostAsync("/admin/p/guestguide/guests/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["first_name"] = "Fritz", ["unit_id"] = unit, ["arrival"] = GuideGuests.DayText(GuideGuests.Today.AddDays(3)),
            ["departure"] = GuideGuests.DayText(GuideGuests.Today.AddDays(5)), ["locale"] = "de"
        });
        var token = Regex.Match(await made.Content.ReadAsStringAsync(), @"/guide/g/([A-Za-z0-9_-]{20,64})").Groups[1].Value;
        var guest = f.App.Browser();
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/g/" + token)).StatusCode);
        for (var i = 0; i < GuideAccess.MaxWrongPerHour; i++)
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/g/" + GuideGuests.NewToken())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/g/" + token)).StatusCode);
    }
}
