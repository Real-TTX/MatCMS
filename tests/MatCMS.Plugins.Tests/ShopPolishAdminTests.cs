using System.Net;
using System.Text.RegularExpressions;
using MatCMS.Plugin.Shop;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The back office's polish: refunds that are never "everything" by accident nor counted twice, products in orders that are switched off instead of deleted, a late bank
/// transfer that can still be marked paid, mails that fit the order, the whole list of open orders, article numbers that stay unique, and the smaller things around them.</summary>
public class ShopPolishAdminTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishAdminTests(AppFactory app) { _app = app; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }
    public async Task InitializeAsync() => _shop = await ShopApp.StartAsync(_app);
    public Task DisposeAsync() => Task.CompletedTask;

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    /// <summary>A bank-transfer order of one product, placed through the real checkout.</summary>
    private async Task<Order> PlaceAsync(string slug, int qty = 1)
    {
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, slug, qty);
        return (await _shop.OrderAsync(ShopApp.NumberOf(await _shop.CheckoutAsync(c))))!;
    }

    private async Task<Order> FreshAsync(Order o) => (await _shop.OrderAsync(o.Number))!;

    // ---- refunds ----------------------------------------------------------------------------------------

    [Fact]
    public async Task An_empty_or_unreadable_refund_amount_is_refused_never_read_as_everything()
    {
        await _shop.AddProductAsync("Pol Erstattung Leer", 2000);
        var order = await PlaceAsync("pol-erstattung-leer");
        var admin = await _shop.AdminAsync();
        await _shop.AdminActionAsync(admin, order.Id, "paid");

        foreach (var amount in new[] { "", "   ", "abc" })
        {
            var res = await _shop.AdminActionAsync(admin, order.Id, "refund", new Dictionary<string, string> { ["amount"] = amount });
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal(0, (await FreshAsync(order)).RefundedCents);
        }
        Assert.Contains("Der Betrag muss zwischen 0,01 und", Decode(await admin.GetStringAsync($"/admin/p/shop/orders/{order.Id}")));

        await _shop.AdminActionAsync(admin, order.Id, "refund", new Dictionary<string, string> { ["amount"] = "5,00" });
        Assert.Equal(500, (await FreshAsync(order)).RefundedCents);
    }

    [Fact]
    public async Task A_refund_form_sent_twice_refunds_once_and_a_form_without_the_field_works_as_before()
    {
        await _shop.AddProductAsync("Pol Erstattung Doppelt", 3000);
        var order = await PlaceAsync("pol-erstattung-doppelt");
        var admin = await _shop.AdminAsync();
        await _shop.AdminActionAsync(admin, order.Id, "paid");

        // The form carries what was refunded when it was drawn.
        Assert.Contains("name=\"refunded\" value=\"0\"", await admin.GetStringAsync($"/admin/p/shop/orders/{order.Id}"));
        var form = new Dictionary<string, string> { ["amount"] = "4,00", ["refunded"] = "0" };
        await _shop.AdminActionAsync(admin, order.Id, "refund", form);
        Assert.Equal(400, (await FreshAsync(order)).RefundedCents);
        var again = await _shop.AdminActionAsync(admin, order.Id, "refund", form);              // the second click: the form still says 0
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Equal(400, (await FreshAsync(order)).RefundedCents);
        Assert.Contains("Seit dem Öffnen der Seite wurde schon erstattet", Decode(await admin.GetStringAsync($"/admin/p/shop/orders/{order.Id}")));
        Assert.Single(await _shop.EventsAsync(order.Id), e => e.Kind == "refund");

        // The fresh form goes through; a form from before the field existed too.
        Assert.Contains("name=\"refunded\" value=\"400\"", await admin.GetStringAsync($"/admin/p/shop/orders/{order.Id}"));
        await _shop.AdminActionAsync(admin, order.Id, "refund", new Dictionary<string, string> { ["amount"] = "1,00", ["refunded"] = "400" });
        Assert.Equal(500, (await FreshAsync(order)).RefundedCents);
        await _shop.AdminActionAsync(admin, order.Id, "refund", new Dictionary<string, string> { ["amount"] = "1,00" });
        Assert.Equal(600, (await FreshAsync(order)).RefundedCents);
        // A damaged field is refused too.
        await _shop.AdminActionAsync(admin, order.Id, "refund", new Dictionary<string, string> { ["amount"] = "1,00", ["refunded"] = "x" });
        Assert.Equal(600, (await FreshAsync(order)).RefundedCents);
    }

    // ---- products ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Deleting_a_product_that_was_ordered_switches_it_off_and_keeps_its_variants_and_files_one_never_ordered_is_deleted()
    {
        var ordered = await _shop.AddProductAsync("Pol Bestellt", 1500, variants: ("Rot", 0, null));
        var file = await _shop.WithContextAsync((_, store) => store.AddFileAsync(new ProductFile { ProductId = ordered, FileName = "anleitung.pdf", StorageName = $"products/{ordered}/x-anleitung.pdf", Size = 10 }));
        var unordered = await _shop.AddProductAsync("Pol Nie Bestellt", 1500);
        var c = _app.Browser();
        var variant = (await _shop.WithContextAsync((_, store) => store.VariantsAsync(ordered, true))).Single();
        await _shop.AddToCartAsync(c, "pol-bestellt", 1, variant.Id);
        ShopApp.NumberOf(await _shop.CheckoutAsync(c));

        var admin = await _shop.AdminAsync();
        async Task<HttpResponseMessage> Delete(long id)
        {
            var list = await admin.GetStringAsync("/admin/p/shop/products");
            return await admin.PostAsync("/admin/p/shop/products", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = AppFactory.Token(list)!, ["action"] = "delete", ["id"] = id.ToString() }));
        }

        Assert.Equal(HttpStatusCode.Redirect, (await Delete(ordered)).StatusCode);
        var kept = await _shop.ProductAsync(ordered);
        Assert.NotNull(kept);
        Assert.False(kept.Active);
        Assert.Single(await _shop.WithContextAsync((_, store) => store.VariantsAsync(ordered, false)));
        Assert.Contains(await _shop.WithContextAsync((_, store) => store.FilesOfProductAsync(ordered)), f => f.Id == file);
        Assert.Contains("„Pol Bestellt“ steht in Bestellungen und wurde deshalb deaktiviert statt gelöscht.", Decode(await admin.GetStringAsync("/admin/p/shop/products")));
        Assert.Equal(HttpStatusCode.NotFound, (await _app.Browser().GetAsync("/shop/pol-bestellt")).StatusCode);   // off the shop all the same

        Assert.Equal(HttpStatusCode.Redirect, (await Delete(unordered)).StatusCode);
        Assert.Null(await _shop.WithContextAsync((_, store) => store.ProductAsync(unordered)));
    }

    private Dictionary<string, string> ProductForm(string token, string title, string sku, params (string Id, string Name, string Sku)[] variants)
    {
        var f = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["action"] = "save", ["title"] = title, ["slug"] = "", ["kind"] = "physical", ["price"] = "10,00", ["tax"] = "19", ["sku"] = sku,
            ["category"] = "", ["summary"] = "", ["description"] = "", ["image"] = "", ["gallery"] = "[]", ["stock"] = "0", ["weight"] = "0", ["max"] = "0", ["sort"] = "0", ["active"] = "true",
            ["variants.count"] = variants.Length.ToString()
        };
        for (var i = 0; i < variants.Length; i++)
        {
            f[$"variants.{i}.id"] = variants[i].Id; f[$"variants.{i}.name"] = variants[i].Name; f[$"variants.{i}.sku"] = variants[i].Sku;
            f[$"variants.{i}.delta"] = ""; f[$"variants.{i}.stock"] = "";
        }
        return f;
    }

    [Fact]
    public async Task An_article_number_another_product_or_variant_has_is_refused_an_existing_duplicate_does_not_block_saving()
    {
        var (owner, ownerVariant, dupA, dupB) = await _shop.WithContextAsync(async (_, store) =>
        {
            var p = await store.SaveProductAsync(new Product { Slug = "pol-sku-eins", Title = "Pol Sku Eins", PriceCents = 1000, Sku = "POL-1" });
            var v = await store.SaveVariantAsync(new Variant { ProductId = p, Name = "Blau", Sku = "POL-1-B" });
            var a = await store.SaveProductAsync(new Product { Slug = "pol-dup-a", Title = "Pol Dup A", PriceCents = 1000, Sku = "POL-DUP" });
            var b = await store.SaveProductAsync(new Product { Slug = "pol-dup-b", Title = "Pol Dup B", PriceCents = 1000, Sku = "POL-DUP" });
            return (p, v, a, b);
        });
        var admin = await _shop.AdminAsync();
        async Task<HttpResponseMessage> Save(long id, string title, string sku, params (string, string, string)[] variants)
        {
            var page = await admin.GetStringAsync($"/admin/p/shop/products/{id}");
            return await admin.PostAsync($"/admin/p/shop/products/{id}", new FormUrlEncodedContent(ProductForm(AppFactory.Token(page)!, title, sku, variants)));
        }

        // Another product's number, another product's variant's number, the same number twice in one form: refused, with the number named.
        foreach (var (sku, rows) in new[] { ("POL-1", Array.Empty<(string, string, string)>()), ("POL-NEU", new[] { ("", "Grün", "POL-1-B") }), ("POL-NEU", new[] { ("", "S", "POL-X"), ("", "M", "POL-X") }), ("POL-1-B", Array.Empty<(string, string, string)>()) })
        {
            var res = await Save(0, "Pol Sku Neu", sku, rows);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Matches("Die Artikelnummer „POL-[0-9A-Z-]+“ hat schon ein anderes Produkt oder eine andere Variante", Decode(await res.Content.ReadAsStringAsync()));
        }
        Assert.Null(await _shop.WithContextAsync((_, store) => store.ProductBySlugAsync("pol-sku-neu")));

        // A variant's number equal to its own product's: two articles under one number.
        var own = await Save(owner, "Pol Sku Eins", "POL-1", (ownerVariant.ToString(), "Blau", "POL-1"));
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);

        // Unchanged numbers save, even where the stored data already has a duplicate; a free number saves.
        Assert.Equal(HttpStatusCode.Redirect, (await Save(owner, "Pol Sku Eins", "POL-1", (ownerVariant.ToString(), "Blau", "POL-1-B"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Save(dupA, "Pol Dup A", "POL-DUP")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Save(dupB, "Pol Dup B", "POL-2", ("", "S", "POL-2-S"))).StatusCode);
        Assert.Equal("POL-2", (await _shop.ProductAsync(dupB)).Sku);
        Assert.Equal("POL-2-S", (await _shop.WithContextAsync((_, store) => store.VariantsAsync(dupB, true))).Single().Sku);

        // Numbers swapped between the product and its own variant in one form: no clash, the line that gives a number up is left out of the check.
        var dupBVariant = (await _shop.WithContextAsync((_, store) => store.VariantsAsync(dupB, true))).Single();
        Assert.Equal(HttpStatusCode.Redirect, (await Save(dupB, "Pol Dup B", "POL-2-S", (dupBVariant.Id.ToString(), "S", "POL-2"))).StatusCode);
        Assert.Equal("POL-2-S", (await _shop.ProductAsync(dupB)).Sku);
        Assert.Equal("POL-2", (await _shop.WithContextAsync((_, store) => store.VariantsAsync(dupB, true))).Single().Sku);
        // Another product's number stays refused all the same.
        Assert.Equal(HttpStatusCode.OK, (await Save(dupB, "Pol Dup B", "POL-1", (dupBVariant.Id.ToString(), "S", "POL-2"))).StatusCode);
    }

    [Fact]
    public async Task A_variant_that_would_cost_less_than_nothing_is_refused_in_the_product_form()
    {
        var admin = await _shop.AdminAsync();
        var page = await admin.GetStringAsync("/admin/p/shop/products/0");
        var form = ProductForm(AppFactory.Token(page)!, "Pol Unter Null", "POL-NULL", ("", "Ausstellungsstueck", "POL-NULL-A"));
        form["variants.0.delta"] = "-11,00";                                                     // the product costs 10,00
        var res = await admin.PostAsync("/admin/p/shop/products/0", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("käme die Variante „Ausstellungsstueck“ unter 0", Decode(await res.Content.ReadAsStringAsync()));
        Assert.Null(await _shop.WithContextAsync((_, store) => store.ProductBySlugAsync("pol-unter-null")));

        form["variants.0.delta"] = "-10,00";                                                     // free is the floor, and allowed
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync("/admin/p/shop/products/0", new FormUrlEncodedContent(form))).StatusCode);
    }

    [Fact]
    public async Task A_row_with_the_article_number_of_a_switched_off_variant_brings_that_variant_back()
    {
        var (pid, oldVariant) = await _shop.WithContextAsync(async (_, store) =>
        {
            var p = await store.SaveProductAsync(new Product { Slug = "pol-zurueck", Title = "Pol Zurueck", PriceCents = 1000, Sku = "POL-Z" });
            var v = await store.SaveVariantAsync(new Variant { ProductId = p, Name = "Nussbaum", Sku = "POL-Z-N", Active = false });
            return (p, v);
        });
        var admin = await _shop.AdminAsync();
        var page = await admin.GetStringAsync($"/admin/p/shop/products/{pid}");
        // The editor does not show the switched-off variant; a new row asks for its number — not refused for a holder nobody can see, but that variant, renamed.
        var res = await admin.PostAsync($"/admin/p/shop/products/{pid}", new FormUrlEncodedContent(ProductForm(AppFactory.Token(page)!, "Pol Zurueck", "POL-Z", ("", "Nussbaum furniert", "POL-Z-N"))));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var v = Assert.Single(await _shop.WithContextAsync((_, store) => store.VariantsAsync(pid, false)));
        Assert.Equal(oldVariant, v.Id);
        Assert.True(v.Active);
        Assert.Equal("Nussbaum furniert", v.Name);
    }

    [Fact]
    public async Task The_category_list_counts_further_categories_and_rules_like_the_storefront()
    {
        await _shop.WithContextAsync(async (_, store) =>
        {
            await store.SaveCategoryAsync(new Category { Slug = "pol-haupt", Name = "Pol Haupt" });
            await store.SaveCategoryAsync(new Category { Slug = "pol-weitere", Name = "Pol Weitere" });
            await store.SaveCategoryAsync(new Category { Slug = "pol-regel", Name = "Pol Regel", Rule = "tag:PolRegel" });
            await store.SaveProductAsync(new Product { Slug = "pol-kat-a", Title = "Pol Kat A", PriceCents = 100, Category = "pol-haupt", ExtraCategories = "pol-weitere", Tags = "PolRegel" });
        });
        var page = Decode(await (await _shop.AdminAsync()).GetStringAsync("/admin/p/shop/categories"));
        int Count(string name) => int.Parse(Regex.Match(page, Regex.Escape(name) + @"</strong></a>.*?</td>\s*<td[^>]*>(?:\s*<[^>]+>)*\s*(\d+)", RegexOptions.Singleline).Groups[1].Value);
        Assert.Equal(1, Count("Pol Haupt"));
        Assert.Equal(1, Count("Pol Weitere"));
        Assert.Equal(1, Count("Pol Regel"));
    }

    // ---- orders -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_bank_order_cancelled_for_its_deadline_can_be_marked_paid_and_comes_back_with_its_stock_taken_again()
    {
        var pid = await _shop.AddProductAsync("Pol Spaet Bezahlt", 1200, trackStock: true, stock: 5);
        var late = await PlaceAsync("pol-spaet-bezahlt", 2);
        var byHand = await PlaceAsync("pol-spaet-bezahlt", 1);
        Assert.Equal(2, (await _shop.ProductAsync(pid)).Stock);
        await _shop.WithContextAsync(async (ctx, _) =>
        {
            var cfg = ShopConfig.From(ctx.Settings);
            Assert.True(await ShopOrders.CancelAsync(ctx, cfg, late.Id, "expired", "system", "Zahlungsfrist abgelaufen", notifyCustomer: false));
            Assert.True(await ShopOrders.CancelAsync(ctx, cfg, byHand.Id, "admin", "admin:test", "Vom Betreiber storniert", notifyCustomer: false));
        });
        Assert.Equal(5, (await _shop.ProductAsync(pid)).Stock);

        var admin = await _shop.AdminAsync();
        Assert.Contains("Ist das Geld nach Ablauf der Frist doch eingegangen?", Decode(await admin.GetStringAsync($"/admin/p/shop/orders/{late.Id}")));
        Assert.DoesNotContain("Ist das Geld nach Ablauf der Frist doch eingegangen?", Decode(await admin.GetStringAsync($"/admin/p/shop/orders/{byHand.Id}")));
        Assert.False(ShopAdmin.RevivableByHand((await FreshAsync(byHand))));
        Assert.False(ShopAdmin.RevivableByHand(late with { Status = OrderStatus.Cancelled, CancelReason = "expired", PaymentProvider = Payments.Stripe }));

        await _shop.AdminActionAsync(admin, late.Id, "paid");
        Assert.Equal(OrderStatus.Paid, (await FreshAsync(late)).Status);
        Assert.Equal(3, (await _shop.ProductAsync(pid)).Stock);
        Assert.NotEmpty((await FreshAsync(late)).InvoiceNumber);
    }

    [Theory]
    [InlineData(OrderStatus.AwaitingPayment, "shop.order.placed")]
    [InlineData(OrderStatus.Paid, "shop.order.placed,shop.order.paid")]
    [InlineData(OrderStatus.Shipped, "shop.order.placed,shop.order.paid,shop.order.shipped")]
    [InlineData(OrderStatus.Completed, "shop.order.placed,shop.order.paid,shop.order.shipped")]
    [InlineData(OrderStatus.Refunded, "shop.order.placed,shop.order.paid")]
    [InlineData(OrderStatus.Cancelled, "shop.order.placed,shop.order.cancelled")]
    public void Only_the_mails_that_fit_the_order_can_be_sent_again(string status, string mails) =>
        Assert.Equal(mails.Split(','), ShopAdmin.ResendableMails(new Order { Status = status }));

    [Fact]
    public async Task An_unpaid_order_offers_no_payment_mail_and_refuses_one_that_is_posted_anyway()
    {
        await _shop.AddProductAsync("Pol Mail", 900);
        var order = await PlaceAsync("pol-mail");
        var admin = await _shop.AdminAsync();
        var page = await admin.GetStringAsync($"/admin/p/shop/orders/{order.Id}");
        Assert.Contains("value=\"shop.order.placed\"", page);
        Assert.DoesNotContain("value=\"shop.order.paid\"", page);
        Assert.DoesNotContain("value=\"shop.order.shipped\"", page);

        var before = (await _shop.EventsAsync(order.Id)).Count;
        var res = await _shop.AdminActionAsync(admin, order.Id, "resend", new Dictionary<string, string> { ["mail"] = "shop.order.paid" });
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(before, (await _shop.EventsAsync(order.Id)).Count);                       // nothing was sent, nothing was tried
        Assert.Contains("Das ist im aktuellen Status nicht möglich.", Decode(await admin.GetStringAsync($"/admin/p/shop/orders/{order.Id}")));

        await _shop.AdminActionAsync(admin, order.Id, "paid");
        Assert.Contains("value=\"shop.order.paid\"", await admin.GetStringAsync($"/admin/p/shop/orders/{order.Id}"));
    }

    [Fact]
    public async Task The_order_list_holds_every_open_order_however_old_and_hides_detail_columns_on_a_phone()
    {
        var old = await _shop.WithContextAsync(async (ctx, store) =>
        {
            var id = await store.InsertOrderAsync(new Order { Number = "POL-ALT-1", Status = OrderStatus.Shipped, Email = "alt@example.org", TotalCents = 100 });
            await ctx.Data.Table("orders").UpdateAsync(id, new Dictionary<string, object?> { ["created"] = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) });
            var closed = await store.InsertOrderAsync(new Order { Number = "POL-ALT-ZU", Status = OrderStatus.Completed, Email = "alt@example.org", TotalCents = 100 });
            await ctx.Data.Table("orders").UpdateAsync(closed, new Dictionary<string, object?> { ["created"] = new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc) });
            await ctx.Data.InTransactionAsync(async d =>
            {
                var s = new ShopStore(d);
                for (var i = 0; i < 400; i++) await s.InsertOrderAsync(new Order { Number = "POL-ZU-" + i, Status = OrderStatus.Cancelled, Email = "zu@example.org", TotalCents = 100 });
            });
            return id;
        });
        var page = Decode(await (await _shop.AdminAsync()).GetStringAsync("/admin/p/shop/orders"));
        Assert.Contains($"/admin/p/shop/orders/{old}\"", page);                                   // shipped in 2020, still on its way: in the list
        Assert.Contains("POL-ZU-399", page);
        Assert.DoesNotContain("POL-ALT-ZU", page);                                                // closed and older than the newest 400
        Assert.Contains("Die neuesten", page);                                                    // the closed rest is cut, and the page says so
        Assert.Contains("<th class=\"ui-hide-phone\">Datum</th>", page);
        Assert.Contains("<th class=\"ui-hide-phone\">Zahlung</th>", page);
    }

    [Fact]
    public async Task Pages_whose_record_is_gone_say_so_and_one_stale_order_reads_in_the_singular()
    {
        var admin = await _shop.AdminAsync();
        foreach (var (url, list) in new[] { ("orders/999999", "orders"), ("products/999999", "products"), ("categories/999999", "categories"), ("coupons/999999", "coupons"), ("brands/999999", "brands"), ("attributes/999999", "attributes"), ("withdrawals/999999", "withdrawals") })
        {
            var res = await admin.GetAsync("/admin/p/shop/" + url);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal("/admin/p/shop/" + list, res.Headers.Location!.OriginalString);
            Assert.Contains("Nicht gefunden", Decode(await admin.GetStringAsync("/admin/p/shop/" + list)));
        }

        await _shop.WithContextAsync(async (ctx, store) =>
        {
            var id = await store.InsertOrderAsync(new Order { Number = "POL-LIEGT-1", Status = OrderStatus.Paid, Email = "liegt@example.org", TotalCents = 100 });
            await ctx.Data.Table("orders").UpdateAsync(id, new Dictionary<string, object?> { ["paid"] = DateTime.UtcNow.AddDays(-5) });
        });
        var notes = await _shop.WithContextAsync(async (ctx, _) => (await ShopAdmin.AttentionAsync(ctx, default)).ToList());
        Assert.Contains(notes, n => n.Title == "1 Bestellung seit über 3 Tagen nicht versendet");
    }

    // ---- the rest ---------------------------------------------------------------------------------------

    [Fact]
    public void Languages_are_named_in_their_own_words_without_the_systems_culture_data()
    {
        Assert.Equal("Français", ShopAdminTranslations.NameOf("fr"));
        Assert.Equal("Slovenčina", ShopAdminTranslations.NameOf("sk"));
        Assert.Equal("Čeština", ShopAdminTranslations.NameOf("CS"));
        Assert.Equal("XX", ShopAdminTranslations.NameOf("xx"));
    }

    [Fact]
    public async Task The_sales_report_reads_the_lines_of_all_orders_at_once_and_counts_the_same()
    {
        await _shop.AddProductAsync("Pol Bericht A", 1000);
        await _shop.AddProductAsync("Pol Bericht B", 2500);
        var admin = await _shop.AdminAsync();
        foreach (var slug in new[] { "pol-bericht-a", "pol-bericht-b", "pol-bericht-a" })
            await _shop.AdminActionAsync(admin, (await PlaceAsync(slug)).Id, "paid");

        await _shop.WithContextAsync(async (_, store) =>
        {
            var period = ShopReports.Resolve("all", null, null, DateOnly.FromDateTime(DateTime.Now));
            var (orders, items) = await ShopReports.LoadAsync(store, period, default);
            var oneByOne = new List<OrderItem>();
            foreach (var o in orders.Where(ShopReports.Counts)) oneByOne.AddRange(await store.ItemsAsync(o.Id));
            Assert.True(oneByOne.Count >= 3);
            Assert.Equal(oneByOne.Select(i => i.Id), items.Select(i => i.Id));
        });
        Assert.Contains("Pol Bericht B", Decode(await admin.GetStringAsync("/admin/p/shop/reports?period=all")));
    }

    [Fact]
    public async Task A_brand_logo_in_the_list_has_no_fixed_white_and_a_withdrawal_is_written_down_as_the_admin()
    {
        await _shop.WithContextAsync((_, store) => store.SaveBrandAsync(new Brand { Slug = "pol-marke", Name = "Pol Marke", Logo = "/uploads/pol-logo.png", Active = true }));
        var admin = await _shop.AdminAsync();
        var brands = await admin.GetStringAsync("/admin/p/shop/brands");
        Assert.Contains("Pol Marke", brands);
        Assert.Contains("background-image:url(", brands);
        Assert.DoesNotContain("background:#fff", brands);

        await _shop.AddProductAsync("Pol Widerruf", 3000);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "pol-widerruf");
        var placed = await _shop.CheckoutAsync(c, email: "pol-wd@example.org");
        var order = (await _shop.OrderAsync(ShopApp.NumberOf(placed)))!;
        var form = await c.GetStringAsync("/shop/widerrufen");
        await c.PostAsync("/shop/widerrufen", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(form)!, ["action"] = "confirm", ["name"] = "Pol", ["email"] = "pol-wd@example.org", ["order"] = order.Number, ["t"] = ShopApp.TokenOf(placed)
        }));
        var w = (await _shop.WithContextAsync((_, s) => s.WithdrawalsOfOrderAsync(order.Id))).Single();
        var one = await admin.GetStringAsync($"/admin/p/shop/withdrawals/{w.Id}");
        await admin.PostAsync($"/admin/p/shop/withdrawals/{w.Id}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AppFactory.Token(one)!, ["action"] = "save", ["status"] = ShopWithdrawals.Returned, ["note"] = ""
        }));
        Assert.Contains(await _shop.EventsAsync(order.Id), e => e.Kind == "withdrawal" && e.Actor.StartsWith("admin:", StringComparison.Ordinal));
    }
}
