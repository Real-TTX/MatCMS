using System.Net;
using System.Text.RegularExpressions;
using MatCMS.Plugin.Shop;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>
/// The shop's texts after the polish: one form of address ("Sie"), the core's word for a button, the English "SKU", no rows nobody shows, examples that name the real
/// defaults — and the checkout's consent, which ACCEPTS only the terms and takes note of the withdrawal policy and the privacy policy (those are not accepted).
/// </summary>
public class ShopPolishTextsTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishTextsTests(AppFactory app) { _app = app; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }
    public async Task InitializeAsync() => _shop = await ShopApp.StartAsync(_app);
    public Task DisposeAsync() => Task.CompletedTask;

    private static string De(string key) => ShopStrings.All.Single(r => r.Key == key).De;
    private static string En(string key) => ShopStrings.All.Single(r => r.Key == key).En;

    [Fact]
    public void The_german_texts_address_the_reader_as_Sie()
    {
        var informal = new Regex(@"\b(du|dich|dir|dein\w*)\b", RegexOptions.IgnoreCase);
        Assert.Empty(ShopStrings.All.Where(r => informal.IsMatch(r.De)).Select(r => r.Key));
        Assert.Contains("Sobald Sie etwas bestellt haben", De("shop.acc.emptyText"));
    }

    [Fact]
    public void A_button_is_a_Button_and_the_english_texts_say_SKU_and_Custom()
    {
        Assert.Empty(ShopStrings.All.Where(r => r.De.Contains("Knopf") || r.De.Contains("Knöpf")).Select(r => r.Key));
        Assert.Empty(ShopStrings.All.Where(r => Regex.IsMatch(r.En, @"\barticle (no\b|number)", RegexOptions.IgnoreCase)).Select(r => r.Key));
        Assert.Empty(ShopStrings.All.Where(r => Regex.IsMatch(r.En, @"(^|“)Own ")).Select(r => r.Key));
        // The help names the carrier choice exactly as the drop-down does, in typographic quotes.
        Assert.Contains("„" + De("set.carrierCustom").Replace(" (siehe unten)", "") + "“", De("set.trackingUrlHelp"));
        Assert.Contains("“" + En("set.carrierCustom").Replace(" (see below)", "") + "”", En("set.trackingUrlHelp"));
    }

    [Fact]
    public void The_examples_of_the_number_ranges_name_the_real_defaults()
    {
        var defaults = new ShopConfig();
        foreach (var text in new[] { De("set.invoicePrefixHelp"), En("set.invoicePrefixHelp") }) Assert.Contains(defaults.InvoicePrefix, text);
        foreach (var text in new[] { De("set.creditPrefixHelp"), En("set.creditPrefixHelp") }) Assert.Contains(defaults.CreditPrefix, text);
    }

    [Fact]
    public void Rows_nobody_shows_are_gone()
    {
        var have = ShopStrings.All.Select(r => r.Key).ToHashSet();
        foreach (var key in new[]
        {
            "shop.adm.actions", "shop.adm.categoriesHelp", "shop.adm.cpHelp", "shop.adm.cust.overview", "shop.adm.customersHelp", "shop.adm.finish", "shop.adm.onSale", "shop.adm.productCount",
            "shop.adm.products0", "shop.adm.removeCategory", "shop.adm.var.listTitle", "shop.adm.variantsHelp", "shop.adm.variantsLabel", "shop.acc.date", "shop.acc.noOrders", "shop.acc.order",
            "shop.acc.status", "shop.link.seller", "shop.link.checkout", "shop.link.downloads", "shop.link.look", "shop.link.menu", "shop.defaultRate", "set.menuShop", "set.menuShopHelp",
            "set.menuIcons", "set.menuIconsHelp"
        }) Assert.DoesNotContain(key, have);
    }

    [Fact]
    public async Task The_checkout_accepts_the_terms_and_takes_note_of_the_withdrawal_policy_and_the_privacy_policy()
    {
        await _shop.AddProductAsync("Texte Zustimmung", 1200);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "texte-zustimmung");
        var page = WebUtility.HtmlDecode(await c.GetStringAsync("/shop/checkout"));
        var consent = Regex.Match(page, "<label class=\"shop-check shop-confirm\"><input type=\"checkbox\" name=\"terms\"[^>]*> <span>(.*?)</span></label>", RegexOptions.Singleline);
        Assert.True(consent.Success, "the consent box is missing");
        var text = consent.Groups[1].Value;
        // The terms first, accepted; then the two texts that are only taken note of — each still a link.
        Assert.Matches("^Ich habe die <a href=\"/agb\"[^>]*>AGB</a> gelesen und akzeptiere sie\\. Die <a href=\"/widerruf\"[^>]*>Widerrufsbelehrung</a> und die <a href=\"/datenschutz\"[^>]*>Datenschutzerklärung</a> habe ich zur Kenntnis genommen\\.$", text);

        var refused = await _shop.CheckoutAsync(c, email: "zustimmung@example.org", terms: false);
        Assert.Equal((HttpStatusCode)422, refused.StatusCode);
        Assert.Contains(De("shop.err.terms"), WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Contains("I have read and accept the {0}. I have taken note of the {1} and the {2}.", En("shop.termsAccept"));
    }

    [Fact]
    public async Task An_order_cancelled_for_want_of_payment_says_so_in_the_back_office()
    {
        await _shop.AddProductAsync("Texte Frist", 900);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "texte-frist");
        var number = ShopApp.NumberOf(await _shop.CheckoutAsync(c, email: "frist@example.org"));
        var order = (await _shop.OrderAsync(number))!;
        // What the job does when the bank transfer's period has run out (ShopEvents) and what Stripe's expired session does: reason "expired".
        Assert.True(await _shop.WithContextAsync((ctx, _) => ShopOrders.CancelAsync(ctx, ShopConfig.From(ctx.Settings), order.Id, "expired", "system", "Zahlungsfrist abgelaufen", notifyCustomer: false)));
        var admin = WebUtility.HtmlDecode(await (await _shop.AdminAsync()).GetStringAsync($"/admin/p/shop/orders/{order.Id}"));
        Assert.Contains("Storniert (nicht rechtzeitig bezahlt)", admin);
        Assert.Equal("not paid in time", En("shop.cancel.expired"));
    }
}
