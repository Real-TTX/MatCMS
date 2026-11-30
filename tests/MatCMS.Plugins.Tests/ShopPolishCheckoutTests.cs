using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Plugin.Shop;
using MatCMS.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

// The polish of the checkout: one order per cart, the total the buyer saw, the member's own address, variants and limits, the cart's estimate,
// coupons that save nothing, payments reported by other plugins, reminders, and the payment providers' late and repeated answers.
// Every class here sets something process-wide (the payment stand-ins, the reminder mail) or races requests, so they run on their own.

[CollectionDefinition("shop-polish-checkout", DisableParallelization = true)]
public sealed class ShopPolishCheckoutCollection;

[Collection("shop-polish-checkout")]
public class ShopPolishCheckoutTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishCheckoutTests(AppFactory app) { _app = app; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }

    public async Task InitializeAsync()
    {
        _shop = await ShopApp.StartAsync(_app, new Dictionary<string, string> { ["cart.remind.enabled"] = "true", ["cart.remind.hours"] = "24" });
        ShopCoupons.ResetAttempts();
    }

    public Task DisposeAsync() { ShopReminders.MailSender = null; return Task.CompletedTask; }

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string Slug(string title) => MatCMS.Pages.Admin.Pages.IndexModel.Slugify(title);
    private static string Unique(string stem) => $"{stem}-{Guid.NewGuid():N}"[..(stem.Length + 9)];

    private Task<long> OrderCountAsync(string email) => _shop.WithContextAsync(async (_, s) => (await s.OrdersAsync(search: email)).Total);

    // ---- K3: one cart, one order ---------------------------------------------------------------------------

    [Fact]
    public async Task A_double_click_on_place_order_makes_one_order_from_one_cart()
    {
        var pid = await _shop.AddProductAsync("Doppel Klick Vase", 1500, trackStock: true, stock: 10);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "doppel-klick-vase");
        var page = await c.GetStringAsync("/shop/checkout");
        var email = Unique("doppel") + "@example.org";
        var form = ShopApp.CheckoutForm(AppFactory.Token(page)!, email: email);
        MatCMS.Services.Plugins.PluginPostLimiter.Reset();

        // The same form, from the same browser, several times at once — what an impatient double (or triple) click sends.
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => c.PostAsync("/shop/checkout", new FormUrlEncodedContent(form)))));

        Assert.DoesNotContain(results, r => (int)r.StatusCode >= 500);
        Assert.Equal(1, await OrderCountAsync(email));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.StartsWith("/shop/order/", StringComparison.Ordinal));
        // The others find the cart taken and are sent to it — never a second order.
        Assert.All(results.Where(r => !(r.Headers.Location?.OriginalString ?? "").StartsWith("/shop/order/", StringComparison.Ordinal)),
            r => Assert.Equal("/shop/cart", r.Headers.Location?.OriginalString));
        Assert.Equal(9, (await _shop.ProductAsync(pid)).Stock);
    }

    // ---- K7: a member orders under their own address ------------------------------------------------------

    [Fact]
    public async Task A_signed_in_customer_orders_under_the_accounts_address_whatever_the_form_says()
    {
        var email = Unique("konto") + "@example.org";
        using (var scope = _app.Services.CreateScope())
        {
            var (status, _) = await scope.ServiceProvider.GetRequiredService<MemberService>().CreateAsync(email, "correct horse", "Konto Kundin");
            Assert.Equal(MemberService.CreateStatus.Created, status);
        }
        var c = _app.Browser();
        var login = await c.GetStringAsync("/anmelden");
        Assert.Equal(HttpStatusCode.Redirect, (await c.PostAsync("/anmelden", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = email, ["password"] = "correct horse", ["__RequestVerificationToken"] = AppFactory.Token(login)!
        }))).StatusCode);

        await _shop.AddProductAsync("Konto Teller", 1200);
        await _shop.AddToCartAsync(c, "konto-teller");
        var res = await _shop.CheckoutAsync(c, email: "jemand.anders@example.org");
        var order = (await _shop.OrderAsync(ShopApp.NumberOf(res)))!;
        Assert.Equal(email, order.Email);
        Assert.Equal(0, await OrderCountAsync("jemand.anders@example.org"));
    }

    // ---- K8: the total the buyer saw ----------------------------------------------------------------------

    private static long SeenTotal(string html)
    {
        var m = Regex.Match(html, "name=\"seen_total\" value=\"(\\d+)\"");
        Assert.True(m.Success, "the checkout form carries no seen_total");
        return long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task An_order_is_not_placed_at_a_total_the_buyer_did_not_see()
    {
        var id = await _shop.AddProductAsync("Gesehen Krug", 2000);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "gesehen-krug");
        var page = await c.GetStringAsync("/shop/checkout");
        Assert.Equal(2490, SeenTotal(page));                                                // 20,00 + 4,90
        var email = Unique("gesehen") + "@example.org";

        // The price changes while the form is open.
        await _shop.WithContextAsync(async (_, s) => await s.SaveProductAsync((await s.ProductAsync(id))! with { PriceCents = 3000 }));
        var form = ShopApp.CheckoutForm(AppFactory.Token(page)!, email: email, extra: new Dictionary<string, string> { ["seen_total"] = SeenTotal(page).ToString(CultureInfo.InvariantCulture) });
        var refused = await c.PostAsync("/shop/checkout", new FormUrlEncodedContent(form));
        Assert.Equal((HttpStatusCode)422, refused.StatusCode);
        var html = Decode(await refused.Content.ReadAsStringAsync());
        Assert.Contains("Gesamtbetrag hat sich geändert", html);
        Assert.Contains("34,90 €", html);
        Assert.Equal(0, await OrderCountAsync(email));

        // The page that came back shows — and carries — the new total; sent again, the order is placed at it.
        Assert.Equal(3490, SeenTotal(html));
        form["seen_total"] = "3490";
        var placed = await c.PostAsync("/shop/checkout", new FormUrlEncodedContent(form));
        Assert.Equal(3490, (await _shop.OrderAsync(ShopApp.NumberOf(placed)))!.TotalCents);
    }

    // ---- K9 / K10: variants and the maximum per order --------------------------------------------------------

    [Fact]
    public async Task A_line_whose_variants_were_all_switched_off_is_removed_not_sold_as_the_plain_product()
    {
        var pid = await _shop.AddProductAsync("Aus Variante Mütze", 1500, variants: new[] { ("Rot", 0L, (long?)null), ("Blau", 0L, (long?)null) });
        var variants = await _shop.WithContextAsync((_, s) => s.VariantsAsync(pid));
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, Slug("Aus Variante Mütze"), 1, variants.First(v => v.Name == "Rot").Id);
        await _shop.WithContextAsync(async (_, s) => { foreach (var v in variants) await s.SaveVariantAsync(v with { Active = false }); });

        Assert.Equal("/shop/cart", (await c.GetAsync("/shop/checkout")).Headers.Location?.OriginalString);
        var cart = Decode(await c.GetStringAsync("/shop/cart"));
        Assert.Contains("gibt es nicht mehr", cart);
        Assert.Contains("shop-cart-empty", cart);
    }

    [Fact]
    public async Task The_maximum_per_order_counts_all_variants_of_a_product_together()
    {
        var pid = await _shop.AddProductAsync("Max Variante Socke", 500, variants: new[] { ("S", 0L, (long?)null), ("M", 0L, (long?)null), ("L", 0L, (long?)null) });
        await _shop.WithContextAsync(async (_, s) => await s.SaveProductAsync((await s.ProductAsync(pid))! with { MaxPerOrder = 2 }));
        var variants = await _shop.WithContextAsync((_, s) => s.VariantsAsync(pid));
        var c = _app.Browser();
        foreach (var v in variants) await _shop.AddToCartAsync(c, Slug("Max Variante Socke"), 2, v.Id);

        Assert.Contains("höchstens 2", Decode(await c.GetStringAsync("/shop/cart")));
        var order = (await _shop.OrderAsync(ShopApp.NumberOf(await _shop.CheckoutAsync(c))))!;
        Assert.Equal(2, (await _shop.ItemsAsync(order.Id)).Sum(i => i.Qty));
    }

    // ---- K11: the cart's shipping estimate -------------------------------------------------------------------

    private static string EstimateTotal(string html) => Regex.Match(html, "class=\"shop-est-total\"><span>[^<]*</span><strong>([^<]+)</strong>").Groups[1].Value;

    [Fact]
    public async Task The_estimate_shows_the_delivery_the_checkout_preselects_and_promises_no_free_shipping_for_a_collection()
    {
        var pickup = await _shop.WithContextAsync((_, s) => s.SaveRateAsync(new ShippingRate { Name = "Abholung Laden", Countries = "*", PriceCents = 0, Pickup = true }));
        try
        {
            await _shop.AddProductAsync("Schätz Tasse", 1000);
            var c = _app.Browser();
            await _shop.AddToCartAsync(c, Slug("Schätz Tasse"));
            var cart = Decode(await c.GetStringAsync("/shop/cart"));
            Assert.Equal("14,90 €", EstimateTotal(cart));                                    // the delivery the checkout preselects, not the free collection
            Assert.Contains("Noch 40,00 € bis zum kostenlosen Versand", cart);
            var checkout = Decode(await c.GetStringAsync("/shop/checkout"));
            Assert.Equal(1490, SeenTotal(checkout));

            var abholId = await _shop.AddProductAsync("Schätz Schrank", 1000);
            await _shop.WithContextAsync(async (_, s) => await s.SaveProductAsync((await s.ProductAsync(abholId))! with { PickupOnly = true }));
            var d = _app.Browser();
            await _shop.AddToCartAsync(d, Slug("Schätz Schrank"));
            var collected = Decode(await d.GetStringAsync("/shop/cart"));
            Assert.Equal("10,00 €", EstimateTotal(collected));
            Assert.DoesNotContain("bis zum kostenlosen Versand", collected);               // nothing is shipped, so nothing becomes free
        }
        finally { await _shop.WithContextAsync((_, s) => s.DeleteRateAsync(pickup)); }
    }

    // ---- K12: a free-shipping coupon that saves nothing ----------------------------------------------------

    [Fact]
    public async Task A_free_shipping_coupon_is_refused_for_a_collection_and_not_used_up_when_shipping_is_free_anyway()
    {
        ShopCoupons.ResetAttempts();
        await _shop.AddCouponAsync("PORTONULL", CouponKind.Shipping, 0, x => x with { MaxUses = 1 });

        var abholId = await _shop.AddProductAsync("Porto Abhol Kiste", 3000);
        await _shop.WithContextAsync(async (_, s) => await s.SaveProductAsync((await s.ProductAsync(abholId))! with { PickupOnly = true }));
        var a = _app.Browser();
        await _shop.AddToCartAsync(a, "porto-abhol-kiste");
        Assert.Contains("wird abgeholt", await _shop.ApplyCouponAsync(a, "PORTONULL"));

        // Over the free-shipping threshold (50,00 €) the delivery costs nothing: the coupon is accepted, but it saves nothing and is not used up.
        await _shop.AddProductAsync("Porto Frei Kiste", 6000);
        var b = _app.Browser();
        await _shop.AddToCartAsync(b, "porto-frei-kiste");
        await _shop.ApplyCouponAsync(b, "PORTONULL");
        var order = (await _shop.OrderAsync(ShopApp.NumberOf(await _shop.CheckoutAsync(b, email: Unique("porto") + "@example.org"))))!;
        Assert.Equal(6000, order.TotalCents);
        Assert.Equal("", order.CouponCode);
        Assert.Equal(0, (await _shop.CouponAsync("PORTONULL")).Used);
    }

    // ---- K14: a payment another plugin reports ---------------------------------------------------------------

    [Fact]
    public async Task A_reported_external_payment_pays_only_an_external_order_of_that_amount()
    {
        await _shop.AddProductAsync("Extern Lampe", 2000);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "extern-lampe");
        var bank = (await _shop.OrderAsync(ShopApp.NumberOf(await _shop.CheckoutAsync(c, email: Unique("extern") + "@example.org"))))!;
        Assert.Equal(Payments.Bank, bank.PaymentProvider);

        // Another plugin cannot mark a transfer the operator is waiting for as paid.
        await _shop.WithContextAsync((ctx, _) => ShopEvents.ExternalPaidAsync(ctx, new JsonObject { ["order"] = bank.Number, ["ref"] = "x-1" }));
        Assert.Equal(OrderStatus.AwaitingPayment, (await _shop.OrderAsync(bank.Number))!.Status);

        // An order paid through another plugin's method: the wrong amount is refused (and written down), the right one pays it.
        await _shop.WithContextAsync(async (_, s) => await s.UpdateOrderAsync(bank.Id, new Dictionary<string, object?> { ["payment_provider"] = "external" }));
        await _shop.WithContextAsync((ctx, _) => ShopEvents.ExternalPaidAsync(ctx, new JsonObject { ["order"] = bank.Number, ["total"] = 100, ["currency"] = "EUR" }));
        Assert.Equal(OrderStatus.AwaitingPayment, (await _shop.OrderAsync(bank.Number))!.Status);
        Assert.Contains(await _shop.EventsAsync(bank.Id), e => e.Kind == "warning" && e.Text.Contains("nicht als bezahlt"));
        await _shop.WithContextAsync((ctx, _) => ShopEvents.ExternalPaidAsync(ctx, new JsonObject { ["order"] = bank.Number, ["total"] = bank.TotalCents, ["currency"] = "usd" }));
        Assert.Equal(OrderStatus.AwaitingPayment, (await _shop.OrderAsync(bank.Number))!.Status);
        await _shop.WithContextAsync((ctx, _) => ShopEvents.ExternalPaidAsync(ctx, new JsonObject { ["order"] = bank.Number, ["total"] = bank.TotalCents, ["currency"] = "eur", ["ref"] = "x-2" }));
        Assert.Equal(OrderStatus.Paid, (await _shop.OrderAsync(bank.Number))!.Status);
    }

    // ---- K5: reminders beyond the first page ------------------------------------------------------------------

    [Fact]
    public async Task A_due_reminder_is_sent_even_when_many_carts_were_reminded_before()
    {
        var pid = await _shop.AddProductAsync("Erinnerung Viele", 1000);
        var now = DateTime.UtcNow;
        await _shop.WithContextAsync(async (ctx, _) =>
        {
            var t = ctx.Data.Table("carts");
            var items = ShopStore.LinesJson(new[] { new CartLine(pid, 0, 1) });
            Dictionary<string, object?> Row(string email, DateTime? reminded) => new()
            {
                ["token"] = ShopOrders.NewToken(), ["member_id"] = 0L, ["items"] = items, ["email"] = email, ["remind"] = true, ["restore_key"] = ShopStore.NewRestoreKey(),
                ["reminded"] = reminded, ["updated"] = now.AddHours(-30), ["expires"] = now.AddDays(20)
            };
            for (var i = 0; i < 30; i++) await t.InsertAsync(Row($"schon{i}@example.org", now.AddHours(-2)));
            await t.InsertAsync(Row("faellig@example.org", null));
        });

        var sent = new List<string>();
        ShopReminders.MailSender = (to, _, _) => { lock (sent) sent.Add(to); return Task.FromResult(new MailResult(true, null)); };
        await _shop.WithContextAsync(async (ctx, store) => await ShopReminders.RunAsync(ctx, ShopConfig.From(ctx.Settings), store, DateTime.UtcNow, default));
        Assert.Contains("faellig@example.org", sent);
        Assert.DoesNotContain(sent, s => s.StartsWith("schon", StringComparison.Ordinal));
    }
}

