using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Plugin.GuestGuide;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Guest Guide (plugins/guestguide) loaded from its built DLL into the whole application, next to the booking plugin whose units it takes over through
/// the event <c>lodging.units</c> — neither knows the other. A site with German and English.
/// </summary>
public sealed class GuestGuideApp : IDisposable
{
    public AppFactory App { get; } = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _installed;
    public HttpClient Admin { get; private set; } = null!;

    private static string Fixture(string path) => Path.Combine(AppContext.BaseDirectory, "fixtures", path);

    public static async Task InstallNativeAsync(IServiceProvider sp, string key, string name, string dll)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var env = sp.GetRequiredService<IWebHostEnvironment>();
        var src = StoragePaths.PluginSrc(env, key, "1.0");
        Directory.CreateDirectory(src);
        File.Copy(Fixture(key + "/" + dll), Path.Combine(src, dll), overwrite: true);
        var row = new Models.Plugin
        {
            Key = key, Name = name, Version = "1.0", Kind = PluginKind.Native, Entry = dll, Enabled = true,
            Sha256 = NativePluginHost.HashOf(Path.Combine(src, dll)), Api = typeof(IPlugin).Assembly.GetName().Version!.Major
        };
        db.Plugins.Add(row);
        await db.SaveChangesAsync();
        await sp.GetRequiredService<PluginRunner>().ReloadAsync(row.Id);
        Assert.True(sp.GetRequiredService<PluginRegistry>().IsLoaded(key), key + " did not load: " + string.Join(" | ", sp.GetRequiredService<PluginRegistry>().Errors.Values));
    }

    public async Task InstallAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_installed) return;
            using (var scope = App.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!db.SiteSettings.Any(s => s.Key == SettingKeys.AllowNativePlugins)) db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AllowNativePlugins, Value = "1" });
                if (db.SiteSettings.FirstOrDefault(s => s.Key == SettingKeys.Languages) is { } l) l.Value = "de,en";
                else db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.Languages, Value = "de,en" });
                await db.SaveChangesAsync();
                await InstallNativeAsync(scope.ServiceProvider, "booking", "Buchungen", "Booking.dll");
                await InstallNativeAsync(scope.ServiceProvider, "guestguide", "Guest Guide", "GuestGuide.dll");
            }
            Admin = App.Browser();
            await AppFactory.LoginAsync(Admin);
            _installed = true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>A back-office form: the page for its token, then the POST. Answers the redirect.</summary>
    public async Task<HttpResponseMessage> PostAsync(string url, Dictionary<string, string> fields)
    {
        var page = await Admin.GetStringAsync(url);
        fields["__RequestVerificationToken"] = AppFactory.Token(page)!;
        return await Admin.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    public async Task<JsonObject> OpAsync(string op, JsonObject args, bool allowInternal = false)
    {
        await InstallAsync();
        using var scope = App.Services.CreateScope();
        return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>()
            .RunOperationAsync(scope.ServiceProvider, "guestguide." + op, args, default, allowInternal))!;
    }

    public async Task<JsonObject> UndoAsync(JsonObject answer)
    {
        var undo = (JsonObject)answer["undo"]!;
        return await OpAsync(undo["name"]!.GetValue<string>().Replace("guestguide.", ""), (JsonObject)undo["args"]!.DeepClone(), allowInternal: true);
    }

    public T Db<T>(Func<AppDbContext, T> f)
    {
        using var scope = App.Services.CreateScope();
        return f(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public void Dispose() => App.Dispose();
}

public class GuestGuideTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private async Task<long> NewUnitAsync(string name, string wifiPass = "", string access = "")
    {
        await _f.InstallAsync();
        var res = await _f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = name, ["summary"] = "Kurz über " + name, ["check_in"] = "15:00", ["check_out"] = "10:00",
            ["wifi_name"] = "Netz-" + name, ["wifi_pass"] = wifiPass, ["access"] = access, ["secret_mode"] = "key", ["wifi_qr"] = "true", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return long.Parse(Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
    }

    private async Task<Unit> UnitAsync(long id) => (await OpUnitAsync(id))!;

    private async Task<Unit?> OpUnitAsync(long id)
    {
        using var scope = _f.App.Services.CreateScope();
        var row = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database
            .SqlQueryRaw<string>("SELECT slug || '|' || qr_key AS Value FROM p_guestguide_units WHERE id = {0}", id).AsEnumerable().FirstOrDefault();
        if (row is null) return null;
        var p = row.Split('|');
        return new Unit(id, p[0], "", "", "", "", "", "", "", "", "", "", "key", p[1], true, "", 0, true);
    }

    private async Task<long> SectionIdAsync(string slug)
    {
        var list = await _f.OpAsync("section.list", new JsonObject());
        return list["data"]!.AsArray().First(s => s!["slug"]!.GetValue<string>() == slug)!["id"]!.GetValue<long>();
    }

    [Fact]
    public async Task The_standard_sections_wait_empty_and_the_guide_is_never_indexed()
    {
        await _f.InstallAsync();
        var sections = (await _f.OpAsync("section.list", new JsonObject()))["data"]!.AsArray();
        foreach (var slug in new[] { "arrival", "apartment", "house-rules", "help", "beaches", "shopping", "food", "trips", "goodbye" })
            Assert.Contains(sections, s => s!["slug"]!.GetValue<string>() == slug);
        var food = sections.First(s => s!["slug"]!.GetValue<string>() == "food")!;
        Assert.Equal("", food["title"]!.GetValue<string>());                       // follows the guest's language
        Assert.Equal("Essen & Bars", food["shown_title"]!.GetValue<string>());

        var guest = _f.App.Browser();
        var res = await guest.GetAsync("/guide");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("noindex", res.Headers.GetValues("X-Robots-Tag").First());
        var html = Decode(await res.Content.ReadAsStringAsync());
        Assert.Contains("<meta name=\"robots\" content=\"noindex, nofollow\"", html);
        Assert.DoesNotContain("/guide", await guest.GetStringAsync("/sitemap.xml"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/info/beaches")).StatusCode);   // nothing in it yet → no page
    }

    [Fact]
    public async Task The_wifi_password_shows_only_with_the_cards_key_and_a_new_key_ends_old_cookies()
    {
        var id = await NewUnitAsync("Lavanda", "Sommer2026!", "Schlüsselbox 4711");
        var u = await UnitAsync(id);
        var guest = _f.App.Browser();
        var page = Decode(await guest.GetStringAsync("/guide/" + u.Slug));
        Assert.Contains("Netz-Lavanda", page);
        Assert.DoesNotContain("Sommer2026!", page);
        Assert.Contains("Steht auf der Karte", page);

        // a wrong key: back to the clean address, no cookie
        var wrong = await guest.GetAsync("/guide/" + u.Slug + "?k=falsch");
        Assert.Equal(HttpStatusCode.Redirect, wrong.StatusCode);
        Assert.False(wrong.Headers.Contains("Set-Cookie"));
        Assert.DoesNotContain("Sommer2026!", Decode(await guest.GetStringAsync("/guide/" + u.Slug)));

        // the card's key: a cookie, and the address without the key
        var right = await guest.GetAsync("/guide/" + u.Slug + "?k=" + u.QrKey);
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        Assert.Equal("/guide/" + u.Slug, right.Headers.Location!.ToString());
        Assert.Contains(right.Headers.GetValues("Set-Cookie"), c => c.StartsWith("guestguide.u" + id + "=") && c.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        page = Decode(await guest.GetStringAsync("/guide/" + u.Slug));
        Assert.Contains("Sommer2026!", page);
        Assert.Contains("data-gg-copy=\"Sommer2026!\"", page);
        Assert.Contains("10:00", page);
        Assert.Contains("Schlüsselbox 4711", Decode(await guest.GetStringAsync("/guide/" + u.Slug + "/arrival")));

        // a new key: the old cookie is worth nothing
        var renewed = await _f.PostAsync("/admin/p/guestguide/units/" + id, new Dictionary<string, string> { ["action"] = "newKey" });
        Assert.Equal(HttpStatusCode.Redirect, renewed.StatusCode);
        Assert.DoesNotContain("Sommer2026!", Decode(await guest.GetStringAsync("/guide/" + u.Slug)));
        Assert.NotEqual(u.QrKey, (await UnitAsync(id)).QrKey);
    }

    [Fact]
    public async Task Entries_fill_a_section_and_a_section_for_one_unit_stays_there()
    {
        var a = await UnitAsync(await NewUnitAsync("Ruza"));
        var b = await UnitAsync(await NewUnitAsync("Mirta"));
        var food = await SectionIdAsync("food");
        var made = await _f.PostAsync("/admin/p/guestguide/entries/0?section=" + food, new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["section"] = food.ToString(), ["name"] = "Konoba Marina", ["category"] = "Restaurant",
            ["address"] = "Obala 12, Biograd", ["phone"] = "+385 23 383 123", ["hours"] = "täglich 12–23 Uhr", ["discount"] = "10 % mit dieser Mappe",
            ["text"] = "Fisch vom Grill. <script>alert(1)</script> [Karte](javascript:alert(1)) **frisch**", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, made.StatusCode);
        var guest = _f.App.Browser();
        var raw = await guest.GetStringAsync("/guide/" + a.Slug + "/food");
        Assert.DoesNotContain("<script>alert(1)</script>", raw);                   // encoded, never markup
        var html = Decode(raw);
        Assert.Contains("Konoba Marina", html);
        Assert.Contains("tel:+38523383123", html);
        Assert.Contains("https://www.google.com/maps/search/?api=1&query=Konoba%20Marina%2C%20Obala%2012%2C%20Biograd", html);
        Assert.Contains("10 % mit dieser Mappe", html);
        Assert.Contains("<strong>frisch</strong>", html);
        Assert.DoesNotContain("href=\"javascript:", html);

        // a section only for Mirta
        var only = await _f.OpAsync("section.create", new JsonObject { ["kind"] = "text", ["title"] = "Nur Mirta", ["body"] = "Pool im Garten", ["units"] = new JsonArray(b.Id) });
        Assert.Equal("applied", only["status"]!.GetValue<string>());
        var slug = only["data"]!["slug"]!.GetValue<string>();
        Assert.Contains("Nur Mirta", Decode(await guest.GetStringAsync("/guide/" + b.Slug)));
        Assert.DoesNotContain("Nur Mirta", Decode(await guest.GetStringAsync("/guide/" + a.Slug)));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/" + a.Slug + "/" + slug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/" + b.Slug + "/" + slug)).StatusCode);

        // an entry only for Mirta: on her page, not on Ruza's, not on the house page
        var pool = await _f.OpAsync("entry.create", new JsonObject { ["section"] = "food", ["name"] = "Poolbar Mirta", ["units"] = new JsonArray(b.Id) });
        Assert.Equal("applied", pool["status"]!.GetValue<string>());
        Assert.Contains("Poolbar Mirta", Decode(await guest.GetStringAsync("/guide/" + b.Slug + "/food")));
        Assert.DoesNotContain("Poolbar Mirta", Decode(await guest.GetStringAsync("/guide/" + a.Slug + "/food")));
        Assert.DoesNotContain("Poolbar Mirta", Decode(await guest.GetStringAsync("/guide/info/food")));

        // several units: /guide lets the guest choose (a new browser — this one opened units already, and /guide now goes to the last of them)
        var home = Decode(await _f.App.Browser().GetStringAsync("/guide"));
        Assert.Contains("href=\"/guide/" + a.Slug + "\"", home);
        Assert.Contains("href=\"/guide/" + b.Slug + "\"", home);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/gibt-es-nicht")).StatusCode);
    }

    [Fact]
    public async Task A_translation_overlays_the_default_language_and_a_missing_one_falls_back()
    {
        var u = await UnitAsync(await NewUnitAsync("Sole"));
        var rule = await _f.OpAsync("entry.create", new JsonObject { ["section"] = "house-rules", ["name"] = "Nicht rauchen", ["icon"] = "ti-smoking-no", ["text"] = "Auch nicht auf dem Balkon." });
        var ruleId = rule["data"]!["id"]!.GetValue<long>();
        var tr = await _f.OpAsync("entry.update", new JsonObject { ["id"] = ruleId, ["locale"] = "en", ["name"] = "No smoking" });
        Assert.Equal("applied", tr["status"]!.GetValue<string>());

        var guest = _f.App.Browser();
        var en = Decode(await guest.GetStringAsync("/en/guide/" + u.Slug + "/house-rules"));
        Assert.Contains("No smoking", en);
        Assert.Contains("Auch nicht auf dem Balkon.", en);                         // text not translated: the default language's
        Assert.Contains("House rules", en);                                         // the default title follows the guest's language
        Assert.DoesNotContain("<nav class=\"gg-langs\"", en);                                      // …and the guide has no second switch of its own
        var de = Decode(await guest.GetStringAsync("/guide/" + u.Slug + "/house-rules"));
        Assert.Contains("Nicht rauchen", de);
        Assert.Contains("Hausregeln", de);

        // the admin's overview of what is missing
        var missing = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/translations"));
        Assert.Contains("Sole", missing);
    }

    [Fact]
    public async Task The_operations_keep_the_secrets_apart_and_every_write_can_be_undone()
    {
        var created = await _f.OpAsync("unit.create", new JsonObject { ["name"] = "Op Villa", ["wifi_pass"] = "nicht-hier", ["check_out"] = "11:00" });
        Assert.Equal("applied", created["status"]!.GetValue<string>());
        var id = created["data"]!["id"]!.GetValue<long>();
        var read = await _f.OpAsync("unit.read", new JsonObject { ["id"] = id });
        Assert.DoesNotContain("nicht-hier", read.ToJsonString());
        Assert.False(read["data"]!["wifi_pass_set"]!.GetValue<bool>());             // unit.create does not take secrets

        var set = await _f.OpAsync("unit.set_secrets", new JsonObject { ["id"] = id, ["wifi_pass"] = "Geheim123" });
        Assert.Equal("applied", set["status"]!.GetValue<string>());
        Assert.True((await _f.OpAsync("unit.read", new JsonObject { ["id"] = id }))["data"]!["wifi_pass_set"]!.GetValue<bool>());
        Assert.DoesNotContain("Geheim123", (await _f.OpAsync("unit.list", new JsonObject())).ToJsonString());
        Assert.Equal("Geheim123", (await _f.OpAsync("unit.secrets", new JsonObject { ["id"] = id }))["data"]!["wifi_pass"]!.GetValue<string>());
        Assert.Equal("applied", (await _f.UndoAsync(set))["status"]!.GetValue<string>());
        Assert.Equal("", (await _f.OpAsync("unit.secrets", new JsonObject { ["id"] = id }))["data"]!["wifi_pass"]!.GetValue<string>());

        // the catalogue: reads and secrets marked right, internal ones hidden
        using (var scope = _f.App.Services.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<PluginContributions>().Catalog().Where(o => o.Name.StartsWith("guestguide.")).ToList();
            Assert.Contains(catalog, o => o.Name == "guestguide.unit.secrets" && o.PersonalData && !o.Writes);
            Assert.Contains(catalog, o => o.Name == "guestguide.unit.read" && !o.PersonalData && !o.Writes);
            Assert.DoesNotContain(catalog, o => o.Name.EndsWith(".remove") || o.Name.EndsWith(".restore"));
        }

        var upd = await _f.OpAsync("unit.update", new JsonObject { ["id"] = id, ["check_out"] = "09:30", ["summary"] = "Neu" });
        Assert.Equal("09:30", upd["data"]!["check_out"]!.GetValue<string>());
        await _f.UndoAsync(upd);
        Assert.Equal("11:00", (await _f.OpAsync("unit.read", new JsonObject { ["id"] = id }))["data"]!["check_out"]!.GetValue<string>());

        var sec = await _f.OpAsync("section.update", new JsonObject { ["slug"] = "help", ["host_phone"] = "+385 91 111 2222", ["intro"] = "Wir helfen gern." });
        Assert.Equal("applied", sec["status"]!.GetValue<string>());
        Assert.Contains("tel:+385911112222", Decode(await _f.App.Browser().GetStringAsync("/guide/info/help")));
        await _f.UndoAsync(sec);
        Assert.Equal(HttpStatusCode.NotFound, (await _f.App.Browser().GetAsync("/guide/info/help")).StatusCode);

        var entry = await _f.OpAsync("entry.create", new JsonObject { ["section"] = "beaches", ["name"] = "Soline", ["category"] = "Sandstrand" });
        Assert.Equal("applied", entry["status"]!.GetValue<string>());
        await _f.UndoAsync(entry);
        Assert.Equal("failed", (await _f.OpAsync("entry.read", new JsonObject { ["id"] = entry["data"]!["id"]!.GetValue<long>() }))["status"]!.GetValue<string>());

        var off = await _f.OpAsync("unit.delete", new JsonObject { ["id"] = id });
        Assert.Equal("applied", off["status"]!.GetValue<string>());
        var slug = created["data"]!["slug"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NotFound, (await _f.App.Browser().GetAsync("/guide/" + slug)).StatusCode);
        await _f.UndoAsync(off);
        Assert.Equal(HttpStatusCode.OK, (await _f.App.Browser().GetAsync("/guide/" + slug)).StatusCode);
        Assert.Equal("failed", (await _f.OpAsync("unit.update", new JsonObject { ["id"] = id, ["locale"] = "xx", ["name"] = "x" }))["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Units_of_the_booking_plugin_are_taken_over_through_the_event()
    {
        await _f.InstallAsync();
        _f.Db(db =>
        {
            db.Database.ExecuteSqlRaw("INSERT INTO p_booking_properties (name, slug, address, check_in, check_out, sort) VALUES ('Villa Nika', 'villa-nika', 'Put Kumenta 5, Biograd na Moru', '16:00', '10:00', 0)");
            var house = db.Database.SqlQueryRaw<long>("SELECT id AS Value FROM p_booking_properties WHERE slug = 'villa-nika'").AsEnumerable().First();
            db.Database.ExecuteSqlRaw("INSERT INTO p_booking_units (property_id, name, slug, description, active, wifi, access_info) VALUES ({0}, 'Apartman Maslina', 'maslina', 'Zwei Schlafzimmer\nmit Meerblick', 1, 'Nika-Guest / Olive2026', 'Box links, Code 1234')", house);
            db.Database.ExecuteSqlRaw("INSERT INTO p_booking_units (property_id, name, slug, active) VALUES ({0}, 'Alt', 'alt', 0)", house);
            return 0;
        });
        var units = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/units"));
        Assert.Contains("Apartman Maslina", units);                                 // offered for taking over
        Assert.DoesNotContain(">Alt<", units);

        var r = await _f.OpAsync("unit.import", new JsonObject { ["only"] = new JsonArray("booking:maslina") });
        Assert.Equal("applied", r["status"]!.GetValue<string>());
        var unit = r["data"]!.AsArray().Single()!;
        Assert.Equal("maslina", unit["slug"]!.GetValue<string>());
        Assert.Equal("Nika-Guest", unit["wifi_name"]!.GetValue<string>());
        Assert.Equal("10:00", unit["check_out"]!.GetValue<string>());
        Assert.Equal("booking:maslina", unit["source"]!.GetValue<string>());
        var secrets = await _f.OpAsync("unit.secrets", new JsonObject { ["slug"] = "maslina" });
        Assert.Equal("Olive2026", secrets["data"]!["wifi_pass"]!.GetValue<string>());
        Assert.Contains("Put Kumenta 5", (await _f.OpAsync("section.read", new JsonObject { ["slug"] = "arrival" }))["data"]!["data"]!["address"]!.GetValue<string>());

        // a second take-over only refreshes name and times, no second unit
        await _f.OpAsync("unit.import", new JsonObject { ["only"] = new JsonArray("booking:maslina") });
        Assert.Single((await _f.OpAsync("unit.list", new JsonObject()))["data"]!.AsArray(), x => x!["source"]!.GetValue<string>() == "booking:maslina");
    }

    private void SetSetting(string key, string? value) => _f.Db(db =>
    {
        var row = db.Plugins.Single(p => p.Key == "guestguide");
        var config = string.IsNullOrWhiteSpace(row.ConfigJson) ? new JsonObject() : JsonNode.Parse(row.ConfigJson) as JsonObject ?? new JsonObject();
        if (value is null) config.Remove(key); else config[key] = value;
        row.ConfigJson = config.ToJsonString();
        return db.SaveChanges();
    });

    [Fact]
    public async Task With_only_their_own_a_guest_sees_the_unit_of_the_card_and_no_other()
    {
        var a = await UnitAsync(await NewUnitAsync("Eigene A"));
        var b = await UnitAsync(await NewUnitAsync("Fremde B"));
        SetSetting("unitList", "own");
        try
        {
            var guest = _f.App.Browser();
            var home = Decode(await guest.GetStringAsync("/guide"));
            Assert.Contains("QR-Code in Ihrer Unterkunft", home);                      // nothing to choose from — scan the card
            Assert.DoesNotContain("href=\"/guide/" + a.Slug + "\"", home);
            Assert.DoesNotContain("href=\"/guide/" + b.Slug + "\"", home);
            var other = await guest.GetAsync("/guide/" + b.Slug);
            Assert.Equal(HttpStatusCode.Redirect, other.StatusCode);
            Assert.Equal("/guide", other.Headers.Location!.ToString());
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync("/guide/" + b.Slug + "/arrival")).StatusCode);

            // the card of A: /guide leads there, B stays closed
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync("/guide/" + a.Slug + "?k=" + a.QrKey)).StatusCode);
            var led = await guest.GetAsync("/guide");
            Assert.Equal(HttpStatusCode.Redirect, led.StatusCode);
            Assert.Equal("/guide/" + a.Slug, led.Headers.Location!.ToString());
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/guide/" + a.Slug)).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync("/guide/" + b.Slug)).StatusCode);

            // the back office sees everything, also on the public pages
            Assert.Equal(HttpStatusCode.OK, (await _f.Admin.GetAsync("/guide/" + b.Slug)).StatusCode);
        }
        finally { SetSetting("unitList", null); }
        Assert.Equal(HttpStatusCode.OK, (await _f.App.Browser().GetAsync("/guide/" + b.Slug)).StatusCode);   // "all" again: open to every guest
    }

    [Fact]
    public async Task The_guide_remembers_the_chosen_unit_and_offers_another_choice()
    {
        var a = await UnitAsync(await NewUnitAsync("Wahl A"));
        await NewUnitAsync("Wahl B");
        var guest = _f.App.Browser();
        var choice = Decode(await guest.GetStringAsync("/guide"));
        Assert.Contains("href=\"/guide/" + a.Slug + "\"", choice);                    // first visit: the choice
        var unitPage = Decode(await guest.GetStringAsync("/guide/" + a.Slug));
        Assert.Contains("href=\"/guide?choose=1\"", unitPage);                       // "choose another accommodation"
        var again = await guest.GetAsync("/guide");
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);                     // next time: straight to the chosen unit
        Assert.Equal("/guide/" + a.Slug, again.Headers.Location!.ToString());
        Assert.Contains("href=\"/guide/" + a.Slug + "\"", Decode(await guest.GetStringAsync("/guide?choose=1")));
    }

    [Fact]
    public async Task The_guide_sits_in_the_site_or_alone_like_an_app()
    {
        await NewUnitAsync("Rahmen A");
        await NewUnitAsync("Rahmen B");
        var framed = await _f.App.Browser().GetStringAsync("/guide?choose=1");
        Assert.DoesNotContain("site-bare", framed);
        Assert.Contains("<h1>Gästemappe</h1>", WebUtility.HtmlDecode(framed));      // the site's name is in its header already
        Assert.DoesNotContain("<nav class=\"gg-langs\"", framed);
        SetSetting("chrome", "app");
        try
        {
            var app = await _f.App.Browser().GetStringAsync("/guide?choose=1");
            Assert.Contains("<main class=\"site-bare\">", app);                      // no header, menu or footer of the site …
            Assert.DoesNotContain("class=\"site-header\"", app);
            Assert.DoesNotContain("class=\"site-footer\"", app);
            Assert.Contains("<nav class=\"gg-langs\"", app);                                      // … so the guide brings its own language switch
            Assert.Contains("href=\"/en/guide\"", app);
            Assert.DoesNotContain("<h1>Gästemappe</h1>", WebUtility.HtmlDecode(app));
        }
        finally { SetSetting("chrome", null); }
    }

    [Fact]
    public async Task The_host_has_a_name_on_the_buttons()
    {
        await NewUnitAsync("Gastgeberin");
        var set = await _f.OpAsync("section.update", new JsonObject { ["slug"] = "help", ["host_name"] = "Andrea", ["host_phone"] = "+385 99 441 3180" });
        Assert.Equal("applied", set["status"]!.GetValue<string>());
        try
        {
            var help = Decode(await _f.App.Browser().GetStringAsync("/guide/info/help"));
            Assert.Contains("Andrea anrufen", help);
            Assert.Contains("Nachricht an Andrea", help);
            var en = Decode(await _f.App.Browser().GetStringAsync("/en/guide/info/help"));
            Assert.Contains("Call Andrea", en);
            var home = Decode(await _f.App.Browser().GetStringAsync("/guide?choose=1"));
            Assert.Contains("Ihr Kontakt", home);
            Assert.Contains("Andrea", home);
        }
        finally { await _f.UndoAsync(set); }
    }

    [Fact]
    public async Task Wifi_and_access_of_every_unit_are_filled_in_on_one_page()
    {
        var id = await NewUnitAsync("Handy");
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/access"));
        Assert.Contains("Netz-Handy", page);
        var saved = await _f.PostAsync("/admin/p/guestguide/access", new Dictionary<string, string>
        {
            ["action"] = "save", ["id"] = id.ToString(), ["wifi_name"] = "Handy-Netz", ["wifi_pass"] = "Getippt123", ["access"] = "Box 9876", ["wifi_qr"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var secrets = await _f.OpAsync("unit.secrets", new JsonObject { ["id"] = id });
        Assert.Equal("Handy-Netz", secrets["data"]!["wifi_name"]!.GetValue<string>());
        Assert.Equal("Getippt123", secrets["data"]!["wifi_pass"]!.GetValue<string>());
        Assert.Contains("Box 9876", secrets["data"]!["access"]!.ToJsonString());
        var read = await _f.OpAsync("unit.read", new JsonObject { ["id"] = id });
        Assert.Equal("15:00", read["data"]!["check_in"]!.GetValue<string>());          // what the page does not carry stays
    }

    [Fact]
    public async Task The_cards_are_a_pdf_and_every_admin_page_opens()
    {
        var id = await NewUnitAsync("Karte", "pw-auf-der-karte");
        foreach (var url in new[] { "/admin/p/guestguide/units", "/admin/p/guestguide/units/" + id, "/admin/p/guestguide/units/" + id + "?lang=en", "/admin/p/guestguide/sections",
                     "/admin/p/guestguide/sections/" + await SectionIdAsync("food"), "/admin/p/guestguide/sections/" + await SectionIdAsync("help") + "?lang=en",
                     "/admin/p/guestguide/entries/0?section=" + await SectionIdAsync("house-rules"), "/admin/p/guestguide/translations", "/admin/p/guestguide/print", "/admin/p/guestguide/access",
                     "/admin/p/guestguide/onboarding", "/admin/p/guestguide/languages", "/admin/p/guestguide/guests", "/admin/p/guestguide/guests/0",
                     "/admin/p/guestguide/_settings?group=guestguide.set.groupLook", "/admin/p/guestguide/_settings?group=guestguide.set.groupStay",
                     "/admin/p/guestguide/_settings?group=guestguide.set.groupCards", "/admin/p/guestguide/units/" + id + "/qr", "/admin",
                     "/admin/p/guestguide", "/admin/p/guestguide/start", "/admin/p/guestguide/translations?lang=en", "/admin/p/guestguide/translations/unit/" + id + "?lang=en" })
            Assert.True((await _f.Admin.GetAsync(url)).StatusCode == HttpStatusCode.OK, url);
        foreach (var url in new[] { "/admin/p/guestguide/units/" + id + "/card", "/admin/p/guestguide/units/" + id + "/card?format=tent&lang=en&en=1", "/admin/p/guestguide/print?pdf=1&format=a6" })
        {
            var res = await _f.Admin.GetAsync(url);
            Assert.Equal("application/pdf", res.Content.Headers.ContentType!.MediaType);
            var bytes = await res.Content.ReadAsByteArrayAsync();
            Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(bytes, 0, 8));
            Assert.EndsWith("%%EOF\n", Encoding.Latin1.GetString(bytes));
        }
        var form = await _f.PostAsync("/admin/p/guestguide/print", new Dictionary<string, string> { ["format"] = "tent", ["lang"] = "en", ["en"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, form.StatusCode);
        Assert.Equal("/admin/p/guestguide/print?pdf=1&format=tent&lang=en&en=1", form.Headers.Location!.ToString());
        // the guests never reach the back office's cards
        Assert.NotEqual(HttpStatusCode.OK, (await _f.App.Browser().GetAsync("/admin/p/guestguide/units/" + id + "/card")).StatusCode);
    }

    [Fact]
    public async Task On_a_domain_of_its_own_the_guide_has_short_addresses()
    {
        var u = await UnitAsync(await NewUnitAsync("Domain"));
        _f.Db(db =>
        {
            var row = db.SiteSettings.FirstOrDefault(s => s.Key == SettingKeys.DomainRouting);
            if (row is null) db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.DomainRouting, Value = "guide.example.test | /guide" }); else row.Value = "guide.example.test | /guide";
            return db.SaveChanges();
        });
        try
        {
            var client = _f.App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://guide.example.test"), AllowAutoRedirect = false, HandleCookies = true });
            var page = Decode(await client.GetStringAsync("/" + u.Slug));
            Assert.Contains("Netz-Domain", page);
            Assert.DoesNotContain("href=\"/guide/", page);
            var key = await client.GetAsync("/" + u.Slug + "?k=" + u.QrKey);
            Assert.Equal(HttpStatusCode.Redirect, key.StatusCode);
            Assert.Equal("/" + u.Slug, key.Headers.Location!.ToString());
        }
        finally
        {
            _f.Db(db => { db.SiteSettings.Where(s => s.Key == SettingKeys.DomainRouting).ExecuteDelete(); return 0; });
        }
    }
}

/// <summary>The guide's pure parts: QR codes, the little text format, addresses, Wi-Fi texts, the PDF.</summary>
public class GuestGuidePureTests
{
    // Reference matrices made by the back offices' qrcode.min.js (Kazuhiko Arase) for the same text: the same bits mean data, error correction,
    // interleaving, placement, format and version information are right (a mask is a free choice of the encoder, so it is fixed here).
    private const string Ref1Text = "https://guide.villa-nika.eu/lavanda?k=abcdefghjk";
    private const string Ref1 = "fe6f73bfc103d0d06e9d0e4bb74add65dba267d2ec167c9107faaaaafe0057cd0096d685d002876578fdd5ac3eb4169695a73b3bce570339754e1c96d5fd3281db52ca234ea9421624eaafae1188e90860e62e68e4cd00acfa87af9d12c2fae3367d338ba46cfc804a2dc67f8819abd0507fd13ba1828fcdd57f8972e93f673304e0bf00fedb94ed0";
    private const string Ref2Hex = "fe6870653565d67bfc10675483fe47e6106ead4556aaa7ca78bb7585ef1e806b0615dbae8f044fd60d62aec146357847e53e5107faaaaaaaaaaaaaafe012b2a77157e43c00be63e7eef8759353e54243c023a90630e8c4fb1cac77fa9d2bed6ba92ab6153e5345c5703f78e203583704d0a438127ab06b1e8c7fb1a2477f29f33ed69a90eb6113e52c5c5783e5ee243582504d0e430e278b06b8e8c79b18a477729f0bede9a901b6163e5bc5cd783e16e20b581504b0e430e27af06a0eac79b184477b29eabece9a98ab6153e53c5cd783e3ee203583504f0e402627ab06b0e8f79b006477f29f2bece9a948b6150ed3c5c279383ee203da350498e032627ab47b0e87f98186577f6872be889a508b2153e53c5e3f9783f4f835834fc0469326546b06b044fabe98662bf29f2aacf1b50897153553d1c3f9803eff837034fc82ec3262d2b12b040fcfc78641df35f2d4cd8f408b4b53e53efc36d983ef8835834ac82fd3262d2b06b040fce478641ff29f2d4cd83508b495be63efc369903af18158b4ac80fdf26256a06f040fcfc5a7455ea9b2d4cc0770837353e53afc32b91befc835830ac865dfa42c2b06b240fddc5d6c1df29f254cc2771034bd3e50efc3fb902cf8a3583cac849df332d3b06b440ed9c5d0c1c729f6d4cd3770134b43e57efcbfb906cf8935874aca4ddf332d23069040ebfc4d2c1dd29fad4d01770234b53e53efc9bb9454ff835834fc805df2f2c6b06b044ff9c452c6bf29f2aad05774037152e13d1cbab9054ef825c35fcdd51c2f206b84b0942ebb452ca9f0972e090443403fe53e53dacfeab054358358347d0";

    private static string Bits(QrCode q)
    {
        var sb = new StringBuilder();
        for (var y = 0; y < q.Size; y++) for (var x = 0; x < q.Size; x++) sb.Append(q[x, y] ? '1' : '0');
        return sb.ToString();
    }

    private static string FromHex(string hex, int bits) =>
        string.Concat(hex.Select(c => Convert.ToString(Convert.ToInt32(c.ToString(), 16), 2).PadLeft(4, '0')))[..bits];

    [Fact]
    public void The_qr_code_matches_a_reference_encoder()
    {
        var q = QrCode.Encode(Ref1Text, forceMask: 7);
        Assert.Equal(4, q.Version);
        Assert.Equal(FromHex(Ref1, 33 * 33), Bits(q));
        var big = QrCode.Encode(new string('x', 300), forceMask: 2);                // version 13: with version information
        Assert.Equal(13, big.Version);
        Assert.Equal(FromHex(Ref2Hex, 69 * 69), Bits(big));
        Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('x', 2000)));
        Assert.StartsWith("<svg", QrCode.Encode("a").ToSvg());
    }

    [Fact]
    public void The_text_format_lets_nothing_through_but_its_own_tags()
    {
        var html = GuideText.Render("Hallo **Welt** <b>x</b>\n- eins\n- [zwei](https://example.org)\n\n[böse](javascript:alert(1)) [tel](tel:+385 1) [weg](//evil.example)");
        Assert.Contains("<strong>Welt</strong>", html);
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", html);
        Assert.Contains("<ul><li>eins</li><li><a href=\"https://example.org/\" target=\"_blank\" rel=\"noopener\">zwei</a></li></ul>", html);
        Assert.DoesNotContain("javascript", html);
        Assert.DoesNotContain("//evil", html);
        Assert.Contains("böse", WebUtility.HtmlDecode(html));                      // the words stay, the link does not
        Assert.Equal("", GuideText.Render("   "));
        Assert.Contains("**", GuideText.Render("nur ** einmal"));
        Assert.Equal("https://wa.me/385911234567", GuideText.WhatsappUrl("+385 91 123 4567"));
        Assert.Equal("https://wa.me/385911234567", GuideText.WhatsappUrl("00385 91 123 4567"));
        Assert.Equal("", GuideText.WhatsappUrl("091 123 4567"));                    // without a country code WhatsApp cannot find it
        Assert.Equal("tel:+385911234567", GuideText.TelUrl("+385 (0)91 123-4567".Replace("(0)", "")));
        Assert.Equal("sogi-ruza", GuideText.Slug("Šogi Ruža"));
        Assert.Equal("WIFI:T:WPA;S:a\\;b;P:p\\:w;;", GuideText.WifiPayload("a;b", "p:w"));
    }

    [Fact]
    public void A_booking_plugins_wifi_text_is_split_when_it_can_be()
    {
        Assert.Equal(("Villa-Gast", "Sommer2026"), GuideActions.SplitWifi("Villa-Gast / Sommer2026"));
        Assert.Equal(("Villa-Gast", "Sommer2026"), GuideActions.SplitWifi("WLAN: Villa-Gast, Passwort: Sommer2026"));
        Assert.Equal(("Villa-Gast", "Sommer2026"), GuideActions.SplitWifi("Villa-Gast\nSommer2026"));
        Assert.Equal(("", "einfach alles"), GuideActions.SplitWifi("einfach alles"));
        Assert.Equal(("", ""), GuideActions.SplitWifi(""));
    }
}

