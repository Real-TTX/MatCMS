using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>A page with several blocks of one type (two Leserstimmen blocks of the same collection, a list and a form).</summary>
internal static class SmallPluginPages
{
    public static async Task PageAsync(AppFactory app, string slug, string locale, string blockType, params string[] data)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.Pages.AnyAsync(p => p.Slug == slug && p.Locale == locale)) return;
        var page = new Page { Title = slug, Slug = slug, Locale = locale, IsPublished = true };
        db.Pages.Add(page);
        await db.SaveChangesAsync();
        var order = 0;
        foreach (var d in data) db.ContentBlocks.Add(new ContentBlock { PageId = page.Id, BlockType = blockType, DataJson = d, SortOrder = order++ });
        await db.SaveChangesAsync();
    }

    public static string NoScripts(string html) => Regex.Replace(html, "<(script|style)[\\s\\S]*?</\\1>", "");
}

/// <summary>The example plugin teaches what a plugin should do: its admin forms carry the antiforgery token (a hand-written form
/// without one was refused by the back office, so the example's own page did nothing), its texts are German and English.</summary>
public class TodoExampleTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _app;
    public TodoExampleTests(AppFactory app) => _app = app;

    [Fact]
    public async Task The_admin_page_adds_toggles_and_deletes_and_speaks_both_languages()
    {
        await ScriptPluginOps.SettingAsync(_app, "plugin.todos", null);
        await ScriptPluginSite.InstallAsync(_app, "todo-verwaltung-beispiel", "Todo-Verwaltung (Beispiel)", ScriptPluginOps.Source("todo-verwaltung-beispiel/plugin.csx"));
        var c = _app.Browser();
        await AppFactory.LoginAsync(c);
        await c.PostAsync("/set-language?culture=de", new StringContent(""));

        var page = await c.GetStringAsync("/admin/plugin/todos");
        Assert.Contains("Noch keine Todos.", WebUtility.HtmlDecode(page));
        var res = await AppFactory.PostAsync(c, "/admin/plugin/todos", new() { ["action"] = "add", ["text"] = "Fenster putzen", ["__RequestVerificationToken"] = AppFactory.Token(page)! });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("\"Fenster putzen\"", await ScriptPluginOps.SettingValueAsync(_app, "plugin.todos"));

        page = await c.GetStringAsync("/admin/plugin/todos");
        res = await AppFactory.PostAsync(c, "/admin/plugin/todos", new() { ["action"] = "toggle", ["id"] = "1", ["__RequestVerificationToken"] = AppFactory.Token(page)! });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("\"done\":true", await ScriptPluginOps.SettingValueAsync(_app, "plugin.todos"));

        await c.PostAsync("/set-language?culture=en", new StringContent(""));
        var en = WebUtility.HtmlDecode(await c.GetStringAsync("/admin/plugin/todos"));
        Assert.Contains("Reopen", en);
        Assert.Contains("Example plugin: a simple task list.", en);
        Assert.DoesNotMatch("(?<![A-Za-z0-9])todo\\.[a-z]", SmallPluginPages.NoScripts(en));
        await c.PostAsync("/set-language?culture=de", new StringContent(""));

        page = await c.GetStringAsync("/admin/plugin/todos");
        await AppFactory.PostAsync(c, "/admin/plugin/todos", new() { ["action"] = "delete", ["id"] = "1", ["__RequestVerificationToken"] = AppFactory.Token(page)! });
        Assert.Equal("[]", await ScriptPluginOps.SettingValueAsync(_app, "plugin.todos"));
    }

    [Fact]
    public async Task The_block_follows_the_page_language()
    {
        await ScriptPluginOps.SettingAsync(_app, "plugin.todos", """[{"id":1,"text":"Fenster putzen","done":false}]""");
        await ScriptPluginSite.InstallAsync(_app, "todo-verwaltung-beispiel", "Todo-Verwaltung (Beispiel)", ScriptPluginOps.Source("todo-verwaltung-beispiel/plugin.csx"));
        await ScriptPluginSite.PageAsync(_app, "todos-de", "de", "todo-list");
        await ScriptPluginSite.PageAsync(_app, "todos-en", "en", "todo-list");
        Assert.Contains("<h2>Offene Todos</h2>", await _app.Browser().GetStringAsync("/todos-de"));
        var en = await _app.Browser().GetStringAsync("/en/todos-en");
        Assert.Contains("<h2>Open todos</h2>", en);
        Assert.Contains("<li>Fenster putzen</li>", en);
    }
}

