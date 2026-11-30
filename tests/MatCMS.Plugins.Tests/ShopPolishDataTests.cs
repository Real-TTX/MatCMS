using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using MatCMS.Plugin.Shop;
using MatCMS.Services;
using MatCMS.Services.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The shop's readers of what a caller sends (amounts, numbers, CSV cells) and the German day — pure.</summary>
public class ShopPolishDataUnitTests
{
    [Fact]
    public void A_json_number_is_euros_read_exactly_and_more_than_two_decimals_is_no_amount()
    {
        Assert.True(ShopArgs.Amount(JsonNode.Parse("19.990"), out var a)); Assert.Equal(1999, a);         // an ERP's three decimals that are two
        Assert.False(ShopArgs.Amount(JsonNode.Parse("24.995"), out _));                                    // was 2 499 500 cents through the text reader
        Assert.True(ShopArgs.Amount(JsonValue.Create(24.99), out var b)); Assert.Equal(2499, b);           // a number built in code
        Assert.True(ShopArgs.Amount(JsonNode.Parse("1e3"), out var c)); Assert.Equal(100000, c);
        Assert.True(ShopArgs.Amount(JsonValue.Create("24,99"), out var d)); Assert.Equal(2499, d);         // a text as always
        Assert.True(ShopArgs.Amount(JsonValue.Create("1.299,00"), out var e)); Assert.Equal(129900, e);
        Assert.False(ShopArgs.Amount(JsonNode.Parse("-1.5"), out _));
        Assert.True(ShopArgs.Amount(JsonNode.Parse("-1.5"), out var f, allowNegative: true)); Assert.Equal(-150, f);
        Assert.False(ShopArgs.Amount(JsonValue.Create(true), out _));
        Assert.False(ShopArgs.Amount(new JsonObject(), out _));

        Assert.True(ShopArgs.Whole(JsonValue.Create("200"), out var w1)); Assert.Equal(200, w1);
        Assert.True(ShopArgs.Whole(JsonNode.Parse("5.0"), out var w2)); Assert.Equal(5, w2);
        Assert.False(ShopArgs.Whole(JsonNode.Parse("2.5"), out _));
        Assert.False(ShopArgs.Whole(JsonValue.Create("abc"), out _));

        var o = new JsonObject { ["price_cents"] = "abc" };
        Assert.False(ShopArgs.Cents(o, "price_cents", "price", out _));                                    // sent but no amount: never "not sent"
        Assert.Null(ShopArgs.Cents(new JsonObject(), "price_cents", "price", out _));
        Assert.True(ShopArgs.Flag(JsonValue.Create("true")) == true); Assert.True(ShopArgs.Flag(JsonValue.Create(0)) == false); Assert.Null(ShopArgs.Flag(JsonValue.Create("vielleicht")));
        Assert.Equal("12345", ShopArgs.Text(JsonValue.Create(12345)));
    }

    [Fact]
    public void A_gallery_is_stored_in_the_forms_shape_from_addresses_or_objects()
    {
        var json = ShopArgs.Gallery(new JsonArray("/uploads/a.jpg", new JsonObject { ["url"] = "/uploads/b.jpg", ["alt"] = "Bee" }, "javascript:alert(1)"));
        var list = JsonNode.Parse(json)!.AsArray();
        Assert.Equal(2, list.Count);
        Assert.Equal(("/uploads/a.jpg", ""), (list[0]!["url"]!.GetValue<string>(), list[0]!["alt"]!.GetValue<string>()));
        Assert.Equal(("/uploads/b.jpg", "Bee"), (list[1]!["url"]!.GetValue<string>(), list[1]!["alt"]!.GetValue<string>()));
        Assert.Equal(new[] { "/uploads/a.jpg", "/uploads/b.jpg" }, ShopPublic.ParseGalleryUrls(json));
    }

    [Fact]
    public void A_cell_guarded_against_formulas_reads_back_as_it_was_written()
    {
        foreach (var f in new[] { ShopCsv.German, ShopCsv.International })
            foreach (var s in new[] { "-123", "=1+1", "+49 30 123", "@home", "normal", "Tasse 'blau'" })
            {
                var parsed = ShopCsv.Parse(Encoding.UTF8.GetString(ShopCsv.Document(new[] { new[] { ShopCsv.Text(s, f) } }, f)), out _);
                Assert.Equal(s, ShopCsv.Unguard(parsed[0][0]));
            }
    }