/// <summary>Every text key the guide's code uses is in GuideStrings with German AND English; the guests' labels are complete in every further language.</summary>
public class GuestGuideStringsTests
{
    [Fact]
    public void Every_key_the_code_uses_has_both_languages()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MatCMS.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var dir = Path.Combine(root!.FullName, "plugins", "guestguide");
        var known = GuideStrings.All.Where(r => r.De.Length > 0 && r.En.Length > 0).Select(r => r.Key).ToHashSet();
        var used = Directory.GetFiles(dir, "*.cs").Where(f => !f.EndsWith("GuestGuideStrings.cs"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"""(guestguide\.[a-z][a-zA-Z0-9.]*[a-zA-Z0-9])""").Select(m => m.Groups[1].Value)).ToHashSet();
        // keys put together in the code
        foreach (var kind in SectionKind.All) { used.Add("guestguide.kind." + kind); used.Add("guestguide.kind." + kind + ".name"); used.Add("guestguide.kind." + kind + ".help"); }
        foreach (var kind in SectionKind.All.Where(SectionKind.HasEntries))
            foreach (var part in new[] { "entries", "add", "entryName" }) used.Add("guestguide.kind." + kind + "." + part);
        foreach (var preset in new[] { "beaches", "shopping", "food", "trips" }) used.Add("guestguide.preset." + preset);
        foreach (var k in new[] { "unit", "section", "entry" }) used.Add("guestguide.admin.kind." + k);
        // 0.5: the explicit choices and the onboarding steps, put together from their values
        foreach (var v in GuideChoices.WhatsappModes) used.Add("guestguide.wa." + v);
        foreach (var v in GuideChoices.EmergencyModes) used.Add("guestguide.sos." + v);
        foreach (var v in GuideChoices.Steps) { used.Add("guestguide.steps." + v + ".from"); used.Add("guestguide.guest.step." + (v == "time" ? "arrivalTime" : v)); }
        used.Remove(GuideNotify.ArrivalTemplate);                                                   // 0.7: the key of a mail template, not a text
        var missing = used.Where(k => !known.Contains(k)).ToList();
        Assert.True(missing.Count == 0, "without text: " + string.Join(", ", missing));