/// <summary>Google Bewertungen: German and English, and a visitor never sees a note meant for the back office.</summary>
public class GoogleReviewsTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _app;
    public GoogleReviewsTests(AppFactory app) => _app = app;

    private async Task InstallAsync(string? manual)
    {
        await ScriptPluginOps.SettingAsync(_app, "plugin.googlereviews.manual", manual);
        await ScriptPluginSite.InstallAsync(_app, "google-reviews", "Google Bewertungen", ScriptPluginOps.Source("google-reviews/plugin.csx"));
        await ScriptPluginSite.PageAsync(_app, "google-de", "de", "googlereviews", """{"heading":"Das sagen unsere Gäste"}""");
        await ScriptPluginSite.PageAsync(_app, "google-en", "en", "googlereviews", """{"heading":"Das sagen unsere Gäste"}""");
    }

    [Fact]
    public async Task Manual_reviews_are_drawn_in_the_page_language()
    {
        await InstallAsync("""[{"id":1,"name":"Maria S.","rating":5,"text":"Top!","date":"Juli 2026"},{"id":2,"name":"Tom","rating":4,"text":"Gut.","date":""}]""");
        var de = WebUtility.HtmlDecode(await _app.Browser().GetStringAsync("/google-de"));
        Assert.Contains("<h2>Das sagen unsere Gäste</h2>", de);              // typed by the editor: as typed
        Assert.Contains("<b>4,5</b>", de);
        Assert.Contains("role='img' aria-label='5 von 5 Sternen'", de);
        Assert.Contains("Bewertungen von Google", de);

        var en = WebUtility.HtmlDecode(await _app.Browser().GetStringAsync("/en/google-en"));
        Assert.Contains("<h2>Das sagen unsere Gäste</h2>", en);
        Assert.Contains("<b>4.5</b>", en);
        Assert.Contains("aria-label='5 out of 5 stars'", en);
        Assert.Contains("Reviews from Google", en);
        Assert.DoesNotMatch("(?<![A-Za-z0-9])gr\\.[a-z]", SmallPluginPages.NoScripts(en));
    }

    [Fact]
    public async Task A_block_that_is_not_set_up_is_empty_for_visitors_and_explains_itself_to_the_admin()
    {
        await InstallAsync(null);
        Assert.DoesNotContain("Plugins →", WebUtility.HtmlDecode(await _app.Browser().GetStringAsync("/google-de")));
        var admin = _app.Browser();
        await AppFactory.LoginAsync(admin);
        Assert.Contains("Bitte unter Plugins → Google Bewertungen Bewertungen eintragen.", WebUtility.HtmlDecode(await admin.GetStringAsync("/google-de")));
    }

    [Fact]
    public async Task The_admin_page_follows_the_admin_language_and_adds_a_review()
    {
        await InstallAsync(null);
        var c = _app.Browser();
        await AppFactory.LoginAsync(c);
        await c.PostAsync("/set-language?culture=en", new StringContent(""));
        var en = WebUtility.HtmlDecode(await c.GetStringAsync("/admin/plugin/google-reviews"));
        Assert.Contains("Reviews (manual mode)", en);
        Assert.Contains("Google reviews", en);                              // the menu entry
        Assert.DoesNotContain("Konfiguration", en);
        Assert.DoesNotMatch("(?<![A-Za-z0-9])gr\\.[a-z]", SmallPluginPages.NoScripts(en));
        await c.PostAsync("/set-language?culture=de", new StringContent(""));

        var page = await c.GetStringAsync("/admin/plugin/google-reviews");
        // A review without a name is refused (as review.create refuses it), one with a name is added.
        await AppFactory.PostAsync(c, "/admin/plugin/google-reviews", new() { ["action"] = "addrev", ["name"] = " ", ["rating"] = "5", ["text"] = "x", ["__RequestVerificationToken"] = AppFactory.Token(page)! });
        Assert.Equal("", await ScriptPluginOps.SettingValueAsync(_app, "plugin.googlereviews.manual"));
        await AppFactory.PostAsync(c, "/admin/plugin/google-reviews", new() { ["action"] = "addrev", ["name"] = "Maria", ["rating"] = "4", ["text"] = "Gut", ["__RequestVerificationToken"] = AppFactory.Token(page)! });
        Assert.Contains("\"Maria\"", await ScriptPluginOps.SettingValueAsync(_app, "plugin.googlereviews.manual"));
    }
}