/// <summary>The estimate with VAT by country of delivery and a coupon: the same chain as the checkout (tax for the country, then the coupon, then shipping).</summary>
[Collection("shop-polish-checkout")]
public class ShopPolishCheckoutOssTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishCheckoutOssTests(AppFactory app) { _app = app; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }
    public async Task InitializeAsync() { _shop = await ShopApp.StartAsync(_app, new Dictionary<string, string> { [Keys.TaxMode] = "oss" }); ShopCoupons.ResetAttempts(); }
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task The_estimate_for_an_export_with_a_coupon_is_the_total_the_order_is_placed_at()
    {
        await _shop.AddRateAsync("Schweiz Paket", "CH", 1000);
        await _shop.AddProductAsync("Export Uhr", 11900);
        await _shop.AddCouponAsync("EXPORT10", value: 1000);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "export-uhr");
        await _shop.ApplyCouponAsync(c, "EXPORT10");

        var estimate = WebUtility.HtmlDecode(await c.GetStringAsync("/shop/cart?ship=CH"));
        var order = (await _shop.OrderAsync(ShopApp.NumberOf(await _shop.CheckoutAsync(c, country: "CH"))))!;
        Assert.Equal(9840, order.TotalCents);                                                // 100,00 net − 10 % + 8,40 net shipping
        Assert.Contains(Money.Format(order.TotalCents, "EUR", "de"), Regex.Match(estimate, "class=\"shop-est-total\"><span>[^<]*</span><strong>([^<]+)</strong>").Groups[1].Value);
    }
}

