using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Plugin.Shop;
using MatCMS.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The customer's side after the order, made right (shop 2.5): pure rules — the PDF's letters, the address columns, the country's language, German dates,
/// which download request counts.</summary>
public class ShopPolishAccountUnitTests
{
    [Fact]
    public void Letters_outside_winansi_lose_their_accent_instead_of_printing_as_a_question_mark()
    {
        Assert.Equal("(Lukasz Koszegi)", PdfWriter.Literal("Łukasz Kőszegi"));
        Assert.Equal("(Stefan Tara Dvor\\341k Dorde)", PdfWriter.Literal("Ştefan Țară Dvořák Đorđe"));      // á is WinAnsi (341 octal), ř is not
        Assert.Equal("(Trennstrich)", PdfWriter.Literal("Trenn" + (char)0xAD + "strich"));          // a soft hyphen is a hint where to break, never printed
        Assert.Equal("(Zo\\353 !)", PdfWriter.Literal("Zoë 😀!"));                                  // an emoji is left out, not "??"; ë is WinAnsi (353 octal)
        Assert.Equal("(\\330re)", PdfWriter.Literal("Øre"));                                        // Ø is WinAnsi itself
        Assert.Equal("(e)", PdfWriter.Literal("e" + (char)0x301));                                  // a combining accent after its letter
        Assert.Equal("(?)", PdfWriter.Literal("Ω"));                                                // what has no Latin letter stays a question mark
        Assert.Equal(PdfWriter.Width("Lukasz", 10, false), PdfWriter.Width("Łukasz", 10, false));   // measured as printed
        Assert.Equal(PdfWriter.Width("a", 10, false), PdfWriter.Width("a😀", 10, false));

        // The whole of Latin Extended-A folds to a letter of the same case (the table is in step with the code points).
        for (var c = (char)0x100; c <= (char)0x17F; c++)
        {
            var p = PdfWriter.Printable(c.ToString());
            Assert.DoesNotContain('?', p);
            if (p == c.ToString()) continue;                                                        // Œ œ Š š Ÿ Ž ž are WinAnsi themselves
            Assert.True(p.All(char.IsAsciiLetter), $"U+{(int)c:X4} → {p}");
            Assert.Equal(char.IsUpper(c), char.IsUpper(p[0]));
        }
        Assert.Equal("L", PdfWriter.Printable("Ł")); Assert.Equal("o", PdfWriter.Printable("ő")); Assert.Equal("r", PdfWriter.Printable("ř"));
        Assert.Equal("g", PdfWriter.Printable("ğ")); Assert.Equal("i", PdfWriter.Printable("ı")); Assert.Equal("h", PdfWriter.Printable("ħ"));
        Assert.Equal("W", PdfWriter.Printable("Ŵ")); Assert.Equal("z", PdfWriter.Printable("ź")); Assert.Equal("IJ", PdfWriter.Printable("Ĳ")); Assert.Equal("s", PdfWriter.Printable("ſ"));
    }

    private static InvoiceDoc Doc(string billing, string shipping) => new()
    {
        Number = "RE-00077", OrderNumber = "1077", IssuedUtc = new DateTime(2026, 10, 15, 10, 0, 0, DateTimeKind.Utc), SellerName = "Test GmbH", Billing = billing, Shipping = shipping,
        Lines = new[] { new DocLine("Tasse", "", 1, 1000, 1900, 1000) }, Groups = new[] { new TaxGroup(1900, 1000, Money.TaxIncluded(1000, 1900)) }, TotalCents = 1000
    };

