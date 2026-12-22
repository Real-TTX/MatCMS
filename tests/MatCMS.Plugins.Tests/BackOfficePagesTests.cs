using System.Net;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using MatCMS.Shared.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The back office's own pages through HTTP: what a form sends is what the handler reads, one list of members in two places, and how a redirect's message is shown.</summary>
public class BackOfficePagesTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    /// <summary>A browser on https: with "behind an HTTPS proxy" on, the cookies are Secure.</summary>
    private async Task<HttpClient> AdminAsync()
    {
        var c = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost") });
        await AppFactory.LoginAsync(c);
        return c;
    }

    private async Task<string?> SettingAsync(string key)
    {
        using var scope = _app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().SiteSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key))?.Value;
    }

    /// <summary>The first form of the general settings, posted back exactly as the page drew it.</summary>
    private static Dictionary<string, string> AsDrawn(string html)
    {
        var panel = html[html.IndexOf("data-panel=\"general\"", StringComparison.Ordinal)..];
        var form = Regex.Match(panel, "<form method=\"post\".*?</form>", RegexOptions.Singleline).Value;
        var fields = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(form, "<input[^>]*>"))
        {
            string? A(string name) => Regex.Match(m.Value, $"\\s{name}=\"([^\"]*)\"") is { Success: true } x ? WebUtility.HtmlDecode(x.Groups[1].Value) : null;
            if (A("name") is not { } n) continue;
            if (A("type") is "checkbox" or "radio" && !Regex.IsMatch(m.Value, "\\schecked")) continue;
            fields[n] = A("value") ?? "on";
        }
        return fields;
    }

    [Fact]
    public async Task Saving_the_general_settings_keeps_the_https_proxy_switch_and_unticking_it_turns_it_off()
    {
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SiteSettings.RemoveRange(db.SiteSettings.Where(s => s.Key == SettingKeys.BehindHttpsProxy));
            db.SiteSettings.Add(new SiteSetting { Key = SettingKeys.BehindHttpsProxy, Value = "1" });
            await db.SaveChangesAsync();
        }
        var c = await AdminAsync();
        var form = AsDrawn(await c.GetStringAsync("/admin/settings"));
        Assert.Equal(HttpStatusCode.Redirect, (await AppFactory.PostAsync(c, "/admin/settings", form)).StatusCode);
        Assert.Equal("1", await SettingAsync(SettingKeys.BehindHttpsProxy));

        form.Remove("behindHttpsProxy");
        await AppFactory.PostAsync(c, "/admin/settings", form);
        Assert.Equal("0", await SettingAsync(SettingKeys.BehindHttpsProxy));
    }

    [Fact]
    public async Task A_member_is_listed_on_both_pages_and_deleting_on_the_users_tab_leads_back_there()
    {
        int id;
        using (var scope = _app.Services.CreateScope())
        {
            var (status, member) = await scope.ServiceProvider.GetRequiredService<MemberService>().CreateAsync("mira@backoffice.example", "correct horse", "Mira Muster");
            Assert.Equal(MemberService.CreateStatus.Created, status);
            id = member!.Id;
        }
        var c = await AdminAsync();
        Assert.Contains("mira@backoffice.example", await c.GetStringAsync("/admin/members"));
        var tab = await c.GetStringAsync("/admin/users?tab=members");
        Assert.Contains("mira@backoffice.example", tab);

        var res = await AppFactory.PostAsync(c, "/admin/members?handler=Delete&back=users&id=" + id, new() { ["__RequestVerificationToken"] = AppFactory.Token(tab)! });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Contains("tab=members", res.Headers.Location!.ToString());
        Assert.DoesNotContain("mira@backoffice.example", await c.GetStringAsync("/admin/members"));
    }

    [Fact]
    public async Task An_edit_page_names_its_list_in_the_breadcrumb()
    {
        var c = await AdminAsync();
        var html = await c.GetStringAsync("/admin/members/edit");
        Assert.Matches("<a href=\"/admin/users\\?tab=members\">[^<]+</a>", html);
        Assert.Single(Regex.Matches(html, "<h1"));
    }

    [Fact]
    public async Task A_plugins_page_carries_its_title_once_like_every_other_page()
    {
        var shop = await ShopApp.StartAsync(_app);
        var admin = await shop.AdminAsync();
        foreach (var url in new[] { "/admin/p/shop/products", "/admin/p/shop/orders" })
        {
            var html = await admin.GetStringAsync(url);
            Assert.Single(Regex.Matches(html, "<h1[ >]"));
        }
    }

    private static string Html(IHtmlContent c) { using var w = new StringWriter(); c.WriteTo(w, System.Text.Encodings.Web.HtmlEncoder.Default); return w.ToString(); }

    [Fact]
    public void A_short_done_is_a_toast_a_long_one_and_every_error_an_alert()
    {
        var done = Html(FlashMessage.Render("Gespeichert \"<b>\"", null));
        Assert.Contains("data-toast=\"Gespeichert &quot;&lt;b&gt;&quot;\"", done);
        Assert.DoesNotContain("<b>", done);
        Assert.StartsWith("<div class=\"alert alert-success\"", Html(FlashMessage.Render(new string('x', FlashMessage.ToastLength + 1), null)));
        Assert.StartsWith("<div class=\"alert alert-error\" role=\"alert\"", Html(FlashMessage.Render(null, "Fehler")));
        Assert.Equal("", Html(FlashMessage.Render(null, " ")));
    }

    /// <summary>The image has no time zone, so the back office converts itself; a value read from SQLite has no kind and is UTC.</summary>
    [Fact]
    public void A_stored_time_is_shown_in_German_time_wherever_the_server_runs()
    {
        Assert.Equal(new DateTime(2026, 12, 22, 21, 31, 0), new DateTime(2026, 12, 22, 20, 31, 0).ToDisplayTime());
        Assert.Equal(new DateTime(2026, 7, 1, 1, 30, 0), new DateTime(2026, 6, 30, 23, 30, 0, DateTimeKind.Utc).ToDisplayTime());
        Assert.Equal(TimeSpan.FromHours(1), new DateTimeOffset(2026, 12, 22, 20, 31, 0, TimeSpan.Zero).ToDisplayTime().Offset);
    }
}