/// <summary>Stripe's late answers: the old session of an order that is paid again, a payment that settles later.</summary>
[Collection("shop-polish-checkout")]
public class ShopPolishCheckoutStripeTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishCheckoutStripeTests(AppFactory app) { _app = app; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }

    public async Task InitializeAsync()
    {
        _shop = await ShopApp.StartAsync(_app, stripe: true);
        StripeClient.HandlerFactory = () => _shop.Stripe;
    }

    public Task DisposeAsync() { StripeClient.HandlerFactory = null; return Task.CompletedTask; }

    private async Task<(Order Order, string Session, HttpClient Visitor)> OrderViaStripeAsync(string title, long price)
    {
        await _shop.AddProductAsync(title, price, trackStock: true, stock: 5);
        var visitor = _app.Browser();
        await _shop.AddToCartAsync(visitor, MatCMS.Pages.Admin.Pages.IndexModel.Slugify(title));
        var res = await _shop.CheckoutAsync(visitor, pay: "stripe");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var session = res.Headers.Location!.OriginalString.Split('/').Last();
        var number = _shop.Stripe.Calls.Last(c => c.Path == "/v1/checkout/sessions" && c.Method == HttpMethod.Post).Form["client_reference_id"];
        return ((await _shop.OrderAsync(number))!, session, visitor);
    }

    [Fact]
    public async Task The_expiry_of_the_old_session_does_not_cancel_an_order_that_is_being_paid_again()
    {
        var (order, oldSession, c) = await OrderViaStripeAsync("Alt Sitzung Buch", 1900);
        _shop.Stripe.Sessions[oldSession] = new JsonObject { ["id"] = oldSession, ["status"] = "open", ["payment_status"] = "unpaid" };
        var page = await c.GetStringAsync($"/shop/order/{order.Number}?t={order.AccessToken}&cancelled=1");
        var retry = await c.PostAsync($"/shop/order/{order.Number}?t={order.AccessToken}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = AppFactory.Token(page)!, ["action"] = "retry" }));
        Assert.Equal(HttpStatusCode.Redirect, retry.StatusCode);
        var newSession = (await _shop.OrderAsync(order.Number))!.PaymentRef;
        Assert.NotEqual(oldSession, newSession);

        // Stripe reports that the session the shop closed itself has expired — while the customer pays the new one.
        await _shop.WebhookAsync(_app.Browser(), "checkout.session.expired", new JsonObject { ["id"] = oldSession, ["client_reference_id"] = order.Number });
        await _shop.WebhookAsync(_app.Browser(), "checkout.session.async_payment_failed", new JsonObject { ["id"] = oldSession, ["client_reference_id"] = order.Number, ["payment_status"] = "unpaid" });
        Assert.Equal(OrderStatus.AwaitingPayment, (await _shop.OrderAsync(order.Number))!.Status);

        // The old session's "expired" can also overtake the new session's creation: the order has let go of the old one before closing it, so it holds no
        // session at that moment — and is not ended by it either.
        await _shop.WithContextAsync(async (_, s) => await s.UpdateOrderAsync(order.Id, new Dictionary<string, object?> { ["payment_ref"] = "" }));
        await _shop.WebhookAsync(_app.Browser(), "checkout.session.expired", new JsonObject { ["id"] = oldSession, ["client_reference_id"] = order.Number });
        Assert.Equal(OrderStatus.AwaitingPayment, (await _shop.OrderAsync(order.Number))!.Status);
        await _shop.WithContextAsync(async (_, s) => await s.UpdateOrderAsync(order.Id, new Dictionary<string, object?> { ["payment_ref"] = newSession }));

        // The new session's own expiry still cancels it.
        await _shop.WebhookAsync(_app.Browser(), "checkout.session.expired", new JsonObject { ["id"] = newSession, ["client_reference_id"] = order.Number });
        Assert.Equal(OrderStatus.Cancelled, (await _shop.OrderAsync(order.Number))!.Status);
    }

    [Fact]
    public async Task A_payment_that_settles_later_is_held_once_and_runs_out_after_its_time()
    {
        var (order, session, _) = await OrderViaStripeAsync("Lastschrift Einmal", 2500);
        await _shop.WithContextAsync(async (_, s) => await s.UpdateOrderAsync(order.Id, new Dictionary<string, object?> { ["created"] = DateTime.UtcNow.AddMinutes(-20) }));
        _shop.Stripe.Sessions[session] = ShopApp.PaidSession(session, order, status: "unpaid");

        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        var held = (await _shop.OrderAsync(order.Number))!;
        Assert.True(held.ReservedUntilUtc > DateTime.UtcNow.AddDays(6));
        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        Assert.Equal(held.ReservedUntilUtc, (await _shop.OrderAsync(order.Number))!.ReservedUntilUtc);   // not pushed on with every run of the job
        Assert.Single((await _shop.EventsAsync(order.Id)).Where(e => e.Kind == "payment" && e.Text.Contains("noch nicht da")));

        // The hold runs out: the job cancels the order (a payment that still comes would revive it).
        await _shop.WithContextAsync(async (_, s) => await s.UpdateOrderAsync(order.Id, new Dictionary<string, object?> { ["reserved_until"] = DateTime.UtcNow.AddMinutes(-1) }));
        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        Assert.Equal(OrderStatus.Cancelled, (await _shop.OrderAsync(order.Number))!.Status);
    }

    [Fact]
    public async Task A_debit_the_job_finds_only_when_the_time_ran_out_is_held_not_cancelled()
    {
        var (order, session, _) = await OrderViaStripeAsync("Lastschrift Fristende", 2500);
        // The customer paid by debit, the notification got lost, and the half hour ran out before the job asked Stripe.
        _shop.Stripe.Sessions[session] = ShopApp.PaidSession(session, order, status: "unpaid", intent: "pi_fristende");
        await _shop.WithContextAsync(async (_, s) => await s.UpdateOrderAsync(order.Id, new Dictionary<string, object?> { ["reserved_until"] = DateTime.UtcNow.AddMinutes(-1) }));

        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        var held = (await _shop.OrderAsync(order.Number))!;
        Assert.Equal(OrderStatus.AwaitingPayment, held.Status);                                // the hold the check just wrote stands
        Assert.True(held.ReservedUntilUtc > DateTime.UtcNow.AddDays(6));
    }
}

