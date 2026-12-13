using System.Net;
using MatCMS.Data;
using MatCMS.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// A new password ends the member sessions that were opened with the old one (<c>SiteMember.SessionStamp</c>) — the forgotten tablet at the
/// in-laws', the phone somebody else picked up. Before, a session stayed valid for its 30 days whatever happened to the password, and a switched-off
/// or deleted account kept its way into the host's members-only pages until the cookie ran out.
/// </summary>
public class MemberSessionTests : IDisposable
{
    private readonly AppFactory _app = new();
    public void Dispose() => _app.Dispose();

    private const string Page = "/anmelden/sicherheit";   // a host page only a signed-in member gets

    private async Task<long> AccountAsync(string email)
    {
        using var scope = _app.Services.CreateScope();
        var (status, member) = await scope.ServiceProvider.GetRequiredService<MemberService>().CreateAsync(email, "correct horse", "Tessa Test");
        Assert.Equal(MemberService.CreateStatus.Created, status);
        return member!.Id;
    }

    private async Task<HttpClient> SignedInAsync(string email)
    {
        var c = _app.Browser();
        var page = await c.GetStringAsync("/anmelden");
        var res = await c.PostAsync("/anmelden", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = email, ["password"] = "correct horse", ["returnUrl"] = "/", ["__RequestVerificationToken"] = AppFactory.Token(page)!
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(Page)).StatusCode);
        return c;
    }

    private static async Task<bool> InAsync(HttpClient c) => (await c.GetAsync(Page)).StatusCode == HttpStatusCode.OK;

    [Fact]
    public async Task A_password_set_by_reset_or_by_an_operator_ends_every_open_session()
    {
        var id = await AccountAsync("tessa@session.example");
        var tablet = await SignedInAsync("tessa@session.example");
        var phone = await SignedInAsync("tessa@session.example");

        using (var scope = _app.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<MemberService>().SetPasswordAsync(id, "a new start 1"));
        Assert.False(await InAsync(tablet));
        Assert.False(await InAsync(phone));

        // signing in again with the new password works, and so does the reset link — which again ends what was open
        var again = _app.Browser();
        var page = await again.GetStringAsync("/anmelden");
        await again.PostAsync("/anmelden", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = "tessa@session.example", ["password"] = "a new start 1", ["returnUrl"] = "/", ["__RequestVerificationToken"] = AppFactory.Token(page)!
        }));
        Assert.True(await InAsync(again));
        using (var scope = _app.Services.CreateScope())
        {
            var members = scope.ServiceProvider.GetRequiredService<MemberService>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var token = "reset-" + Guid.NewGuid().ToString("N");
            var row = await db.SiteMembers.FirstAsync(m => m.Id == id);
            row.ResetTokenHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));   // as the mailed link's token is stored
            row.ResetTokenExpiresAt = DateTime.UtcNow.AddHours(1);
            await db.SaveChangesAsync();
            Assert.True(await members.ResetPasswordAsync(token, "a third password"));
        }
        Assert.False(await InAsync(again));
    }

    [Fact]
    public async Task Changing_the_own_password_keeps_this_session_and_ends_the_others()
    {
        var id = await AccountAsync("max@session.example");
        var other = await SignedInAsync("max@session.example");

        // the member's own request, as a shop's or club's account page makes it: the cookie of THIS session
        var plain = _app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var form = await plain.GetAsync("/anmelden");
        var antiforgery = string.Join("; ", form.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]));
        var post = new HttpRequestMessage(HttpMethod.Post, "/anmelden")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = "max@session.example", ["password"] = "correct horse", ["returnUrl"] = "/",
                ["__RequestVerificationToken"] = AppFactory.Token(await form.Content.ReadAsStringAsync())!
            })
        };
        post.Headers.Add("Cookie", antiforgery);
        var signedIn = await plain.SendAsync(post);
        var memberCookie = signedIn.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]).Single(v => v.StartsWith("matcms.member=", StringComparison.Ordinal));

        string renewed;
        using (var scope = _app.Services.CreateScope())
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Headers.Cookie = memberCookie;
            scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
            Assert.True(await scope.ServiceProvider.GetRequiredService<MemberService>().ChangePasswordAsync(id, "correct horse", "brand new words"));
            renewed = http.Response.Headers.SetCookie.Select(v => v!.Split(';')[0]).Last(v => v.StartsWith("matcms.member=", StringComparison.Ordinal) && v.Length > "matcms.member=".Length);
        }

        Assert.False(await InAsync(other));                                            // the other device is out
        Assert.Equal(HttpStatusCode.OK, (await GetWithCookie(plain, renewed)).StatusCode);      // this one goes on with its new cookie
        Assert.NotEqual(HttpStatusCode.OK, (await GetWithCookie(plain, memberCookie)).StatusCode); // its old cookie is worth nothing any more
    }

    [Fact]
    public async Task A_switched_off_or_deleted_account_is_out_at_once()
    {
        var id = await AccountAsync("off@session.example");
        var c = await SignedInAsync("off@session.example");
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.SiteMembers.FirstAsync(m => m.Id == id)).IsActive = false;
            await db.SaveChangesAsync();
        }
        Assert.False(await InAsync(c));

        var id2 = await AccountAsync("gone@session.example");
        var c2 = await SignedInAsync("gone@session.example");
        using (var scope = _app.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<MemberService>().DeleteAsync(id2));
        Assert.False(await InAsync(c2));
    }

    private static Task<HttpResponseMessage> GetWithCookie(HttpClient c, string cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, Page);
        req.Headers.Add("Cookie", cookie);
        return c.SendAsync(req);
    }
}