    [Fact]
    public void A_long_address_line_wraps_inside_its_column_in_the_pdf()
    {
        const string company = "Sehr lange Firmenbezeichnung Gesellschaft mit beschraenkter Haftung und Compagnie Kommanditgesellschaft";
        const string street = "Lieferanschrift Zentrallager Nord Halle sieben Tor zwoelf Rampe drei bei der Warenannahme";
        var pdf = Encoding.Latin1.GetString(ShopPdf.Render(Doc($"Erika Muster\n{company}\nMusterweg 1\n12345 Musterstadt", $"Max Muster\n{street}\n54321 Lieferstadt")));
        Assert.DoesNotContain(PdfWriter.Literal(company), pdf);                                     // never one line running into the shipping column
        Assert.DoesNotContain(PdfWriter.Literal(street), pdf);                                      // …nor past the page's edge
        var billingPieces = PdfWriter.Wrap(company, 234, 10, false);
        var shippingPieces = PdfWriter.Wrap(street, 245, 10, false);
        Assert.True(billingPieces.Count > 1 && shippingPieces.Count > 1);
        Assert.All(billingPieces.Concat(shippingPieces), piece => Assert.Contains(PdfWriter.Literal(piece) + " Tj", pdf));
        // Without a shipping address the billing address has the whole width.
        var alone = Encoding.Latin1.GetString(ShopPdf.Render(Doc($"Erika Muster\n{company}", "")));
        Assert.All(PdfWriter.Wrap(company, 495, 10, false), piece => Assert.Contains(PdfWriter.Literal(piece) + " Tj", alone));
    }

    [Fact]
    public void The_country_of_an_address_is_named_in_the_documents_language()
    {
        var gb = new Address { Name = "Jane Doe", Line1 = "1 High Street", Zip = "SW1A 1AA", City = "London", Country = "GB" };
        Assert.EndsWith("Vereinigtes Königreich", gb.Lines());                                       // every caller that names no language: German, as before
        Assert.EndsWith("United Kingdom", gb.Lines("en"));
        Assert.EndsWith("Vereinigtes Königreich", gb.Lines("hr"));

        var order = new Order { Number = "1078", Locale = "en", Billing = gb, Shipping = gb, TotalCents = 1000, Currency = "EUR" };
        var items = new[] { new OrderItem { Title = "Mug", Qty = 1, UnitCents = 1000, LineCents = 1000, TaxBp = 1900, TaxCents = Money.TaxIncluded(1000, 1900), Kind = ProductKind.Physical } };
        var doc = ShopInvoice.Build(order, items, ShopConfig.From(new EmptySettings()), "RE-00078", DateTime.UtcNow, "");
        Assert.EndsWith("United Kingdom", doc.Billing);
        Assert.EndsWith("United Kingdom", doc.Shipping);
        Assert.Contains("United Kingdom", WebUtility.HtmlDecode(ShopInvoice.Html(doc)));
        var german = ShopInvoice.Build(order with { Locale = "de" }, items, ShopConfig.From(new EmptySettings()), "RE-00079", DateTime.UtcNow, "");
        Assert.EndsWith("Vereinigtes Königreich", german.Billing);
    }

    [Fact]
    public void Documents_are_dated_in_german_time()
    {
        // Paid at 00:30 in Berlin on New Year's Day is 23:30 UTC the evening before: the invoice says 1 January.
        Assert.Equal("01.01.2027", InvoiceDoc.D(new DateTime(2026, 12, 31, 23, 30, 0, DateTimeKind.Utc)));
        Assert.Equal("15.07.2026", InvoiceDoc.D(new DateTime(2026, 7, 14, 22, 30, 0, DateTimeKind.Utc)));     // summer time: UTC+2
        Assert.Equal(ShopTime.Local(new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc)), ShopWithdrawals.Local(new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc)));
    }
}

