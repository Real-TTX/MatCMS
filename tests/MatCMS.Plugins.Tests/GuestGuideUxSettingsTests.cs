using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Plugin.GuestGuide;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Guest Guide 0.6, the settings area of the back office: the overview the section opens on, the menu with one link per settings group, the settings in
/// the owner's words, the translations (one rule for "missing", one page per thing with "save and next") and the languages page with its state.
/// </summary>
public class GuestGuideUxSettingsTests : IClassFixture<GuestGuideApp>
{
    private readonly GuestGuideApp _f;
    public GuestGuideUxSettingsTests(GuestGuideApp f) { _f = f; PluginPostLimiter.Reset(); }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string Fresh(string name) => name + " " + Guid.NewGuid().ToString("N")[..6];

    private async Task<long> NewUnitAsync(string name, bool active = true, string summary = "", string wifi = "", string access = "")
    {
        await _f.InstallAsync();
        var res = await _f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = name, ["summary"] = summary, ["wifi_name"] = wifi, ["access"] = access, ["secret_mode"] = "key",
            ["times_mode"] = "house", ["active"] = active ? "true" : "false"
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        return long.Parse(Regex.Match(res.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
    }

    [Fact]
    public async Task The_section_opens_on_an_overview_of_what_is_still_missing()
    {
        var name = Fresh("Leerhaus");
        await NewUnitAsync(name);
        var title = Fresh("Leer");
        Assert.Equal("applied", (await _f.OpAsync("section.create", new JsonObject { ["kind"] = "text", ["title"] = title }))["status"]!.GetValue<string>());

        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide"));                // the bare address: the first registered page
        Assert.Contains("Still to do", page);
        Assert.Contains(name + ": Wi-Fi and access missing", page);
        Assert.Contains("Section \"" + title + "\" is empty – guests do not see it", page);
        Assert.Contains("Guests this week", page);
        Assert.Contains("/admin/p/guestguide/access", page);
        // the menu: one link per group of settings (no "General" twice), the overview first
        foreach (var group in new[] { GuestGuidePlugin.GroupLook, GuestGuidePlugin.GroupStay, GuestGuidePlugin.GroupCards })
            Assert.Contains("/admin/p/guestguide/_settings?group=" + Uri.EscapeDataString(group), page);
        Assert.Contains(">Overview<", page);
        Assert.Equal(HttpStatusCode.OK, (await _f.Admin.GetAsync("/admin/p/guestguide/start")).StatusCode);

        // the CMS dashboard: what guests miss at once
        var dash = Decode(await _f.Admin.GetStringAsync("/admin"));
        Assert.True(dash.Contains("Guest guide: ") || dash.Contains("units lack Wi-Fi or access"), "no attention line");
    }

    [Fact]
    public async Task The_map_service_belongs_to_the_guest_view_and_the_groups_speak_the_owners_words()
    {
        await _f.InstallAsync();
        var look = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/_settings?group=" + GuestGuidePlugin.GroupLook));
        Assert.Contains("Guest view", look);
        Assert.Contains("Map service for routes from the address", look);
        Assert.Contains("Which units do guests see?", look);
        Assert.DoesNotContain("Check-in from", look);
        var stay = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/_settings?group=" + GuestGuidePlugin.GroupStay));
        Assert.Contains("Check-in from", stay);
        Assert.Contains("A time, e.g. 10:00.", stay);
        Assert.DoesNotContain("Map service for routes from the address", stay);
        // the old address still opens (bookmarks): the first group
        var bare = await _f.Admin.GetAsync("/admin/p/guestguide/_settings");
        Assert.True(bare.StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task A_unit_is_translated_field_by_field_and_leaves_the_list_when_it_is_complete()
    {
        var name = Fresh("Übersetzhaus");
        var id = await NewUnitAsync(name, summary: "Ruhig am Meer");
        var hidden = Fresh("Versteckt");
        await NewUnitAsync(hidden, active: false, summary: "Nicht zu sehen");

        var list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/translations"));
        Assert.Contains(name, list);
        Assert.Contains("Not translated yet", list);
        Assert.DoesNotContain(hidden, list);                                                     // switched off: guests never see it

        var url = "/admin/p/guestguide/translations/unit/" + id + "?lang=en";
        var page = Decode(await _f.Admin.GetStringAsync(url));
        Assert.Contains("Ruhig am Meer", page);                                                   // the original next to the field
        Assert.Contains("German → English", page);
        Assert.Contains("Not translated yet – guests see the German text here.", page);
        Assert.Contains("Save and next text", page);
        Assert.DoesNotContain("Suggest empty fields with AI", page);                             // no AI on this site

        var saved = await _f.PostAsync(url, new Dictionary<string, string> { ["action"] = "save", ["lang"] = "en", ["name"] = name + " EN" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal("/admin/p/guestguide/translations", saved.Headers.Location!.ToString());
        list = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/translations"));
        Assert.Contains("Missing: Short info", list);                                             // one field left, named

        var next = await _f.PostAsync(url, new Dictionary<string, string> { ["action"] = "saveNext", ["lang"] = "en", ["name"] = name + " EN", ["summary"] = "Quiet by the sea" });
        Assert.Equal(HttpStatusCode.Redirect, next.StatusCode);
        Assert.StartsWith("/admin/p/guestguide/translations", next.Headers.Location!.ToString());
        Assert.DoesNotContain("/translations/unit/" + id + "?", next.Headers.Location!.ToString());  // on to the NEXT thing
        Assert.DoesNotContain("/translations/unit/" + id + "?lang=en", Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/translations")));
        Assert.Equal(2, _f.Db(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_guestguide_texts WHERE kind = 'unit' AND item_id = {0} AND locale = 'en'", id)
            .AsEnumerable().Single()));
    }

    [Fact]
    public async Task The_languages_page_shows_how_far_each_language_is()
    {
        await NewUnitAsync(Fresh("Sprachstand"), summary: "Etwas Text");
        var page = Decode(await _f.Admin.GetStringAsync("/admin/p/guestguide/languages"));
        Assert.Contains("Translation status", page);
        Assert.Contains("still open", page);
        Assert.Contains("/admin/p/guestguide/translations?lang=en", page);
        Assert.Contains("/admin/settings?tab=languages", page);
        Assert.DoesNotContain("The translations show what is missing", page);
    }
}

/// <summary>The guide on a site WITH AI (a scripted model in place of the relay): suggestions for empty fields, never the way in, never saved.</summary>
public sealed class GuestGuideAiApp : IDisposable
{
    public FakeAi Ai { get; } = new();
    public AppFactory App { get; }
    public HttpClient Admin { get; private set; } = null!;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _installed;

    public GuestGuideAiApp()
    {
        var ai = Ai;
        App = new AppFactory { ExtraServices = s => { s.RemoveAll<IAiTransport>(); s.AddSingleton<IAiTransport>(ai); } };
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
                db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AllowNativePlugins, Value = "1" });
                db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.AiTransport, Value = "cloud" });
                if (db.SiteSettings.FirstOrDefault(s => s.Key == SettingKeys.Languages) is { } l) l.Value = "de,en";
                else db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.Languages, Value = "de,en" });
                await db.SaveChangesAsync();
                await GuestGuideApp.InstallNativeAsync(scope.ServiceProvider, "guestguide", "Guest Guide", "GuestGuide.dll");
            }
            Admin = App.Browser();
            await AppFactory.LoginAsync(Admin);
            _installed = true;
        }
        finally { _gate.Release(); }
    }

    public async Task<HttpResponseMessage> PostAsync(string url, Dictionary<string, string> fields)
    {
        var page = await Admin.GetStringAsync(url);
        fields["__RequestVerificationToken"] = AppFactory.Token(page)!;
        return await Admin.PostAsync(url, new FormUrlEncodedContent(fields));
    }

    public void Dispose() => App.Dispose();
}