/// <summary>Leserstimmen: two blocks of one collection on one page, the token bound to its collection, the ticker and the labels.</summary>
public class LeserstimmenBlockTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _app;
    public LeserstimmenBlockTests(AppFactory app) => _app = app;

    private async Task InstallAsync()
    {
        await ScriptPluginSite.SettingAsync(_app, "plugin.leserstimmen.buch", new JsonArray(
            new JsonObject { ["id"] = 1, ["name"] = "Anna", ["text"] = "Sehr schön.", ["rating"] = 4, ["email"] = "", ["link"] = "https://example.org/a", ["date"] = "2026-10-05T10:00:00Z", ["approved"] = true },
            new JsonObject { ["id"] = 2, ["name"] = "Ben", ["text"] = "Toll.", ["rating"] = 5, ["email"] = "", ["link"] = "", ["date"] = "2026-10-06T10:00:00Z", ["approved"] = true }
        ).ToJsonString());
        await ScriptPluginSite.InstallAsync(_app, "leserstimmen", "Leserstimmen", ScriptPluginSite.Fixture("leserstimmen/plugin.csx"));
        await SmallPluginPages.PageAsync(_app, "buch", "de", "leserstimmen",
            """{"store":"buch","layout":"laufband","showForm":"nein"}""", """{"store":"buch","layout":"zitat"}""");
    }

    [Fact]
    public async Task Two_blocks_of_one_collection_do_not_share_field_ids()
    {
        await InstallAsync();
        var html = await _app.Browser().GetStringAsync("/buch");
        var ids = Regex.Matches(html, "id='(mls-[^']+-r5)'").Select(m => m.Groups[1].Value).ToList();
        Assert.Single(ids);                                                   // the block without a form has none
        Assert.Single(Regex.Matches(html, "for='" + ids[0] + "'"));
        // The average: rounded half up, its stars decorative (the number is written beside them).
        Assert.Contains("<span class='mls-sym' aria-hidden='true'>", html);
        // The grammar of the label: "4 von 5 Sternen".
        Assert.Contains("aria-label='4 von 5 Sternen'", html);
        // The radios have a name a screen reader reads.
        Assert.Contains("<span class='mls-vh'>3 Sterne</span>", html);
    }

    [Fact]
    public async Task The_ticker_copy_is_inert_and_can_be_paused_and_the_carousel_has_its_roles()
    {
        await InstallAsync();
        var html = WebUtility.HtmlDecode(await _app.Browser().GetStringAsync("/buch"));
        Assert.Contains("class='mls-marquee__dup' aria-hidden='true' inert", html);
        Assert.Contains("data-mls-pause aria-pressed='false' aria-label='Anhalten'", html);
        Assert.Contains("role='region' aria-roledescription='Karussell'", html);
        Assert.Contains("aria-roledescription='Stimme' aria-label='Stimme 2 von 2'", html);
        // A block without a form does not say "be the first".
        Assert.DoesNotContain("seien Sie", html);
    }

    [Fact]
    public async Task A_token_only_fills_the_collection_it_was_drawn_for()
    {
        await InstallAsync();
        var html = await _app.Browser().GetStringAsync("/buch");
        var token = WebUtility.HtmlDecode(Regex.Match(html, "name='t' value='([^']+)'").Groups[1].Value);
        Assert.NotEmpty(token);
        await Task.Delay(TimeSpan.FromSeconds(3.3));                        // the token is good from 3 s on
        Dictionary<string, string> Form(string store) => new()
        {
            ["store"] = store, ["t"] = token, ["name"] = "Eve\r\nBcc: x@example.org", ["text"] = "Hallo", ["rating"] = "5", ["__return"] = "/buch?leserstimme=danke&s=" + store
        };
        await AppFactory.PostAsync(_app.Browser(), "/plugin/leserstimmen", Form("spam-sammlung"));
        Assert.Equal("", await ScriptPluginOps.SettingValueAsync(_app, "plugin.leserstimmen.spam-sammlung"));

        await AppFactory.PostAsync(_app.Browser(), "/plugin/leserstimmen", Form("buch"));
        var stored = await ScriptPluginOps.SettingValueAsync(_app, "plugin.leserstimmen.buch");
        Assert.Contains("\"name\":\"EveBcc: x@example.org\"", stored);       // one line: no line break reaches the mail's subject

        // The thank-you shows in the block whose form was sent, and only there.
        var thanks = WebUtility.HtmlDecode(await _app.Browser().GetStringAsync("/buch?leserstimme=danke&s=buch"));
        Assert.Single(Regex.Matches(thanks, "class='mls-ok'"));
        Assert.DoesNotContain("class='mls-ok'", await _app.Browser().GetStringAsync("/buch?leserstimme=danke&s=andere"));
    }
}