/// <summary>PayPal's repeated answers: a pending capture, and the capture of a PayPal order made when the customer paid again.</summary>
[Collection("shop-polish-checkout")]
public class ShopPolishCheckoutPayPalTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishCheckoutPayPalTests(AppFactory app) { _app = app; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }

    public async Task InitializeAsync()
    {
        _shop = await ShopApp.StartAsync(_app, paypal: true);
        PayPalClient.HandlerFactory = () => _shop.PayPal;
        PayPalClient.ForgetTokens();
        _shop.PayPal.FailCaptureWith = null; _shop.PayPal.CaptureStatus = "COMPLETED";
    }

    public Task DisposeAsync() { PayPalClient.HandlerFactory = null; _shop.PayPal.CaptureStatus = "COMPLETED"; return Task.CompletedTask; }

    private async Task<(Order Order, string PayPalId, HttpClient Visitor)> OrderViaPayPalAsync(string title, long price)
    {
        await _shop.AddProductAsync(title, price);
        var visitor = _app.Browser();
        await _shop.AddToCartAsync(visitor, MatCMS.Pages.Admin.Pages.IndexModel.Slugify(title));
        var res = await _shop.CheckoutAsync(visitor, pay: "paypal");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var loc = res.Headers.Location!.OriginalString;
        var id = loc[(loc.IndexOf("token=", StringComparison.Ordinal) + 6)..];
        var create = _shop.PayPal.Calls.Last(c => c.Path == "/v2/checkout/orders" && c.Method == HttpMethod.Post);
        return ((await _shop.OrderAsync(create.Json!["purchase_units"]![0]!["custom_id"]!.GetValue<string>()))!, id, visitor);
    }

    [Fact]
    public async Task A_pending_capture_holds_the_goods_once_and_not_again_with_every_check()
    {
        var (order, id, _) = await OrderViaPayPalAsync("PayPal Später Geld", 1900);
        _shop.PayPal.Approve(id);
        _shop.PayPal.CaptureStatus = "PENDING";
        await _shop.WithContextAsync(async (_, s) => await s.UpdateOrderAsync(order.Id, new Dictionary<string, object?> { ["created"] = DateTime.UtcNow.AddMinutes(-20) }));

        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        var held = (await _shop.OrderAsync(order.Number))!;
        Assert.Equal(OrderStatus.AwaitingPayment, held.Status);
        Assert.True(held.ReservedUntilUtc > DateTime.UtcNow.AddDays(6));
        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        await _shop.WithContextAsync((ctx, _) => ShopEvents.MaintenanceAsync(ctx, CancellationToken.None));
        Assert.Equal(held.ReservedUntilUtc, (await _shop.OrderAsync(order.Number))!.ReservedUntilUtc);
        Assert.Single((await _shop.EventsAsync(order.Id)).Where(e => e.Kind == "payment" && e.Text.Contains("noch nicht da")));
    }

    [Fact]
    public async Task The_capture_of_a_new_paypal_order_does_not_reuse_the_first_captures_key()
    {
        var (order, first, c) = await OrderViaPayPalAsync("PayPal Zweiter Versuch", 1500);
        _shop.PayPal.Approve(first);
        _shop.PayPal.FailCaptureWith = "Instrument declined.";
        await c.GetStringAsync($"/shop/order/{order.Number}?t={order.AccessToken}&paypal=1");
        _shop.PayPal.FailCaptureWith = null;
        _shop.PayPal.Orders[first].Status = "PAYER_ACTION_REQUIRED";

        var page = await c.GetStringAsync($"/shop/order/{order.Number}?t={order.AccessToken}");
        var retry = await c.PostAsync($"/shop/order/{order.Number}?t={order.AccessToken}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = AppFactory.Token(page)!, ["action"] = "retry" }));
        Assert.Equal(HttpStatusCode.Redirect, retry.StatusCode);
        var second = (await _shop.OrderAsync(order.Number))!.PaymentRef;
        Assert.NotEqual(first, second);
        _shop.PayPal.Approve(second);
        await c.GetStringAsync($"/shop/order/{order.Number}?t={order.AccessToken}&paypal=1");
        Assert.Equal(OrderStatus.Paid, (await _shop.OrderAsync(order.Number))!.Status);

        var keys = _shop.PayPal.Calls.Where(x => x.Path.EndsWith("/capture", StringComparison.Ordinal) && (x.Path.Contains(first) || x.Path.Contains(second)))
            .Select(x => (x.Path, Key: x.Headers["PayPal-Request-Id"])).ToList();
        Assert.Equal("capture-" + first, keys.First(k => k.Path.Contains(first)).Key);
        Assert.Equal("capture-" + second, keys.First(k => k.Path.Contains(second)).Key);   // PayPal would answer a repeated key from the first, failed attempt
    }
}