public class GuestGuideAiTranslateTests : IClassFixture<GuestGuideAiApp>
{
    private readonly GuestGuideAiApp _f;
    public GuestGuideAiTranslateTests(GuestGuideAiApp f) { _f = f; PluginPostLimiter.Reset(); }

    [Fact]
    public async Task The_AI_suggests_only_the_empty_fields_never_the_access_and_saves_nothing()
    {
        await _f.InstallAsync();
        var made = await _f.PostAsync("/admin/p/guestguide/units/0", new Dictionary<string, string>
        {
            ["action"] = "save", ["lang"] = "de", ["name"] = "Villa Mare", ["summary"] = "Ruhige Lage am Meer", ["access"] = "Schlüsselbox Code 4711",
            ["secret_mode"] = "key", ["times_mode"] = "house", ["active"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, made.StatusCode);
        var id = long.Parse(Regex.Match(made.Headers.Location!.ToString(), @"/units/(\d+)").Groups[1].Value);
        var url = "/admin/p/guestguide/translations/unit/" + id + "?lang=en";
        Assert.Contains("Suggest empty fields with AI", WebUtility.HtmlDecode(await _f.Admin.GetStringAsync(url)));

        _f.Ai.Say("{\"summary\":\"Quiet spot by the sea\",\"access\":\"must not be taken\"}");
        var before = _f.Ai.Requests.Count;
        var res = await _f.PostAsync(url, new Dictionary<string, string>
        {
            ["action"] = "aiSuggest", ["lang"] = "en", ["name"] = "Villa Mare (typed)", ["summary"] = "", ["access"] = ""
        });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                                          // the form again, not a redirect: nothing saved
        var page = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains("Quiet spot by the sea", page);
        Assert.Contains("Villa Mare (typed)", page);                                              // what the owner typed stays
        Assert.DoesNotContain("must not be taken", page);                                         // the access is no field the AI may fill
        Assert.Contains("AI suggestions – please check and save.", page);

        var sent = JsonSerializer.Serialize(_f.Ai.Requests.Skip(before).ToList());
        Assert.Contains("Ruhige Lage am Meer", sent);
        Assert.DoesNotContain("4711", sent);                                                      // never the way in
        Assert.DoesNotContain("Villa Mare (typed)", sent);                                        // nor what was filled in already
        using var scope = _f.App.Services.CreateScope();
        var saved = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM p_guestguide_texts WHERE item_id = {0} AND locale = 'en'", id).AsEnumerable().Single();
        Assert.Equal(0, saved);
    }
}