/// <summary>The cookie banner: the second layer offers "save" as a button like the others, and the admin warns about the core's own GA
/// snippet, which no plugin can hold back.</summary>
public class CookieConsentBannerTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _app;
    public CookieConsentBannerTests(AppFactory app) => _app = app;

    [Fact]
    public async Task Save_is_a_full_button_and_the_admin_warns_about_the_core_analytics_id()
    {
        await ScriptPluginSite.SettingAsync(_app, "plugin.cookie-consent.config", """{"cats":{"statistik":{"on":true}}}""");
        await ScriptPluginSite.SettingAsync(_app, "analytics.ga4", "G-TEST123");
        await ScriptPluginSite.InstallAsync(_app, "cookie-consent", "Cookie-Banner", ScriptPluginSite.Fixture("cookie-consent/plugin.csx"));
        await ScriptPluginSite.PageAsync(_app, "cookie-seite", "de");

        var html = await _app.Browser().GetStringAsync("/cookie-seite");
        Assert.Contains("<button type='button' class='mcc__btn' data-mcc='save'", html);
        Assert.Contains("<button type='button' class='mcc__btn' data-mcc='reject'", html);

        var c = _app.Browser();
        await AppFactory.LoginAsync(c);
        await c.PostAsync("/set-language?culture=de", new StringContent(""));
        var admin = WebUtility.HtmlDecode(await c.GetStringAsync("/admin/plugin/cookie-consent"));
        Assert.Contains("Google-Analytics-ID eingetragen", admin);

        // Saving re-runs this plugin: the new text is on the site at once.
        var page = await c.GetStringAsync("/admin/plugin/cookie-consent");
        var res = await AppFactory.PostAsync(c, "/admin/plugin/cookie-consent", new()
        {
            ["action"] = "save", ["title"] = "Neue Überschrift", ["on_statistik"] = "on", ["layout"] = "modal", ["months"] = "12",
            ["__RequestVerificationToken"] = AppFactory.Token(page)!
        });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("data-mcc-t='title'>Neue Überschrift</p>", WebUtility.HtmlDecode(await _app.Browser().GetStringAsync("/cookie-seite")));
        await ScriptPluginSite.SettingAsync(_app, "analytics.ga4", "");
    }
}