/// <summary>The customer's side after the order inside the whole application: whose orders an account sees, downloads, the order page's key, the address book,
/// the data export, the account's home page and the withdrawal pressed twice.</summary>
public class ShopPolishAccountTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishAccountTests(AppFactory app) { _app = app; MatCMS.Services.Plugins.PluginPostLimiter.Reset(); }
    public async Task InitializeAsync() => _shop = await ShopApp.StartAsync(_app);
    public Task DisposeAsync() => Task.CompletedTask;

    private static string Decode(string html) => WebUtility.HtmlDecode(html);
    private static string Unique(string stem) => $"{stem} {Guid.NewGuid():N}"[..(stem.Length + 9)];
    private static string Slug(string title) => MatCMS.Pages.Admin.Pages.IndexModel.Slugify(title);

    private async Task<(string Email, string Password)> NewMemberAsync(string name = "Paula Politur")
    {
        var email = $"polish-{Guid.NewGuid():N}"[..16] + "@example.org";
        using var scope = _app.Services.CreateScope();
        var (status, _) = await scope.ServiceProvider.GetRequiredService<MemberService>().CreateAsync(email, "correct horse", name);
        Assert.Equal(MemberService.CreateStatus.Created, status);
        return (email, "correct horse");
    }

    private static async Task SignInAsync(HttpClient c, string email, string password)
    {
        var page = await c.GetStringAsync("/anmelden");
        var res = await c.PostAsync("/anmelden", new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = email, ["password"] = password, ["__RequestVerificationToken"] = AppFactory.Token(page)! }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
    }

    private async Task<long> MemberIdAsync(string email)
    {
        using var scope = _app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().SiteMembers.AsNoTracking().FirstAsync(m => m.Email == email)).Id;
    }

    /// <summary>A block on the start page, read as the visitor sees it.</summary>
    private async Task<string> BlockAsync(HttpClient visitor, string type, string json)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var page = db.Pages.First(p => p.Slug == "home");
        var row = new MatCMS.Models.ContentBlock { PageId = page.Id, BlockType = type, SortOrder = 900, DataJson = json };
        db.ContentBlocks.Add(row); await db.SaveChangesAsync();
        try { return Decode(await visitor.GetStringAsync("/")); }
        finally { db.ContentBlocks.Remove(row); await db.SaveChangesAsync(); }
    }

    private static async Task<HttpResponseMessage> WithdrawAsync(HttpClient c, Dictionary<string, string> fields)
    {
        var page = await c.GetStringAsync("/shop/widerrufen");
        fields["__RequestVerificationToken"] = AppFactory.Token(page)!;
        return await c.PostAsync("/shop/widerrufen", new FormUrlEncodedContent(fields));
    }

    // ---- whose orders an account sees ------------------------------------------------------------------------

    [Fact]
    public async Task An_account_opened_with_somebody_elses_address_sees_and_withdraws_none_of_their_guest_orders()
    {
        var victimTitle = Unique("Opfer Tasse");
        await _shop.AddProductAsync(victimTitle, 1500);
        var victimEmail = $"opfer-{Guid.NewGuid():N}"[..14] + "@example.org";
        var victim = _app.Browser();
        await _shop.AddToCartAsync(victim, Slug(victimTitle));
        var victimNumber = ShopApp.NumberOf(await _shop.CheckoutAsync(victim, email: victimEmail));
        var victimOrder = (await _shop.OrderAsync(victimNumber))!;
        Assert.Equal(0, victimOrder.MemberId);

        // Somebody opens an account with the victim's address while ordering: signed in at once, the address not confirmed.
        var ownTitle = Unique("Fremd Tasse");
        await _shop.AddProductAsync(ownTitle, 900);
        var attacker = _app.Browser();
        await _shop.AddToCartAsync(attacker, Slug(ownTitle));
        var ownNumber = ShopApp.NumberOf(await _shop.CheckoutAsync(attacker, email: victimEmail, extra: new Dictionary<string, string> { ["create_account"] = "1", ["password"] = "a long password" }));

        // 1. The withdrawal dialog's list: his own order, not the victim's.
        var list = Decode(await attacker.GetStringAsync("/shop/widerrufen/orders"));
        Assert.Contains(ownNumber, list);
        Assert.DoesNotContain(victimNumber, list);
        // 2. The withdrawal page with the victim's number: no items, no name.
        var page = Decode(await attacker.GetStringAsync($"/shop/widerrufen?order={victimNumber}"));
        Assert.DoesNotContain(victimTitle, page);
        // 3. The account block on a page.
        var block = await BlockAsync(attacker, "shop_account", """{"orders":"20"}""");
        Assert.Contains(ownNumber, block);
        Assert.DoesNotContain(victimNumber, block);
        // A declaration about it is kept (a withdrawal is valid because it was declared), but not hung on the victim's order.
        Assert.Contains("WR-", Decode(await (await WithdrawAsync(attacker, new() { ["action"] = "confirm", ["name"] = "X", ["email"] = victimEmail, ["order"] = victimNumber })).Content.ReadAsStringAsync()));
        Assert.Empty(await _shop.WithContextAsync((_, s) => s.WithdrawalsOfOrderAsync(victimOrder.Id)));
        Assert.Equal(0, (await _shop.OrderAsync(victimNumber))!.MemberId);
    }

    // ---- downloads ----------------------------------------------------------------------------------------------

    private async Task<(long ProductId, string Slug)> DigitalProductAsync(string title, string content)
    {
        var id = await _shop.AddProductAsync(title, 1900, ProductKind.Digital);
        var admin = await _shop.AdminAsync();
        var page = await admin.GetStringAsync($"/admin/p/shop/products/{id}");
        var upload = new MultipartFormDataContent
        {
            { new StringContent(AppFactory.Token(page)!), "__RequestVerificationToken" }, { new StringContent("upload-file"), "action" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", "handbuch.pdf" }
        };
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync($"/admin/p/shop/products/{id}", upload)).StatusCode);
        return (id, Slug(title));
    }

    private async Task<(string Number, string Token, long OrderId, ProductFile File)> PaidDigitalOrderAsync(string title, string content = "0123456789")
    {
        var (pid, slug) = await DigitalProductAsync(title, content);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, slug);
        var res = await _shop.CheckoutAsync(c, waiver: true);
        var number = ShopApp.NumberOf(res);
        var order = (await _shop.OrderAsync(number))!;
        await _shop.AdminActionAsync(await _shop.AdminAsync(), order.Id, "paid");
        var file = (await _shop.WithContextAsync((_, s) => s.FilesOfProductAsync(pid))).Single();
        return (number, ShopApp.TokenOf(res), order.Id, file);
    }

    private Task SetDownloadAsync(long orderId, long max, long count = 0) => _shop.WithContextAsync(async (ctx, _) =>
    {
        var table = ctx.Data.Table("downloads");
        var row = (await table.QueryAsync(DataQuery.Everything.Eq("order_id", orderId))).Single();
        await table.UpdateAsync(row.Id, new Dictionary<string, object?> { ["max_downloads"] = max, ["count"] = count });
    });

    private async Task<int> DownloadCountAsync(long orderId) => (await _shop.WithContextAsync((_, s) => s.DownloadsOfOrderAsync(orderId))).Single().Count;

    [Fact]
    public async Task Every_request_for_the_file_counts_a_range_too_and_a_missing_file_costs_none()
    {
        var (number, token, orderId, file) = await PaidDigitalOrderAsync(Unique("Teil Handbuch"));
        await SetDownloadAsync(orderId, max: 2);
        var v = _app.Browser();
        var url = $"/shop/download/{number}/{file.Id}?t={token}";
        async Task<HttpResponseMessage> RangeAsync(long from, long? to)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(from, to);
            return await v.SendAsync(req);
        }

        // A piece further in is delivered and counted: "all but the first byte" must not be a way around the limit.
        var piece = await RangeAsync(1, null);
        Assert.Equal(HttpStatusCode.PartialContent, piece.StatusCode);
        Assert.Equal("123456789", await piece.Content.ReadAsStringAsync());
        Assert.Equal(1, await DownloadCountAsync(orderId));
        var whole = await v.GetAsync(url);
        Assert.Equal("0123456789", await whole.Content.ReadAsStringAsync());
        Assert.Equal(2, await DownloadCountAsync(orderId));
        // The limit holds for every kind of request.
        Assert.Equal(HttpStatusCode.Gone, (await v.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await RangeAsync(5, null)).StatusCode);
        Assert.Equal(2, await DownloadCountAsync(orderId));

        // A file that went missing: not found, and the customer keeps the download.
        var (number2, token2, orderId2, file2) = await PaidDigitalOrderAsync(Unique("Fehlt Handbuch"));
        await SetDownloadAsync(orderId2, max: 1);
        File.Delete(Path.Combine(_app.Root, "appdata", "plugin-files", "shop", file2.StorageName.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(HttpStatusCode.NotFound, (await v.GetAsync($"/shop/download/{number2}/{file2.Id}?t={token2}")).StatusCode);
        Assert.Equal(0, await DownloadCountAsync(orderId2));
    }

    [Fact]
    public async Task A_refunded_orders_download_says_it_is_gone_not_that_it_was_never_paid_and_the_order_page_counts_one_download_right()
    {
        var (number, token, orderId, file) = await PaidDigitalOrderAsync(Unique("Weg Handbuch"));
        var v = _app.Browser();
        // "noch 1 Download", not "noch 1 Downloads".
        await SetDownloadAsync(orderId, max: 3, count: 2);
        var page = Decode(await v.GetStringAsync($"/shop/order/{number}?t={token}"));
        Assert.Contains("noch 1 Download,", page);
        await SetDownloadAsync(orderId, max: 3, count: 0);
        Assert.Contains("noch 3 Downloads", Decode(await v.GetStringAsync($"/shop/order/{number}?t={token}")));

        await _shop.AdminActionAsync(await _shop.AdminAsync(), orderId, "refund", new Dictionary<string, string> { ["amount"] = "19,00" });
        Assert.Equal(OrderStatus.Refunded, (await _shop.OrderAsync(number))!.Status);
        var gone = await v.GetAsync($"/shop/download/{number}/{file.Id}?t={token}");
        Assert.Equal(HttpStatusCode.Forbidden, gone.StatusCode);
        var text = await gone.Content.ReadAsStringAsync();
        Assert.Contains("nicht mehr verfügbar", text);
        Assert.DoesNotContain("nicht bezahlt", text);

        // An order still waiting for its money is told just that.
        var (pid, slug) = await DigitalProductAsync(Unique("Wartet Handbuch"), "x");
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, slug);
        var res = await _shop.CheckoutAsync(c, waiver: true);
        var unpaidFile = (await _shop.WithContextAsync((_, s) => s.FilesOfProductAsync(pid))).Single();
        var unpaid = await v.GetAsync($"/shop/download/{ShopApp.NumberOf(res)}/{unpaidFile.Id}?t={ShopApp.TokenOf(res)}");
        Assert.Equal(HttpStatusCode.Forbidden, unpaid.StatusCode);
        Assert.Contains("nicht bezahlt", await unpaid.Content.ReadAsStringAsync());
    }

    // ---- the order's key, the documents -----------------------------------------------------------------------

    [Fact]
    public async Task Pages_that_carry_the_orders_key_send_no_referrer_and_an_english_orders_pdf_has_an_english_name()
    {
        var title = Unique("Schluessel Tasse");
        await _shop.AddProductAsync(title, 1200);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, Slug(title));
        var res = await _shop.CheckoutAsync(c);
        var number = ShopApp.NumberOf(res); var token = ShopApp.TokenOf(res);
        var order = (await _shop.OrderAsync(number))!;
        await _shop.AdminActionAsync(await _shop.AdminAsync(), order.Id, "paid");
        var invoice = (await _shop.OrderAsync(number))!.InvoiceNumber;
        Assert.NotEqual("", invoice);

        static string Policy(HttpResponseMessage r) => r.Headers.TryGetValues("Referrer-Policy", out var v) ? string.Join(",", v) : "";
        var orderPage = await c.GetAsync($"/shop/order/{number}?t={token}");
        Assert.Equal(HttpStatusCode.OK, orderPage.StatusCode);
        Assert.Equal("no-referrer", Policy(orderPage));
        Assert.Equal("no-referrer", Policy(await c.GetAsync($"/shop/invoice/{number}?t={token}")));
        var pdf = await c.GetAsync($"/shop/invoice/{number}?t={token}&pdf=1");
        Assert.Equal("no-referrer", Policy(pdf));
        Assert.Contains($"Rechnung-{invoice}.pdf", pdf.Content.Headers.ContentDisposition!.ToString());

        // The order was placed in English: its PDF is called so.
        await _shop.WithContextAsync((ctx, _) => ctx.Data.Table("orders").UpdateAsync(order.Id, new Dictionary<string, object?> { ["locale"] = "en" }));
        var english = await c.GetAsync($"/shop/invoice/{number}?t={token}&pdf=1");
        Assert.Contains($"Invoice-{invoice}.pdf", english.Content.Headers.ContentDisposition!.ToString());
    }

    // ---- the account's pages ------------------------------------------------------------------------------------

    [Fact]
    public async Task A_refused_address_comes_back_with_what_was_typed_so_correcting_it_does_not_make_a_copy()
    {
        var (email, pw) = await NewMemberAsync();
        var c = _app.Browser(); await SignInAsync(c, email, pw);
        Dictionary<string, string> Form(string html, string id, string line1, string zip) => new()
        {
            ["__RequestVerificationToken"] = AppFactory.Token(html)!, ["action"] = "save", ["id"] = id, ["label"] = "Werkstatt", ["name"] = "Paula", ["line1"] = line1, ["line2"] = "",
            ["zip"] = zip, ["city"] = "Stuttgart", ["country"] = "DE", ["phone"] = ""
        };
        static string SavedId(string html) => Regex.Match(html, "name=\"action\" value=\"save\"><input type=\"hidden\" name=\"id\" value=\"(\\d+)\"").Groups[1].Value;

        // A new address without its postcode: the error, and the form still holds it (as a NEW address).
        var page = await c.GetStringAsync("/konto/adressen");
        var refused = Decode(await (await c.PostAsync("/konto/adressen", new FormUrlEncodedContent(Form(page, "0", "Hofweg 3", "")))).Content.ReadAsStringAsync());
        Assert.Contains("shop-alert error", refused);
        Assert.Contains("value=\"Hofweg 3\"", refused);
        Assert.Contains("value=\"Werkstatt\"", refused);
        Assert.Contains("Neue Adresse", refused);
        Assert.Equal("0", SavedId(refused));

        await c.PostAsync("/konto/adressen", new FormUrlEncodedContent(Form(page, "0", "Hofweg 3", "70173")));
        var list = await c.GetStringAsync("/konto/adressen");
        var id = Regex.Match(list, "name=\"action\" value=\"delete\"><input type=\"hidden\" name=\"id\" value=\"(\\d+)\"").Groups[1].Value;

        // Editing it with the postcode cleared: refused, and the form is still the edit of THAT address.
        var again = Decode(await (await c.PostAsync("/konto/adressen", new FormUrlEncodedContent(Form(list, id, "Hofweg 33", "")))).Content.ReadAsStringAsync());
        Assert.Contains("Adresse bearbeiten", again);
        Assert.Contains("value=\"Hofweg 33\"", again);
        Assert.Equal(id, SavedId(again));
        // Filled in, it is saved over the same address — no copy.
        await c.PostAsync("/konto/adressen", new FormUrlEncodedContent(Form(again, id, "Hofweg 33", "70173")));
        var addresses = await _shop.WithContextAsync(async (_, s) => await s.AddressesAsync(await MemberIdAsync(email)));
        var only = Assert.Single(addresses);
        Assert.Equal("Hofweg 33", only.Address.Line1);
    }

    [Fact]
    public async Task The_data_export_holds_everything_stored_about_the_customers_orders_withdrawals_and_reminders()
    {
        var title = Unique("Export Kanne");
        var productId = await _shop.AddProductAsync(title, 2500);
        var (email, pw) = await NewMemberAsync("Erna Export");
        var memberId = await MemberIdAsync(email);
        var c = _app.Browser(); await SignInAsync(c, email, pw);
        await _shop.AddToCartAsync(c, Slug(title));
        var number = ShopApp.NumberOf(await _shop.CheckoutAsync(c, email: email, extra: new Dictionary<string, string> { ["phone"] = "0711 555123", ["note"] = "Bitte beim Nachbarn abgeben" }));
        var order = (await _shop.OrderAsync(number))!;
        var admin = await _shop.AdminAsync();
        await _shop.AdminActionAsync(admin, order.Id, "paid");
        await _shop.AdminActionAsync(admin, order.Id, "ship", new Dictionary<string, string> { ["tracking"] = "TRACK-4711", ["carrier"] = "dhl" });
        // A withdrawal declared from the account, and a cart reminder.
        await WithdrawAsync(c, new() { ["action"] = "confirm", ["name"] = "Erna Export", ["email"] = email, ["order"] = number, ["message"] = "Passt nicht" });
        const string cartToken = "polishcarttoken0123456789";
        await _shop.WithContextAsync(async (_, s) =>
        {
            await s.SaveCartAsync(cartToken, memberId, new[] { new CartLine(productId, 0, 1) });
            await s.SetCartReminderAsync(cartToken, "erinnerung@example.org", true);
        });

        var json = JsonNode.Parse(await c.GetStringAsync("/konto/export"))!;
        var o = json["orders"]!.AsArray().Single(x => x!["number"]!.GetValue<string>() == number)!;
        Assert.Equal("0711 555123", o["phone"]!.GetValue<string>());
        Assert.Equal("Bitte beim Nachbarn abgeben", o["note"]!.GetValue<string>());
        Assert.Equal(order.ShippingMethod, o["shipping_method"]!.GetValue<string>());
        Assert.NotEqual("", o["shipping_method"]!.GetValue<string>());
        Assert.Equal("bank", o["payment_method"]!.GetValue<string>());
        Assert.Equal("TRACK-4711", o["tracking"]!.GetValue<string>());
        Assert.Equal("dhl", o["carrier"]!.GetValue<string>());
        var w = Assert.Single(json["withdrawals"]!.AsArray())!;
        Assert.Equal(number, w["order"]!.GetValue<string>());
        Assert.Equal("Erna Export", w["name"]!.GetValue<string>());
        Assert.Equal("Passt nicht", w["message"]!.GetValue<string>());
        Assert.Equal(ShopWithdrawals.Received, w["status"]!.GetValue<string>());
        Assert.StartsWith("WR-", w["number"]!.GetValue<string>());
        Assert.Contains("erinnerung@example.org", json["cart_reminders"]!.AsArray().Select(x => x!.GetValue<string>()));

        // The host's export of the account is the same.
        using var scope = _app.Services.CreateScope();
        var export = await scope.ServiceProvider.GetRequiredService<MemberService>().ExportAsync(await scope.ServiceProvider.GetRequiredService<AppDbContext>().SiteMembers.FirstAsync(m => m.Id == memberId));
        var shop = export.OfType<JsonObject>().Single(x => x["plugin"]!.GetValue<string>() == "shop");
        Assert.Single(shop["data"]!["withdrawals"]!.AsArray());
        Assert.Equal("TRACK-4711", shop["data"]!["orders"]![0]!["tracking"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_accounts_home_shows_the_three_newest_orders_and_counts_all_of_them()
    {
        var title = Unique("Haus Becher");
        await _shop.AddProductAsync(title, 800);
        var (email, pw) = await NewMemberAsync();
        var c = _app.Browser(); await SignInAsync(c, email, pw);
        var numbers = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            await _shop.AddToCartAsync(c, Slug(title));
            numbers.Add(ShopApp.NumberOf(await _shop.CheckoutAsync(c, email: email)));
        }
        var home = Decode(await c.GetStringAsync("/konto"));
        Assert.Equal(3, Regex.Matches(home, "<article class=\"shop-ocard\">").Count);
        Assert.Equal(2, Regex.Matches(home, "<span class=\"n\">4</span>").Count);                  // four orders, four still open
        Assert.DoesNotContain($"/shop/order/{numbers[0]}\"", home);                                 // the oldest is not among the newest three
        Assert.Contains($"/shop/order/{numbers[3]}\"", home);
    }

    // ---- withdrawal ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Confirming_the_same_withdrawal_twice_stores_and_confirms_it_once()
    {
        var title = Unique("Doppel Lampe");
        await _shop.AddProductAsync(title, 4000);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, Slug(title));
        var res = await _shop.CheckoutAsync(c, email: "doppelt@example.org");
        var number = ShopApp.NumberOf(res); var token = ShopApp.TokenOf(res);
        var orderId = (await _shop.OrderAsync(number))!.Id;
        Dictionary<string, string> Fields() => new() { ["action"] = "confirm", ["name"] = "Doris Doppelt", ["email"] = "doppelt@example.org", ["order"] = number, ["t"] = token };

        var first = Decode(await (await WithdrawAsync(c, Fields())).Content.ReadAsStringAsync());
        var second = Decode(await (await WithdrawAsync(c, Fields())).Content.ReadAsStringAsync());
        var wr = Regex.Match(first, @"WR-\d{8}-\d+").Value;
        Assert.NotEqual("", wr);
        Assert.Contains("Ihr Widerruf ist eingegangen", second);                                    // the second click gets the receipt page as well …
        Assert.Equal(wr, Regex.Match(second, @"WR-\d{8}-\d+").Value);                              // … for the declaration already received
        Assert.Single(await _shop.WithContextAsync((_, s) => s.WithdrawalsOfOrderAsync(orderId)));
        var events = await _shop.EventsAsync(orderId);
        Assert.Single(events, e => e.Kind == "withdrawal");
        Assert.Single(events, e => e.Kind is "mail" or "mail-failed" && e.Text.Contains("Widerruf"));

        // A different declaration (another message) is a new one.
        var other = Fields(); other["message"] = "Und noch etwas";
        await WithdrawAsync(c, other);
        Assert.Equal(2, (await _shop.WithContextAsync((_, s) => s.WithdrawalsOfOrderAsync(orderId))).Count);
    }
}