    [Fact]
    public void A_day_starts_at_german_midnight_in_winter_and_in_summer()
    {
        Assert.Equal(new DateTime(2026, 10, 31, 23, 0, 0, DateTimeKind.Utc), ShopArgs.DayStartUtc(new DateOnly(2026, 11, 1)));
        Assert.Equal(new DateTime(2026, 6, 30, 22, 0, 0, DateTimeKind.Utc), ShopArgs.DayStartUtc(new DateOnly(2026, 7, 1)));
        Assert.Equal(new DateTime(2026, 10, 24, 22, 0, 0, DateTimeKind.Utc), ShopArgs.DayStartUtc(new DateOnly(2026, 10, 25)));    // the day the clocks go back
        Assert.Equal(new DateTime(2026, 3, 28, 23, 0, 0, DateTimeKind.Utc), ShopArgs.DayStartUtc(new DateOnly(2026, 3, 29)));      // the day they go forward
    }
}

/// <summary>
/// The shop's data paths as an ERP, an agent and the CSV import use them: amounts, galleries, partial variant changes, a whole call checked before it writes,
/// variant changes that count as product changes, unique article numbers, variant prices that never fall below 0, orders by day, the undo of a product that
/// was ordered meanwhile, and an import report in the admin's language.
/// </summary>
public class ShopPolishDataTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishDataTests(AppFactory app) { _app = app; PluginPostLimiter.Reset(); }
    public async Task InitializeAsync() => _shop = await ShopApp.StartAsync(_app);
    public Task DisposeAsync() => Task.CompletedTask;

    // ---- helpers ------------------------------------------------------------------------------------------------

    private async Task<HttpClient> ErpAsync(params string[] rights)
    {
        using var scope = _app.Services.CreateScope();
        var (_, key) = await scope.ServiceProvider.GetRequiredService<SiteApiKeyService>().CreateAsync("ERP Polish", rights.Length == 0 ? new[] { "shop:write" } : rights, null);
        var c = _app.Browser();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return c;
    }

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");
    private static async Task<JsonNode> JsonOf(HttpResponseMessage r) => JsonNode.Parse(await r.Content.ReadAsStringAsync())!;

    private string Op(string name) => _app.Services.GetRequiredService<PluginContributions>().HasOperation("shop." + name) ? "shop." + name : name;

    private async Task<JsonObject> RunAsync(string op, JsonObject args)
    {
        using var scope = _app.Services.CreateScope();
        return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>().RunOperationAsync(scope.ServiceProvider, Op(op), args))!;
    }

    private async Task<JsonObject> UndoAsync(JsonObject answer)
    {
        var undo = Assert.IsType<JsonObject>(answer["undo"]);
        using var scope = _app.Services.CreateScope();
        return (JsonObject)(await scope.ServiceProvider.GetRequiredService<PluginContributions>()
            .RunOperationAsync(scope.ServiceProvider, undo["name"]!.GetValue<string>(), undo["args"]?.DeepClone(), default, allowInternal: true))!;
    }

    private static string Status(JsonObject a) => a["status"]!.GetValue<string>();

    private Task<Product?> BySlugAsync(string slug) => _shop.WithContextAsync((_, s) => s.ProductBySlugAsync(slug));
    private Task<Product?> BySkuAsync(string sku) => _shop.WithContextAsync((_, s) => s.ProductBySkuAsync(sku));
    private Task<IReadOnlyList<Variant>> VariantsAsync(long productId) => _shop.WithContextAsync((_, s) => s.VariantsAsync(productId));

    private Task<ShopExport.ImportReport> ImportAsync(string? products, string? variants = null, bool dry = false) =>
        _shop.WithContextAsync((ctx, store) => ShopExport.ImportProductsAsync(ctx, store, ShopConfig.From(ctx.Settings), products, variants, dry, default));

    // ---- amounts, galleries, partial variant changes --------------------------------------------------------------

    [Fact]
    public async Task A_price_sent_as_a_json_number_is_read_as_euros_everywhere()
    {
        var erp = await ErpAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await erp.PutAsync("/api/v1/shop/products/POL-M1", Body("""{ "title": "Polish Geld", "price": 24.995 }"""))).StatusCode);
        Assert.Null(await BySkuAsync("POL-M1"));
        var made = await JsonOf(await erp.PutAsync("/api/v1/shop/products/POL-M1", Body("""{ "title": "Polish Geld", "price": 19.990 }""")));
        Assert.Equal(1999, (long)made["price_cents"]!);

        var slug = made["slug"]!.GetValue<string>();
        Assert.Equal("failed", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["price"] = JsonNode.Parse("24.995") })));
        Assert.Equal("failed", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["price"] = "abc" })));    // no longer silently ignored
        Assert.Equal("applied", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["price"] = JsonNode.Parse("24.5") })));
        Assert.Equal(2450, (await BySlugAsync(slug))!.PriceCents);

        var created = await RunAsync("product.create", new JsonObject { ["title"] = "Polish Zahlpreis", ["price"] = JsonNode.Parse("12.5") });
        Assert.Equal("applied", Status(created));
        Assert.Equal(1250, (await BySlugAsync("polish-zahlpreis"))!.PriceCents);

        Assert.Equal("applied", Status(await RunAsync("coupon.create", new JsonObject { ["code"] = "POLFIX", ["kind"] = "fixed", ["amount"] = JsonNode.Parse("5.5") })));
        Assert.Equal(550, (await _shop.CouponAsync("POLFIX")).Value);
    }

    [Fact]
    public async Task A_gallery_written_by_the_api_or_an_agent_survives_a_read_and_write_round_trip()
    {
        var erp = await ErpAsync();
        await erp.PutAsync("/api/v1/shop/products/POL-G1", Body("""{ "title": "Polish Galerie", "price_cents": 1000, "gallery": [ "/uploads/a.jpg", { "url": "/uploads/b.jpg", "alt": "Bee" }, "javascript:x" ] }"""));
        var p = await JsonOf(await erp.GetAsync("/api/v1/shop/products/POL-G1"));
        var gallery = p["gallery"]!.AsArray();
        Assert.Equal(2, gallery.Count);
        Assert.Equal("Bee", gallery[1]!["alt"]!.GetValue<string>());

        // GET → PUT keeps it (objects used to be read as JSON text and dropped as unsafe addresses)
        var back = await JsonOf(await erp.PutAsync("/api/v1/shop/products/POL-G1", Body(new JsonObject { ["gallery"] = gallery.DeepClone() }.ToJsonString())));
        Assert.Equal(2, back["gallery"]!.AsArray().Count);
        var stored = (await BySkuAsync("POL-G1"))!;
        Assert.Contains("\"url\":\"/uploads/a.jpg\"", stored.GalleryJson);                 // the admin form's shape

        Assert.Equal("applied", Status(await RunAsync("product.update", new JsonObject { ["product"] = stored.Slug, ["gallery"] = new JsonArray("/uploads/c.jpg") })));
        Assert.Equal("[{\"url\":\"/uploads/c.jpg\",\"alt\":\"\"}]", (await BySkuAsync("POL-G1"))!.GalleryJson);
    }

    [Fact]
    public async Task Changing_one_field_of_a_variant_leaves_its_article_number_stock_and_picture_alone()
    {
        var id = await _shop.AddProductAsync("Polish Hemd", 3000);
        var slug = (await _shop.ProductAsync(id)).Slug;
        Assert.Equal("applied", Status(await RunAsync("variant.set", new JsonObject
        {
            ["product"] = slug, ["variants"] = new JsonArray(new JsonObject { ["name"] = "S", ["sku"] = "POL-H-S", ["stock"] = 3, ["image"] = "/uploads/s.jpg" })
        })));
        Assert.Equal("applied", Status(await RunAsync("variant.set", new JsonObject { ["product"] = slug, ["variants"] = new JsonArray(new JsonObject { ["name"] = "S", ["delta_cents"] = "200" }) })));
        var s = (await VariantsAsync(id)).Single();
        Assert.Equal((200L, "POL-H-S", true, 3L, "/uploads/s.jpg"), (s.PriceDeltaCents, s.Sku, s.TrackStock, s.Stock, s.Image));

        Assert.Equal("failed", Status(await RunAsync("variant.set", new JsonObject { ["product"] = slug, ["variants"] = new JsonArray(new JsonObject { ["name"] = "S", ["delta_cents"] = "abc" }) })));
        Assert.Equal("failed", Status(await RunAsync("variant.set", new JsonObject { ["product"] = slug, ["variants"] = new JsonArray(new JsonObject { ["name"] = "S", ["stock"] = -1 }) })));
        Assert.Equal(200, (await VariantsAsync(id)).Single().PriceDeltaCents);

        // The variants file: only the columns it has change.
        var report = await ImportAsync(null, $"product;name;delta\r\n{slug};S;1,00\r\n");
        Assert.Equal(1, report.Lines.Count(l => l.Ok));
        s = (await VariantsAsync(id)).Single();
        Assert.Equal((100L, "POL-H-S", true, 3L, "/uploads/s.jpg"), (s.PriceDeltaCents, s.Sku, s.TrackStock, s.Stock, s.Image));
    }

    // ---- a whole call checked first, variant changes stamp the product -------------------------------------------

    [Fact]
    public async Task A_bad_variant_leaves_the_whole_call_unwritten()
    {
        var erp = await ErpAsync();
        var res = await erp.PutAsync("/api/v1/shop/products/POL-AT", Body("""
            { "title": "Polish Atom", "price_cents": 1000, "brand": "Polish Neumarke",
              "variants": [ { "sku": "POL-AT-A", "name": "A" }, { "sku": "POL-AT-B" } ] }
            """));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Null(await BySkuAsync("POL-AT"));                                              // the product was saved before the variants were checked
        Assert.Null(await _shop.WithContextAsync((_, s) => s.VariantBySkuAsync("POL-AT-A")));
        Assert.Null(await _shop.WithContextAsync((_, s) => s.ResolveBrandAsync("Polish Neumarke", false)));

        Assert.Equal(HttpStatusCode.Created, (await erp.PutAsync("/api/v1/shop/products/POL-AT", Body("""{ "title": "Polish Atom", "price_cents": 1000 }"""))).StatusCode);
        // An existing product: a price change and a variant whose SKU is the product's own — nothing of it is written.
        Assert.Equal(HttpStatusCode.Conflict, (await erp.PutAsync("/api/v1/shop/products/POL-AT", Body("""{ "price_cents": 2000, "variants": [ { "sku": "POL-AT", "name": "X" } ] }"""))).StatusCode);
        Assert.Equal(1000, (await BySkuAsync("POL-AT"))!.PriceCents);
        Assert.Equal(HttpStatusCode.BadRequest, (await erp.PutAsync("/api/v1/shop/products/POL-AT", Body("""{ "variants": [ { "sku": "POL-AT-C", "name": "C" }, { "sku": "POL-AT-C", "name": "C2" } ] }"""))).StatusCode);
    }

    [Fact]
    public async Task A_variants_stock_or_price_counts_as_a_change_of_its_product()
    {
        var erp = await ErpAsync();
        await erp.PutAsync("/api/v1/shop/products/POL-UP", Body("""{ "title": "Polish Zeitstempel", "price_cents": 1000, "variants": [ { "sku": "POL-UP-V", "name": "V", "stock": 4 } ] }"""));
        var id = (await BySkuAsync("POL-UP"))!.Id;
        async Task<bool> ListedAsync()
        {
            var page = await JsonOf(await erp.GetAsync("/api/v1/shop/products?updated_since=2025-01-01T00:00:00Z&limit=500"));
            return page["items"]!.AsArray().Any(x => x!["sku"]!.GetValue<string>() == "POL-UP");
        }
        Task AgeAsync() => _shop.WithContextAsync((ctx, _) => ctx.Data.Table("products").UpdateAsync(id, new Dictionary<string, object?> { ["updated"] = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) }));

        await AgeAsync();
        Assert.False(await ListedAsync());
        await erp.PostAsync("/api/v1/shop/stock", Body("""{ "items": [ { "sku": "POL-UP-V", "stock": 7 } ] }"""));
        Assert.True(await ListedAsync());

        await AgeAsync();
        await erp.PostAsync("/api/v1/shop/stock", Body("""{ "items": [ { "sku": "POL-UP-V", "add": -1 } ] }"""));
        Assert.True(await ListedAsync());

        await AgeAsync();
        await erp.PostAsync("/api/v1/shop/prices", Body("""{ "items": [ { "sku": "POL-UP-V", "price_cents": 1100 } ] }"""));
        Assert.True(await ListedAsync());

        await AgeAsync();
        Assert.Equal("applied", Status(await RunAsync("variant.set", new JsonObject { ["product"] = (await BySkuAsync("POL-UP"))!.Slug, ["variants"] = new JsonArray(new JsonObject { ["name"] = "V", ["stock"] = 9 }) })));
        Assert.True(await ListedAsync());
    }

    // ---- article numbers and variant prices ----------------------------------------------------------------------

    [Fact]
    public async Task An_article_number_another_article_has_is_refused_by_every_writer_but_an_unchanged_duplicate_still_saves()
    {
        Assert.Equal("applied", Status(await RunAsync("product.create", new JsonObject { ["title"] = "Polish Nummer Eins", ["price_cents"] = 500, ["sku"] = JsonValue.Create(98765) })));
        Assert.Equal("98765", (await BySlugAsync("polish-nummer-eins"))!.Sku);                  // a numeric SKU used to throw

        Assert.Equal("failed", Status(await RunAsync("product.create", new JsonObject { ["title"] = "Polish Nummer Zwei", ["price_cents"] = 500, ["sku"] = "98765" })));
        Assert.Null(await BySlugAsync("polish-nummer-zwei"));
        var other = await _shop.AddProductAsync("Polish Nummer Drei", 500);
        var otherSlug = (await _shop.ProductAsync(other)).Slug;
        Assert.Equal("failed", Status(await RunAsync("product.update", new JsonObject { ["product"] = otherSlug, ["sku"] = "98765" })));
        Assert.Equal("failed", Status(await RunAsync("variant.set", new JsonObject { ["product"] = otherSlug, ["variants"] = new JsonArray(new JsonObject { ["name"] = "X", ["sku"] = "98765" }) })));
        var csv = await ImportAsync("slug;title;price;sku\r\npolish-nummer-vier;Vier;1,00;98765\r\n");
        Assert.Equal(1, csv.Skipped);
        Assert.Contains(csv.Lines, l => !l.Ok && l.Outcome.Contains("98765"));

        // Two old rows that already share a number: changing something else on one of them still works.
        var dupA = await _shop.WithContextAsync((_, s) => s.SaveProductAsync(new Product { Slug = "polish-dup-a", Title = "Dup A", Sku = "POL-DUP", PriceCents = 100 }));
        await _shop.WithContextAsync((_, s) => s.SaveProductAsync(new Product { Slug = "polish-dup-b", Title = "Dup B", Sku = "POL-DUP", PriceCents = 100 }));
        Assert.Equal("applied", Status(await RunAsync("product.update", new JsonObject { ["product"] = "polish-dup-a", ["sku"] = "POL-DUP", ["title"] = "Dup A neu" })));
        Assert.Equal("Dup A neu", (await _shop.ProductAsync(dupA)).Title);
    }

    [Fact]
    public async Task A_variants_final_price_never_falls_below_zero_and_a_batch_prices_variants_with_the_products_new_price()
    {
        var erp = await ErpAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await erp.PutAsync("/api/v1/shop/products/POL-NEG", Body("""{ "title": "Polish Negativ", "price_cents": 1000, "variants": [ { "sku": "POL-NEG-V", "name": "V", "price_delta_cents": -1500 } ] }"""))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await erp.PutAsync("/api/v1/shop/products/POL-NEG", Body("""{ "title": "Polish Negativ", "price_cents": 1000, "variants": [ { "sku": "POL-NEG-V", "name": "V", "price_delta_cents": -500 }, { "sku": "POL-NEG-W", "name": "W" } ] }"""))).StatusCode);
        var slug = (await BySkuAsync("POL-NEG"))!.Slug;
        Assert.Equal("failed", Status(await RunAsync("variant.set", new JsonObject { ["product"] = slug, ["variants"] = new JsonArray(new JsonObject { ["name"] = "V", ["delta_cents"] = -5000 }) })));

        // A product price that would take V below 0 is refused — in the batch, by PUT, by product.update and by the import.
        var refused = await JsonOf(await erp.PostAsync("/api/v1/shop/prices", Body("""{ "items": [ { "sku": "POL-NEG", "price_cents": 300 } ] }""")));
        Assert.Equal(1, (int)refused["failed"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await erp.PutAsync("/api/v1/shop/products/POL-NEG", Body("""{ "price_cents": 300 }"""))).StatusCode);
        Assert.Equal("failed", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["price_cents"] = 300 })));
        Assert.Equal(1, (await ImportAsync($"slug;price\r\n{slug};3,00\r\n")).Skipped);
        Assert.Equal(1000, (await BySkuAsync("POL-NEG"))!.PriceCents);

        // Product lines first: the variant line means its final price with the product's NEW price, wherever the product's line stands.
        var batch = await JsonOf(await erp.PostAsync("/api/v1/shop/prices", Body("""{ "items": [ { "sku": "POL-NEG-W", "price_cents": 1300 }, { "sku": "POL-NEG", "price_cents": 1200 } ] }""")));
        Assert.Equal(2, (int)batch["ok"]!);
        Assert.Equal("POL-NEG-W", batch["items"]![0]!["sku"]!.GetValue<string>());              // answers in the order of the request
        var p = await JsonOf(await erp.GetAsync("/api/v1/shop/products/POL-NEG"));
        Assert.Equal(1200, (long)p["price_cents"]!);
        Assert.Equal(1300, (long)p["variants"]!.AsArray().Single(v => v!["sku"]!.GetValue<string>() == "POL-NEG-W")!["price_cents"]!);
        // Lowering the product together with V's own line is fine: V follows its line.
        var both = await JsonOf(await erp.PostAsync("/api/v1/shop/prices", Body("""{ "items": [ { "sku": "POL-NEG", "price_cents": 300 }, { "sku": "POL-NEG-V", "price_cents": 100 } ] }""")));
        Assert.Equal(2, (int)both["ok"]!);
    }

    // ---- coupons, product.create, categories, stock and tax of product.update ----------------------------------------

    [Fact]
    public async Task A_coupons_value_belongs_to_its_kind()
    {
        await _shop.AddCouponAsync("POLKIND", CouponKind.Fixed, 500);
        Assert.Equal("failed", Status(await RunAsync("coupon.update", new JsonObject { ["code"] = "POLKIND", ["percent"] = 10 })));
        Assert.Equal(500, (await _shop.CouponAsync("POLKIND")).Value);                          // used to become a 10 € coupon
        Assert.Equal("applied", Status(await RunAsync("coupon.update", new JsonObject { ["code"] = "POLKIND", ["kind"] = "percent", ["percent"] = 10 })));
        var c = await _shop.CouponAsync("POLKIND");
        Assert.Equal((CouponKind.Percent, 1000L), (c.Kind, c.Value));
        Assert.Equal("failed", Status(await RunAsync("coupon.update", new JsonObject { ["code"] = "POLKIND", ["amount_cents"] = 300 })));
    }

    [Fact]
    public async Task Product_create_reads_ordinary_input_and_answers_instead_of_throwing()
    {
        var made = await RunAsync("product.create", new JsonObject
        {
            ["title"] = "Polish Bild", ["price_cents"] = "990", ["image"] = "/uploads/bild.jpg", ["publish"] = "true", ["stock"] = "4", ["featured"] = "1", ["tax_percent"] = 7
        });
        Assert.Equal("applied", Status(made));
        var p = (await BySlugAsync("polish-bild"))!;
        Assert.Equal(("/uploads/bild.jpg", 990L, true, true, 4L, true, 700), (p.Image, p.PriceCents, p.Active, p.TrackStock, p.Stock, p.Featured, p.TaxBp));

        Assert.Equal("failed", Status(await RunAsync("product.create", new JsonObject { ["title"] = "Polish Minus", ["price_cents"] = 100, ["stock"] = -1 })));
        Assert.Equal("failed", Status(await RunAsync("product.create", new JsonObject { ["title"] = "Polish Steuer", ["price_cents"] = 100, ["tax_percent"] = "viel" })));
        Assert.Equal("failed", Status(await RunAsync("product.create", new JsonObject { ["title"] = JsonValue.Create(42), ["price_cents"] = "abc" })));

        Assert.Equal("failed", Status(await RunAsync("category.create", new JsonObject { ["name"] = "Polish Kind", ["parent"] = "gibt-es-nicht" })));
        Assert.Equal("applied", Status(await RunAsync("category.create", new JsonObject { ["name"] = "Polish Eltern" })));
        Assert.Equal("failed", Status(await RunAsync("category.update", new JsonObject { ["category"] = "polish-eltern", ["parent"] = "gibt-es-nicht" })));
    }

    [Fact]
    public async Task Product_update_refuses_a_stock_or_tax_it_cannot_read_instead_of_switching_counting_off()
    {
        var id = await _shop.AddProductAsync("Polish Lager", 1000, trackStock: true, stock: 2);
        var slug = (await _shop.ProductAsync(id)).Slug;
        Assert.Equal("applied", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["stock"] = "5" })));
        Assert.Equal((true, 5L), ((await _shop.ProductAsync(id)).TrackStock, (await _shop.ProductAsync(id)).Stock));
        Assert.Equal("failed", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["stock"] = -1 })));
        Assert.Equal("failed", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["tax_percent"] = "abc" })));
        Assert.True((await _shop.ProductAsync(id)).TrackStock);
        Assert.Equal("applied", Status(await RunAsync("product.update", new JsonObject { ["product"] = slug, ["stock"] = null })));
        Assert.False((await _shop.ProductAsync(id)).TrackStock);
    }

    // ---- orders ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Orders_by_day_are_a_condition_of_the_query_and_carry_billing_address_phone_and_line_ids()
    {
        var pid = await _shop.AddProductAsync("Polish Tagware", 1200);
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, (await _shop.ProductAsync(pid)).Slug);
        var number = ShopApp.NumberOf(await _shop.CheckoutAsync(c, email: "polish-tag@example.org"));
        var order = (await _shop.OrderAsync(number))!;
        await _shop.WithContextAsync((ctx, _) => ctx.Data.Table("orders").UpdateAsync(order.Id, new Dictionary<string, object?> { ["created"] = new DateTime(2020, 3, 1, 10, 0, 0, DateTimeKind.Utc) }));

        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var recent = await RunAsync("order.list", new JsonObject { ["since"] = today, ["limit"] = 100 });
        var old = await RunAsync("order.list", new JsonObject { ["since"] = "2020-01-01", ["limit"] = 100 });
        Assert.DoesNotContain(recent["data"]!["orders"]!.AsArray(), o => o!["number"]!.GetValue<string>() == number);
        Assert.Contains(old["data"]!["orders"]!.AsArray(), o => o!["number"]!.GetValue<string>() == number);
        Assert.True(old["data"]!["total"]!.GetValue<long>() > recent["data"]!["total"]!.GetValue<long>());     // the total counts what the day lets through

        var one = (JsonObject)(await RunAsync("order.list", new JsonObject { ["number"] = number }))["data"]!["orders"]![0]!;
        Assert.Equal("Erika Muster", one["billingAddress"]!["name"]!.GetValue<string>());
        Assert.NotNull(one["phone"]); Assert.NotNull(one["shippingMethod"]); Assert.NotNull(one["shippingAddress"]);
        Assert.Equal(pid, one["items"]![0]!["productId"]!.GetValue<long>());

        // The export's period: German days, in the query.
        var march = await _shop.WithContextAsync((_, s) => ShopExport.OrdersAsync(s, ShopCsv.German, new DateOnly(2020, 3, 1), new DateOnly(2020, 3, 1), null, default));
        Assert.Contains(number, Encoding.UTF8.GetString(march));
        var lines = await _shop.WithContextAsync((_, s) => ShopExport.ItemsAsync(s, ShopCsv.German, new DateOnly(2020, 3, 1), new DateOnly(2020, 3, 1), null, default));
        Assert.Contains("Polish Tagware", Encoding.UTF8.GetString(lines));
        var later = await _shop.WithContextAsync((_, s) => ShopExport.OrdersAsync(s, ShopCsv.German, new DateOnly(2020, 3, 2), null, null, default));
        Assert.DoesNotContain(number, Encoding.UTF8.GetString(later));

        // The API: a note without text is an input fault.
        var erp = await ErpAsync("shop:read", "shop:personal");
        Assert.Equal(HttpStatusCode.BadRequest, (await erp.PostAsync($"/api/v1/shop/orders/{number}/status", Body("""{ "action": "note" }"""))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await erp.PostAsync($"/api/v1/shop/orders/{number}/status", Body("""{ "action": "note", "text": "Polish Notiz" }"""))).StatusCode);
    }

    [Fact]
    public async Task The_undo_of_a_product_that_was_ordered_meanwhile_switches_it_off_instead_of_deleting_it()
    {
        var made = await RunAsync("product.create", new JsonObject { ["title"] = "Polish Bestellt", ["price_cents"] = 1500 });
        var c = _app.Browser();
        await _shop.AddToCartAsync(c, "polish-bestellt");
        ShopApp.NumberOf(await _shop.CheckoutAsync(c, email: "polish-undo@example.org"));
        var undone = await UndoAsync(made);
        Assert.Equal("applied", Status(undone));
        Assert.Contains("abgeschaltet", undone["message"]!.GetValue<string>());
        var p = await BySlugAsync("polish-bestellt");
        Assert.NotNull(p); Assert.False(p!.Active);

        var unused = await RunAsync("product.create", new JsonObject { ["title"] = "Polish Unbestellt", ["price_cents"] = 1500 });
        Assert.Equal("applied", Status(await UndoAsync(unused)));
        Assert.Null(await BySlugAsync("polish-unbestellt"));
    }

    // ---- batches, CSV round trip, the import report's language --------------------------------------------------------

    [Fact]
    public async Task A_batch_line_that_is_no_object_is_answered_in_its_place()
    {
        var erp = await ErpAsync();
        await erp.PutAsync("/api/v1/shop/products/POL-B1", Body("""{ "title": "Polish Stapel", "price_cents": 1000 }"""));
        var r = await JsonOf(await erp.PostAsync("/api/v1/shop/stock", Body("""{ "items": [ 1, { "sku": "POL-B1", "stock": 3 } ] }""")));
        Assert.Equal((1, 1), ((int)r["ok"]!, (int)r["failed"]!));
        Assert.False(r["items"]![0]!["ok"]!.GetValue<bool>());
        Assert.Equal("POL-B1", r["items"]![1]!["sku"]!.GetValue<string>());
        var pr = await JsonOf(await erp.PostAsync("/api/v1/shop/prices", Body("""{ "items": [ "x", { "sku": "POL-B1", "price_cents": 1100 } ] }""")));
        Assert.False(pr["items"]![0]!["ok"]!.GetValue<bool>());
        Assert.Equal(1100, (long)pr["items"]![1]!["price_cents"]!);
    }

    [Fact]
    public async Task An_exported_article_number_that_starts_like_a_formula_imports_unchanged()
    {
        await ImportAsync("slug;title;price;sku\r\npolish-formel;Polish Formel;1,00;-123\r\n");
        Assert.Equal("-123", (await BySlugAsync("polish-formel"))!.Sku);
        var csv = Encoding.UTF8.GetString(await _shop.WithContextAsync((_, s) => ShopExport.ProductsAsync(s, ShopCsv.German, default))).TrimStart('﻿');
        Assert.Contains("'-123", csv);                                                          // defanged in the file
        // The header and this product's row only: the other tests' products stay as they are.
        var rows = csv.Split("\r\n");
        var report = await ImportAsync(rows[0] + "\r\n" + rows.Single(r => r.StartsWith("polish-formel;", StringComparison.Ordinal)) + "\r\n");
        Assert.DoesNotContain(report.Lines, l => !l.Ok && l.Subject == "Polish Formel");
        Assert.Equal("-123", (await BySlugAsync("polish-formel"))!.Sku);                        // came back as "'-123" before
    }

    [Fact]
    public async Task The_import_report_speaks_the_admins_language()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en");
            var r = await ImportAsync("slug;title;price\r\npolish-en;Polish En;abc\r\npolish-en2;Polish En2;2,00\r\n", dry: true);
            Assert.Contains(r.Lines, l => !l.Ok && l.Outcome.Contains("skipped") && l.Outcome.Contains("is not a price"));
            Assert.Contains(r.Lines, l => l.Ok && l.Outcome == "would be created");
            Assert.Equal("The file has no rows below the header.", (await ImportAsync("slug;title")).Fatal);
            CultureInfo.CurrentUICulture = new CultureInfo("de");
            Assert.Contains((await ImportAsync("slug;title;price\r\npolish-de;Polish De;abc\r\n", dry: true)).Lines, l => l.Outcome.Contains("ist kein Preis"));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
