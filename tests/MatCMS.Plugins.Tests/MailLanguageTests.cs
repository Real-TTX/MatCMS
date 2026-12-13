using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// Mail templates in the recipient's language: a plugin declares <see cref="MailTemplateSpec.Translations"/>, each language is a row of its own
/// (<c>{key}@en</c>) the operator edits like the main one, and <c>ctx.Mail.SendAsync(key, locale, …)</c> picks it. English customers used to get
/// German mails with English bits in them (shop, store, forum subscriptions).
/// </summary>
public class MailLanguageTests
{
    private const string Code = """
        Plugin.MailTemplate(new MailTemplateSpec("lang.hello", "Hallo", "Grüßt", "Hallo {{name}}", "Liebe/r {{name}}, willkommen.")
        {
            Placeholders = new[] { new MailPlaceholder("name", "wer") },
            Translations = new Dictionary<string, MailText> { ["en"] = new MailText("Hello {{name}}", "Dear {{name}}, welcome.") }
        });
        """;

    private static async Task<(Harness H, IPluginContext Ctx, MatPlatformSiteTests.FakeSmtp Smtp)> Start()
    {
        var smtp = new MatPlatformSiteTests.FakeSmtp();
        var h = new Harness();
        foreach (var (k, v) in new Dictionary<string, string>
                 { [SettingKeys.SmtpHost] = "127.0.0.1", [SettingKeys.SmtpPort] = smtp.Port.ToString(), [SettingKeys.SmtpFromEmail] = "shop@example.de" })
            h.Db.SiteSettings.Add(new SiteSetting { Key = k, Value = v });
        await h.Db.SaveChangesAsync();
        h.AddScript("lang", Code);
        await h.Runner.RunAllAsync();
        Assert.Empty(h.Registry.Errors);
        return (h, h.Context("lang", new RequestData()), smtp);
    }

    private static string Subject(MatPlatformSiteTests.FakeSmtp smtp) =>
        smtp.Messages.Last().Data.Split('\n').First(l => l.StartsWith("Subject:", StringComparison.Ordinal))["Subject:".Length..].Trim();

    [Fact]
    public async Task A_plugin_mail_goes_out_in_the_recipients_language_and_the_operator_edits_each_language()
    {
        var (h, ctx, smtp) = await Start();
        using var _h = h; using var _s = smtp;
        var values = new Dictionary<string, string> { ["name"] = "Anna" };

        // one row per language, both editable
        var rows = await h.Db.MailTemplates.AsNoTracking().Where(t => t.Key.StartsWith("lang.hello")).Select(t => t.Key).ToListAsync();
        Assert.Equal(new[] { "lang.hello", "lang.hello@en" }, rows.OrderBy(k => k));
        Assert.NotNull(MatCMS.Shared.MailTemplates.Find("lang.hello@en"));   // the editor lists the placeholders for it too

        Assert.True((await ctx.Mail.SendAsync("lang.hello", "en", new[] { "anna@example.org" }, values)).Ok);
        Assert.Equal("Hello Anna", Subject(smtp));
        Assert.True((await ctx.Mail.SendAsync("lang.hello", "de", new[] { "anna@example.org" }, values)).Ok);
        Assert.Equal("Hallo Anna", Subject(smtp));
        Assert.True((await ctx.Mail.SendAsync("lang.hello", new[] { "anna@example.org" }, values)).Ok);   // the old call: main language
        Assert.Equal("Hallo Anna", Subject(smtp));
        Assert.True((await ctx.Mail.SendAsync("lang.hello", "fr", new[] { "anna@example.org" }, values)).Ok);   // no French: main language
        Assert.Equal("Hallo Anna", Subject(smtp));

        // the operator's English wording wins, and is kept when the plugin loads again
        var en = await h.Db.MailTemplates.FirstAsync(t => t.Key == "lang.hello@en");
        en.Subject = "Hi there, {{name}}";
        await h.Db.SaveChangesAsync();
        await h.Runner.RunAllAsync();
        Assert.True((await ctx.Mail.SendAsync("lang.hello", "en", new[] { "anna@example.org" }, values)).Ok);
        Assert.Equal("Hi there, Anna", Subject(smtp));

        // an English row switched off falls back to the main language; the MAIN switch stops every language
        en = await h.Db.MailTemplates.FirstAsync(t => t.Key == "lang.hello@en");
        en.Enabled = false;
        await h.Db.SaveChangesAsync();
        Assert.True((await ctx.Mail.SendAsync("lang.hello", "en", new[] { "anna@example.org" }, values)).Ok);
        Assert.Equal("Hallo Anna", Subject(smtp));
        var main = await h.Db.MailTemplates.FirstAsync(t => t.Key == "lang.hello");
        main.Enabled = false;
        en.Enabled = true;
        await h.Db.SaveChangesAsync();
        var off = await ctx.Mail.SendAsync("lang.hello", "en", new[] { "anna@example.org" }, values);
        Assert.False(off.Ok);
    }

    [Fact]
    public async Task The_sites_own_visitor_mails_have_an_english_version()
    {
        var (h, _, smtp) = await Start();
        using var _h = h; using var _s = smtp;
        var mail = (EmailService)h.Services.GetService(typeof(EmailService))!;
        var values = new Dictionary<string, string> { ["name"] = "Anna", ["link"] = "https://x.example/l", ["hours"] = "48", ["site_name"] = "Villa" };
        Assert.True((await mail.SendTemplateAsync(MatCMS.Shared.MailTemplates.MemberReset, new[] { "anna@example.org" }, values, locale: "en")).ok);
        Assert.Equal("New password for Villa", Subject(smtp));
        Assert.True((await mail.SendTemplateAsync(MatCMS.Shared.MailTemplates.MemberReset, new[] { "anna@example.org" }, values, locale: "de")).ok);
        Assert.DoesNotContain("New password", Subject(smtp));   // German (MIME-encoded because of the ü)
        Assert.Contains(MatCMS.Shared.MailTemplates.All, d => d.Key == "member.confirm@en");
    }
}
