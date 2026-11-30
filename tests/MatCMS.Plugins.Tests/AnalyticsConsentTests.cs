using System.Text.RegularExpressions;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// The GA4 measurement id of Settings → Code used to be written as a LIVE script into every page's head — before any cookie banner could ask,
/// so a visitor's browser fetched gtag.js from Google (and GA got its first hit) without consent. It now waits as type="text/plain"
/// data-consent="statistik", the form the Cookie-Banner plugin starts once "Statistik" is granted.
/// </summary>
public class AnalyticsConsentTests : IClassFixture<AppFactory>
{
    private readonly AppFactory _app;
    public AnalyticsConsentTests(AppFactory app) => _app = app;

    [Fact]
    public async Task The_ga4_tag_waits_for_statistics_consent()
    {
        await ScriptPluginOps.SettingAsync(_app, "analytics.ga4", "G-TEST123");
        try
        {
            var html = await _app.Browser().GetStringAsync("/");
            var tags = Regex.Matches(html, "<script[^>]*>", RegexOptions.IgnoreCase).Select(m => m.Value).ToList();

            // Nothing that runs may name Google: every script mentioning gtag is inert text until consent.
            var google = tags.Where(t => t.Contains("googletagmanager", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Single(google);
            Assert.Contains("type=\"text/plain\"", google[0]);
            Assert.Contains("data-consent=\"statistik\"", google[0]);
            Assert.Contains("id=G-TEST123", google[0]);

            // The config script is gated the same way, and comes after the library (the banner starts them in document order).
            var config = Regex.Match(html, "<script([^>]*)>\\s*window\\.dataLayer[\\s\\S]*?gtag\\('config', 'G-TEST123'\\)");
            Assert.True(config.Success);
            Assert.Contains("type=\"text/plain\"", config.Groups[1].Value);
            Assert.Contains("data-consent=\"statistik\"", config.Groups[1].Value);
            Assert.True(html.IndexOf("googletagmanager", StringComparison.Ordinal) < config.Index);
        }
        finally { await ScriptPluginOps.SettingAsync(_app, "analytics.ga4", null); }
    }

    [Fact]
    public async Task The_measurement_id_cannot_carry_markup()
    {
        await ScriptPluginOps.SettingAsync(_app, "analytics.ga4", "G-AB\"><script>alert(1)</script>");
        try
        {
            var html = await _app.Browser().GetStringAsync("/");
            Assert.DoesNotContain("alert(1)", html);
            Assert.Contains("id=G-ABscriptalert1script", html);
        }
        finally { await ScriptPluginOps.SettingAsync(_app, "analytics.ga4", null); }
    }

    [Fact]
    public void The_cookie_banner_starts_exactly_this_form()
    {
        // The contract between core and plugin: the banner runs script[type="text/plain"][data-consent="<category>"] in order once
        // the category is granted, and "statistik" is one of its categories. A rename on either side would silently switch GA off.
        var code = ScriptPluginSite.Fixture("cookie-consent/plugin.csx");
        Assert.Contains("script[type=\"text/plain\"][data-consent=\"' + c.id + '\"]", code);
        Assert.Contains("\"statistik\"", code);
    }
}
