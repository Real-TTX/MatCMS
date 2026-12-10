using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Plugin.GuestGuide;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Guest Guide 0.5 (docs/guestguide-plugin.md §19): every silent default is an explicit choice — WhatsApp (the phone's number, its own, none), the
/// emergency button, the route (from the address on a chosen map service, a link of its own, none), the house's or the unit's times, the quick bar, the
/// onboarding steps' order, the guide's languages — and rows written before keep EXACTLY what they showed: the migration writes the old meaning down.
/// </summary>
public class GuestGuideChoicesTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideChoicesTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); GuideAccess.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string Day(int offset) => GuideGuests.DayText(GuideGuests.Today.AddDays(offset));

    private static Section Help(string json) =>
        new(1, SectionKind.Help, "help", "", "", "", "", (JsonObject)JsonNode.Parse(json)!, Array.Empty<long>(), 0, true);

    private async Task<long> NewUnitAsync(string name, Dictionary<string, string>? more = null)
    {
        await _f.InstallAsync();
        var fields = new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = name, ["check_in"] = "15:00", ["check_out"] = "10:00", ["wifi_name"] = "Netz-" + name,
            ["secret_mode"] = "key", ["wifi_qr"] = "true", ["active"] = "true"
        };
        foreach (var (k, v) in more ?? new()) fields[k] = v;
        var res = await _f.PostAsync("/admin/p/guestguide/units/0", fields);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return long.Parse(Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
    }

    private string Slug(long unit) => _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT slug AS Value FROM p_guestguide_units WHERE id = {0}", unit).AsEnumerable().Single());

    private async Task<long> SectionIdAsync(string slug) =>
        (await _f.OpAsync("section.list", new JsonObject()))["data"]!.AsArray().First(s => s!["slug"]!.GetValue<string>() == slug)!["id"]!.GetValue<long>();

    private async Task<JsonObject> SectionDataAsync(string slug) =>
        (JsonObject)(await _f.OpAsync("section.read", new JsonObject { ["slug"] = slug }))["data"]!["data"]!;

    private void SetSetting(string key, string? value) => _f.Db(db =>
    {
        var row = db.Plugins.Single(p => p.Key == "guestguide");
        var config = string.IsNullOrWhiteSpace(row.ConfigJson) ? new JsonObject() : JsonNode.Parse(row.ConfigJson) as JsonObject ?? new JsonObject();
        if (value is null) config.Remove(key); else config[key] = value;
        row.ConfigJson = config.ToJsonString();
        return db.SaveChanges();
    });

    private async Task ReloadAsync()
    {
        using var scope = _f.App.Services.CreateScope();
        var id = scope.ServiceProvider.GetRequiredService<MatCMS.Data.AppDbContext>().Plugins.Single(p => p.Key == "guestguide").Id;
        await scope.ServiceProvider.GetRequiredService<PluginRunner>().ReloadAsync(id);
    }

    // ---- the rules, pure ----------------------------------------------------------------------------------------------

    [Fact]
    public void Rows_from_before_read_as_what_they_showed()
    {
        // WhatsApp: an empty field meant "the phone's number"
        var old = Help("""{"host_phone":"+385 99 441 3180","host_whatsapp":"","emergency":""}""");
        Assert.Equal(GuideChoices.WaPhone, GuideChoices.WhatsappMode(old));
        Assert.Equal("+385 99 441 3180", GuideChoices.HostWhatsapp(old));
        Assert.Equal("112", GuideChoices.Emergency(old));                                     // the button was always there, 112 without a number
        Assert.Equal(GuideChoices.WaOwn, GuideChoices.WhatsappMode(Help("""{"host_phone":"+49 1","host_whatsapp":"+49 2"}""")));
        // chosen: no WhatsApp at all, no emergency button
        var none = Help("""{"host_phone":"+385 99 441 3180","host_whatsapp_mode":"none","emergency_mode":"none","emergency":"112"}""");
        Assert.Equal("", GuideChoices.HostWhatsapp(none));
        Assert.Equal("", GuideChoices.Emergency(none));
        // the route: an https link of its own, else (also an http link, which was never used) from the address
        Assert.Equal(GuideChoices.MapOwn, GuideChoices.MapMode("", "https://maps.app.goo.gl/abc"));
        Assert.Equal(GuideChoices.MapAddress, GuideChoices.MapMode("", "http://maps.example.com"));
        Assert.Equal(GuideChoices.MapAddress, GuideChoices.MapMode("", ""));
        Assert.Equal(GuideChoices.MapNone, GuideChoices.MapMode("none", "https://maps.app.goo.gl/abc"));
        // times: a unit with times kept its own, one without showed none (the house had none then)
        var u = new Unit(1, "a", "A", "", "", "", "", "", "15:00", "10:00", "", "", "key", "k", true, "", 0, true);
        Assert.Equal(GuideChoices.TimesOwn, GuideChoices.TimesMode(u));
        Assert.Equal(GuideChoices.TimesHouse, GuideChoices.TimesMode(u with { CheckIn = "", CheckOut = "" }));
        Assert.Equal(GuideChoices.TimesNone, GuideChoices.TimesMode(u with { TimesMode = "none" }));
    }

    [Fact]
    public void Steps_languages_and_map_services_are_plain_lists()
    {
        Assert.Equal(GuideChoices.Steps, GuideChoices.ReadSteps("").Select(s => s.Step));
        Assert.All(GuideChoices.ReadSteps(""), s => Assert.True(s.On));
        var steps = GuideChoices.ReadSteps("keys,-travel,unknown,keys");
        Assert.Equal("keys", steps[0].Step);
        Assert.False(steps.Single(s => s.Step == "travel").On);
        Assert.Equal(6, steps.Count);                                                          // the unknown and the double are dropped, the missing ones added
        Assert.Equal(GuideChoices.WriteSteps(steps), GuideChoices.WriteSteps(GuideChoices.ReadSteps(GuideChoices.WriteSteps(steps))));

        var site = new[] { "de", "en", "hr" };
        Assert.Equal(site, GuideChoices.Offered(site, "de", ""));                              // never chosen = every language of the site
        Assert.Equal(new[] { "de", "en" }, GuideChoices.Offered(site, "de", "en"));            // the default language always
        Assert.Equal(new[] { "de", "hr" }, GuideChoices.Offered(site, "de", "hr,xx"));        // a language the site does not have is ignored

        Assert.StartsWith("https://www.google.com/maps/search/?api=1&query=", GuideChoices.RouteFor("", "Ulica 1"));
        Assert.StartsWith("https://maps.apple.com/?q=", GuideChoices.RouteFor("apple", "Ulica 1"));
        Assert.StartsWith("https://www.openstreetmap.org/search?query=", GuideChoices.RouteFor("osm", "Ulica 1"));
        Assert.Equal("", GuideChoices.RouteFor("google", " "));
    }

    // ---- the migration ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_migration_writes_down_what_the_old_rows_showed_and_the_guest_sees_the_same()
    {
        var unit = await NewUnitAsync("Alt");
        var food = await SectionIdAsync("food");
        var entry = (await _f.OpAsync("entry.create", new JsonObject
        {
            ["section"] = "food", ["name"] = "Konoba Alt", ["address"] = "Obala 1", ["map_url"] = "https://maps.app.goo.gl/konoba"
        }))["data"]!["id"]!.GetValue<long>();
        // as a 0.4 site stored them: no choices at all, an empty WhatsApp field and an empty emergency number
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_guestguide_sections SET data = {0} WHERE slug = 'help'",
            """{"host_name":"Andrea","host_phone":"+385 99 441 3180","host_whatsapp":"","emergency":""}"""));
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_guestguide_sections SET data = {0} WHERE slug = 'arrival'", """{"address":"Ulica 1, Sveti Filip i Jakov","map_url":""}"""));
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_guestguide_units SET times_mode = NULL WHERE id = {0}", unit));
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_guestguide_entries SET map_mode = NULL WHERE id = {0}", entry));

        // before the migration the readers already show the old meaning
        var guest = _f.App.Browser();
        var help = Decode(await guest.GetStringAsync("/guide/info/help"));
        Assert.Contains("https://wa.me/385994413180", help);
        Assert.Contains("tel:112", help);

        await ReloadAsync();                                                                    // OnLoad = the migration
        var data = await SectionDataAsync("help");
        Assert.Equal("phone", data["host_whatsapp_mode"]!.GetValue<string>());
        Assert.Equal("on", data["emergency_mode"]!.GetValue<string>());
        Assert.Equal("112", data["emergency"]!.GetValue<string>());
        Assert.Equal("address", (await SectionDataAsync("arrival"))["map_mode"]!.GetValue<string>());
        Assert.Equal("own", (await _f.OpAsync("unit.read", new JsonObject { ["id"] = unit }))["data"]!["times_mode"]!.GetValue<string>());
        Assert.Equal("own", (await _f.OpAsync("entry.read", new JsonObject { ["id"] = entry }))["data"]!["map_mode"]!.GetValue<string>());

        // and the guest sees exactly the same
        var after = Decode(await guest.GetStringAsync("/guide/info/help"));
        Assert.Contains("https://wa.me/385994413180", after);
        Assert.Contains("tel:112", after);
        var arrival = Decode(await guest.GetStringAsync("/guide/info/arrival"));
        Assert.Contains("google.com/maps/search", arrival);
        Assert.Contains("15:00", Decode(await guest.GetStringAsync("/guide/" + Slug(unit))));
        Assert.Contains("https://maps.app.goo.gl/konoba", Decode(await guest.GetStringAsync("/guide/info/food")));

        // a second run changes nothing
        var before = _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT data AS Value FROM p_guestguide_sections WHERE slug = 'help'").AsEnumerable().Single());
        await ReloadAsync();
        Assert.Equal(before, _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT data AS Value FROM p_guestguide_sections WHERE slug = 'help'").AsEnumerable().Single()));
        _ = food;
    }

    // ---- the choices, as a guest sees them ------------------------------------------------------------------------------

    [Fact]
    public async Task Without_WhatsApp_and_without_an_emergency_button_neither_shows()
    {
        await _f.InstallAsync();
        var id = await SectionIdAsync("help");
        var ok = await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["host_phone"] = "+385 99 441 3180", ["host_whatsapp_mode"] = "none", ["emergency_mode"] = "none" });
        Assert.Equal("applied", ok["status"]!.GetValue<string>());
        var guest = _f.App.Browser();
        var page = Decode(await guest.GetStringAsync("/guide/info/help"));
        Assert.Contains("tel:+385994413180", page);
        Assert.DoesNotContain("wa.me", page);
        Assert.DoesNotContain("tel:112", page);

        // "a number of its own" needs one; with one, the button opens THAT number
        var bad = await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["host_whatsapp_mode"] = "own", ["host_whatsapp"] = "" });
        Assert.NotEqual("applied", bad["status"]!.GetValue<string>());
        await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["host_whatsapp_mode"] = "own", ["host_whatsapp"] = "+49 170 1234567", ["emergency_mode"] = "on", ["emergency"] = "112" });
        page = Decode(await guest.GetStringAsync("/guide/info/help"));
        Assert.Contains("https://wa.me/491701234567", page);
        Assert.DoesNotContain("https://wa.me/385994413180", page);
        Assert.Contains("tel:112", page);
        // an emergency button without a number, and a choice that does not exist, are refused
        Assert.NotEqual("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["emergency"] = "" }))["status"]!.GetValue<string>());
        Assert.NotEqual("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["host_whatsapp_mode"] = "telegram" }))["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_route_follows_its_choice_and_the_map_service()
    {
        await _f.InstallAsync();
        var id = await SectionIdAsync("arrival");
        await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["address"] = "Ulica 1, Sveti Filip i Jakov", ["map_mode"] = "address" });
        var guest = _f.App.Browser();
        Assert.Contains("google.com/maps/search", Decode(await guest.GetStringAsync("/guide/info/arrival")));
        SetSetting("mapProvider", "osm");
        try
        {
            var page = Decode(await guest.GetStringAsync("/guide/info/arrival"));
            Assert.Contains("openstreetmap.org/search?query=", page);
            Assert.DoesNotContain("google.com/maps", page);
        }
        finally { SetSetting("mapProvider", null); }
        await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["map_mode"] = "none" });
        var none = Decode(await guest.GetStringAsync("/guide/info/arrival"));
        Assert.Contains("Ulica 1", none);                                                     // the address stays, with its copy button
        Assert.DoesNotContain("google.com/maps", none);
        Assert.NotEqual("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = id, ["map_mode"] = "own", ["map_url"] = "" }))["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_unit_shows_the_houses_times_its_own_or_none()
    {
        var unit = await NewUnitAsync("Zeiten");
        var slug = Slug(unit);
        var guest = _f.App.Browser();
        Assert.Contains("15:00", Decode(await guest.GetStringAsync("/guide/" + slug)));

        SetSetting("checkIn", "16:30");
        SetSetting("checkOut", "09:30");
        try
        {
            await _f.OpAsync("unit.update", new JsonObject { ["id"] = unit, ["times_mode"] = "house" });
            var page = Decode(await guest.GetStringAsync("/guide/" + slug));
            Assert.Contains("16:30", page);
            Assert.Contains("09:30", page);
            Assert.DoesNotContain(">15:00<", page);
            await _f.OpAsync("unit.update", new JsonObject { ["id"] = unit, ["times_mode"] = "none" });
            page = Decode(await guest.GetStringAsync("/guide/" + slug));
            Assert.DoesNotContain("16:30", page);
            Assert.DoesNotContain("class=\"gg-quick gg-times\"", page);
        }
        finally { SetSetting("checkIn", null); SetSetting("checkOut", null); }

        // "own times" with none filled in is refused (that is "none")
        var bad = await _f.OpAsync("unit.update", new JsonObject { ["id"] = unit, ["times_mode"] = "own", ["check_in"] = "", ["check_out"] = "" });
        Assert.NotEqual("applied", bad["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_quick_bar_shows_only_what_is_switched_on()
    {
        var unit = await NewUnitAsync("Leiste");
        var guest = _f.App.Browser();
        Assert.Contains("class=\"gg-quick gg-times\"", Decode(await guest.GetStringAsync("/guide/" + Slug(unit))));
        SetSetting("quickbar", "wifi");
        try
        {
            var page = Decode(await guest.GetStringAsync("/guide/" + Slug(unit)));
            Assert.DoesNotContain("class=\"gg-quick gg-times\"", page);
            Assert.Contains("Netz-Leiste", page);
        }
        finally { SetSetting("quickbar", null); }
    }

    [Fact]
    public async Task The_onboarding_steps_follow_the_order_and_the_switches_of_the_back_office()
    {
        var unit = await NewUnitAsync("Schritte", new() { ["ob_travel"] = "Parken hinter dem Haus.", ["ob_keys"] = "Schlüssel im Café Mira." });
        var res = await _f.PostAsync("/admin/p/guestguide/guests/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["first_name"] = "Anna", ["unit_id"] = unit.ToString(CultureInfo.InvariantCulture), ["arrival"] = Day(5), ["departure"] = Day(9), ["locale"] = "de"
        });
        var token = Regex.Match(await res.Content.ReadAsStringAsync(), @"/guide/g/([A-Za-z0-9_-]{20,64})").Groups[1].Value;
        var guest = _f.App.Browser();
        var page = Decode(await guest.GetStringAsync("/guide/g/" + token));
        Assert.True(page.IndexOf("Parken hinter dem Haus", StringComparison.Ordinal) < page.IndexOf("Café Mira", StringComparison.Ordinal));

        // keys first, the way here off
        await _f.PostAsync("/admin/p/guestguide/onboarding", new Dictionary<string, string> { ["action"] = "toggle", ["id"] = "travel" });
        foreach (var _ in Enumerable.Range(0, 3)) await _f.PostAsync("/admin/p/guestguide/onboarding", new Dictionary<string, string> { ["action"] = "up", ["id"] = "keys" });
        try
        {
            page = Decode(await guest.GetStringAsync("/guide/g/" + token));
            Assert.DoesNotContain("Parken hinter dem Haus", page);
            Assert.True(page.IndexOf("Café Mira", StringComparison.Ordinal) < page.IndexOf("name=\"time\"", StringComparison.Ordinal));   // before the arrival time's form
            var admin = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/onboarding"));
            Assert.True(admin.IndexOf("value=\"keys\"", StringComparison.Ordinal) < admin.IndexOf("value=\"time\"", StringComparison.Ordinal));
        }
        finally
        {
            _f.Db(db => db.Database.ExecuteSqlRaw("DELETE FROM p_guestguide_options WHERE name = 'onboarding.steps'"));
        }
    }

    [Fact]
    public async Task A_language_the_guide_is_not_offered_in_leads_to_the_default_language()
    {
        var unit = await NewUnitAsync("Sprache");
        var guest = _f.App.Browser();
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/en/guide/" + Slug(unit))).StatusCode);
        var saved = await _f.PostAsync("/admin/p/guestguide/languages", new Dictionary<string, string>());   // only the default language (it cannot be unticked)
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        try
        {
            var en = await guest.GetAsync("/en/guide/" + Slug(unit));
            Assert.Equal(HttpStatusCode.Redirect, en.StatusCode);
            Assert.Equal("/guide/" + Slug(unit), en.Headers.Location!.ToString());
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/" + Slug(unit))).StatusCode);
            Assert.Contains("one language", Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/translations")));
            Assert.DoesNotContain("?lang=en", Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units/" + unit)));
        }
        finally
        {
            await _f.PostAsync("/admin/p/guestguide/languages", new Dictionary<string, string> { ["lang_en"] = "true" });
        }
        Assert.Equal("", _f.Db(db => db.Database.SqlQueryRaw<string>("SELECT value AS Value FROM p_guestguide_options WHERE name = 'languages'").AsEnumerable().Single()));
    }

    [Fact]
    public async Task For_the_ones_chosen_without_ticking_one_is_refused_in_the_back_office()
    {
        await NewUnitAsync("Wahl A");
        await NewUnitAsync("Wahl B");
        var id = await SectionIdAsync("trips");
        var res = await _f.PostAsync("/admin/p/guestguide/sections/" + id, new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["kind"] = "places", ["title"] = "Ausflüge", ["for"] = "some", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("no unit ticked", Decode(await res.Content.ReadAsStringAsync()));
        // "for every unit" stores the empty list, as before
        res = await _f.PostAsync("/admin/p/guestguide/sections/" + id, new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["kind"] = "places", ["title"] = "Ausflüge", ["for"] = "all", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Empty((await _f.OpAsync("section.read", new JsonObject { ["id"] = id }))["data"]!["units"]!.AsArray());
    }

    [Fact]
    public async Task A_value_sent_without_its_choice_is_refused_instead_of_kept_where_nobody_sees_it()
    {
        var unit = await NewUnitAsync("Ohne Wahl");
        await _f.OpAsync("unit.update", new JsonObject { ["id"] = unit, ["times_mode"] = "house" });
        Assert.NotEqual("applied", (await _f.OpAsync("unit.update", new JsonObject { ["id"] = unit, ["check_in"] = "17:00" }))["status"]!.GetValue<string>());
        Assert.Equal("applied", (await _f.OpAsync("unit.update", new JsonObject { ["id"] = unit, ["check_in"] = "17:00", ["times_mode"] = "own" }))["status"]!.GetValue<string>());
        // a save that does not touch the times never fails on them (the Wi-Fi page, a translation)
        _f.Db(db => db.Database.ExecuteSqlRaw("UPDATE p_guestguide_units SET check_in = '', check_out = '' WHERE id = {0}", unit));
        var wifi = await _f.PostAsync("/admin/p/guestguide/access", new Dictionary<string, string> { ["action"] = "save", ["id"] = unit.ToString(CultureInfo.InvariantCulture), ["wifi_name"] = "Neu", ["wifi_pass"] = "", ["access"] = "" });
        Assert.DoesNotContain("error", wifi.Headers.Location?.ToString() ?? "");
        Assert.Equal("Neu", (await _f.OpAsync("unit.read", new JsonObject { ["id"] = unit }))["data"]!["wifi_name"]!.GetValue<string>());

        var help = await SectionIdAsync("help");
        await _f.OpAsync("section.update", new JsonObject { ["id"] = help, ["host_phone"] = "+385 99 441 3180", ["host_whatsapp_mode"] = "phone", ["emergency_mode"] = "on", ["emergency"] = "112" });
        Assert.NotEqual("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = help, ["host_whatsapp"] = "+49 170 1234567" }))["status"]!.GetValue<string>());
        // a number WhatsApp cannot open (no country code) is refused, "no WhatsApp" with it is fine
        Assert.NotEqual("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = help, ["host_phone"] = "099 441 3180" }))["status"]!.GetValue<string>());
        Assert.Equal("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = help, ["host_phone"] = "099 441 3180", ["host_whatsapp_mode"] = "none" }))["status"]!.GetValue<string>());
        // a title alone never fails on the choices
        Assert.Equal("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = help, ["title"] = "Hilfe" }))["status"]!.GetValue<string>());
        await _f.OpAsync("section.update", new JsonObject { ["id"] = help, ["host_phone"] = "+385 99 441 3180", ["host_whatsapp_mode"] = "phone", ["title"] = "" });

        // units named by something that is no unit here would have meant "all" — refused
        var trips = await SectionIdAsync("trips");
        Assert.NotEqual("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = trips, ["units"] = new JsonArray("lavanda") }))["status"]!.GetValue<string>());
        Assert.NotEqual("applied", (await _f.OpAsync("section.update", new JsonObject { ["id"] = trips, ["units"] = new JsonArray(999999) }))["status"]!.GetValue<string>());
        // a review button without its link
        Assert.NotEqual("applied", (await _f.OpAsync("entry.create", new JsonObject { ["section"] = "goodbye", ["name"] = "Google" }))["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_options_have_operations_with_an_undo()
    {
        await _f.InstallAsync();
        var read = await _f.OpAsync("options.read", new JsonObject());
        Assert.Equal(6, read["data"]!["steps"]!.AsArray().Count);
        var set = await _f.OpAsync("options.update", new JsonObject
        {
            ["steps"] = new JsonArray(new JsonObject { ["step"] = "keys", ["on"] = true }, new JsonObject { ["step"] = "travel", ["on"] = false }), ["languages"] = new JsonArray("de")
        });
        Assert.Equal("applied", set["status"]!.GetValue<string>());
        var now = await _f.OpAsync("options.read", new JsonObject());
        Assert.Equal("keys", now["data"]!["steps"]![0]!["step"]!.GetValue<string>());
        Assert.False(now["data"]!["steps"]!.AsArray().Single(s => s!["step"]!.GetValue<string>() == "travel")!["on"]!.GetValue<bool>());
        Assert.Single(now["data"]!["languages"]!.AsArray());
        Assert.NotEqual("applied", (await _f.OpAsync("options.update", new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["step"] = "dance" }) }))["status"]!.GetValue<string>());
        await _f.UndoAsync(set);
        var back = await _f.OpAsync("options.read", new JsonObject());
        Assert.Equal("travel", back["data"]!["steps"]![0]!["step"]!.GetValue<string>());
        Assert.True(back["data"]!["all"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_back_office_names_languages_instead_of_codes()
    {
        // our own table: the image runs with invariant globalization, where CultureInfo gives no names
        Assert.Equal("Deutsch", GuideLanguages.Name("de", "de"));
        Assert.Equal("German", GuideLanguages.Name("de", "en"));
        Assert.Equal("Kroatisch", GuideLanguages.Name("hr", "de"));
        Assert.Equal("Slovak", GuideLanguages.Name("sk", "en"));
        Assert.Equal("Englisch", GuideLanguages.Name("en-GB", "de"));
        Assert.Equal("XX", GuideLanguages.Name("xx", "de"));                                  // unknown: the code, in capitals
        foreach (var l in new[] { "de", "en", "hr", "sk", "es", "it", "fr", "nl", "pl" })
        {
            Assert.NotEqual(l.ToUpperInvariant(), GuideLanguages.Name(l, "de"));
            Assert.NotEqual(l.ToUpperInvariant(), GuideLanguages.Name(l, "en"));
        }
        // the page: the default language by name (the test admin reads English), tabs too
        var unit = await NewUnitAsync("Sprachname");
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/translations/unit/" + unit + "?lang=en"));
        Assert.Contains("German → English", page);
        var edit = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units/" + unit + "?lang=en"));
        Assert.Contains("Translation into English", edit);
        Assert.Contains(">English<", edit);
    }
}