        foreach (var (lang, texts) in GuideStrings.PublicTexts)
        {
            Assert.True(texts.Length == GuideStrings.PublicKeys.Length, lang + ": " + texts.Length + " texts for " + GuideStrings.PublicKeys.Length + " keys");
            for (var i = 0; i < texts.Length; i++)
            {
                var key = GuideStrings.PublicKeys[i];
                Assert.True(known.Contains(key), key);
                Assert.True(texts[i].Contains("{0}") == GuideStrings.All.First(r => r.Key == key).De.Contains("{0}"), lang + " " + key);
            }
        }
        Assert.Equal("Vodič za goste", GuideStrings.Text("hr", "guestguide.pub.title"));
        Assert.Equal("Guest Guide", GuideStrings.Text("ja", "guestguide.pub.title"));
    }
}

/// <summary>Switched off in Admin → Plugins after real use, the guide's load context is freed (nothing of it held by the host).</summary>
public class GuestGuideUnloadTests
{
    [Fact]
    public async Task The_guide_is_freed_when_the_admin_switches_it_off_after_use()
    {
        using var f = new GuestGuideApp();
        await f.InstallAsync();
        var made = await f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = "Finca", ["wifi_name"] = "Finca-Net", ["wifi_pass"] = "x1", ["active"] = "true", ["wifi_qr"] = "true", ["secret_mode"] = "key"
        });
        Assert.Equal(HttpStatusCode.Redirect, made.StatusCode);
        var unit = made.Headers.Location!.ToString();
        await f.OpAsync("entry.create", new JsonObject { ["section"] = "food", ["name"] = "Bar", ["category"] = "Bar" });
        var guest = f.App.Browser();
        foreach (var url in new[] { "/guide", "/guide/finca", "/guide/finca/food", "/en/guide/finca/food" })
            Assert.True((await guest.GetAsync(url)).StatusCode == HttpStatusCode.OK, url);
        foreach (var url in new[] { "/admin", "/admin/p/guestguide/units", unit, unit + "/card", "/admin/p/guestguide/sections", "/admin/p/guestguide/translations" })
            Assert.True((await f.Admin.GetAsync(url)).StatusCode == HttpStatusCode.OK, url);

        int id;
        using (var scope = f.App.Services.CreateScope()) id = scope.ServiceProvider.GetRequiredService<AppDbContext>().Plugins.Single(p => p.Key == "guestguide").Id;
        var list = await f.Admin.GetStringAsync("/admin/plugins");
        var off = await f.Admin.PostAsync("/admin/plugins?handler=Toggle&id=" + id,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = AppFactory.Token(list)! }));
        Assert.Equal(HttpStatusCode.Redirect, off.StatusCode);
        using (var scope = f.App.Services.CreateScope())
        {
            Assert.False(scope.ServiceProvider.GetRequiredService<NativePluginHost>().IsLoaded("guestguide"));
            var log = scope.ServiceProvider.GetRequiredService<PluginRegistry>().LogOf("guestguide");
            Assert.False(log.Any(l => l.Contains("Neustart") || l.Contains("Speicher")), string.Join(" || ", log));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/guide/finca")).StatusCode);
    }
}
