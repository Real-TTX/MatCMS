using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatCMS.Data;
using MatCMS.Models;
using MatCMS.Plugin.Shop;
using MatCMS.Services.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatCMS.Plugin.Tests;

/// <summary>The storefront's polish as pure rules: spellings for the search, numbers in the page's language, the category counts, a variant's stock.</summary>
public class ShopPolishStorefrontUnitTests
{
    [Fact]
    public void A_search_word_with_letters_beyond_ascii_is_asked_for_in_its_other_spellings_and_plain_ascii_only_as_typed()
    {
        var v = ShopSpelling.Variants("überzug");
        Assert.Contains("überzug", v); Assert.Contains("Überzug", v); Assert.Contains("ÜBERZUG", v);
        Assert.Contains("Grüne Tasse", ShopSpelling.Variants("grüne tasse"));
        Assert.Contains("öko", ShopSpelling.Variants("ÖKO"));
        Assert.Equal(new[] { "Tasse" }, ShopSpelling.Variants("Tasse"));                                   // LIKE folds A–Z itself
        Assert.Equal(v.Count, v.Distinct(StringComparer.Ordinal).Count());
        Assert.True(ShopSpelling.IsAscii("bio-tee 12")); Assert.False(ShopSpelling.IsAscii("Öko"));
    }

    [Fact]
    public void Numbers_are_written_in_the_pages_language_without_a_culture_of_the_system()
    {
        Assert.Equal("1.234,5", ShopAttributes.FormatNumber(1234.5, "de"));
        Assert.Equal("1,234.5", ShopAttributes.FormatNumber(1234.5, "en"));
        Assert.Equal("1234,5", ShopAttributes.FormatNumber(1234.5, "de", grouped: false));
        Assert.Equal("0,25", ShopAttributes.FormatNumber(0.25, "de"));
        Assert.Equal("12", ShopAttributes.FormatNumber(12, "de"));
        var weight = new ShopAttribute { Id = 2, Slug = "gewicht", Name = "Gewicht", Kind = AttributeKind.Number, Unit = "kg" };
        Assert.Equal("1.234,5 kg", ShopAttributes.Show(weight, new[] { "1234.5" }, "Ja", "de"));
        Assert.Equal("1,234.5 kg", ShopAttributes.Show(weight, new[] { "1234.5" }, "Yes", "en"));
    }

    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The counts as they were computed before: per category, the tree walked and every product asked.</summary>
    private static Dictionary<string, int> Reference(IReadOnlyList<Category> cats, IReadOnlyList<Product> products)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in cats)
        {
            var slugs = ShopCategories.SlugsUnder(cats, c.Slug).ToHashSet(StringComparer.Ordinal);
            var rules = ShopMembership.RuleCategories(cats, slugs);
            var n = products.Count(p => ShopMembership.In(p, slugs, rules, Now));
            if (n > 0) counts[c.Slug] = n;
        }
        return counts;
    }

    [Fact]
    public void The_category_counts_are_the_same_as_asking_every_category_on_its_own_also_for_a_broken_tree()
    {
        var rules = new[] { "", "", "", "tag:Neu", "sale", "price<20", "instock; tag:Bio" };
        var tags = new[] { "", "Neu", "Bio", "neu, Bio", "Alt" };
        for (var seed = 1; seed <= 25; seed++)
        {
            var rnd = new Random(seed);
            // Parents that exist, that are gone, the category itself, and loops.
            var cats = Enumerable.Range(1, 14).Select(i => new Category
            {
                Id = i, Slug = "c" + i, Name = "C" + i, ParentId = rnd.Next(4) == 0 ? 0 : rnd.Next(0, 17), Rule = rules[rnd.Next(rules.Length)]
            }).ToList();
            string Slug() => rnd.Next(6) switch { 0 => "", 1 => "weg", _ => "c" + rnd.Next(1, 15) };
            var products = Enumerable.Range(1, 40).Select(i => new Product
            {
                Id = i, Slug = "p" + i, Title = "P" + i, Category = Slug(), ExtraCategories = rnd.Next(3) == 0 ? Slug() + ", " + Slug() : "",
                Tags = tags[rnd.Next(tags.Length)], PriceCents = rnd.Next(500, 4000), CompareCents = rnd.Next(2) == 0 ? 5000 : 0,
                TrackStock = rnd.Next(2) == 0, Stock = rnd.Next(0, 3), CreatedUtc = Now.AddDays(-rnd.Next(0, 90))
            }).ToList();
            var expected = Reference(cats, products);
            var actual = ShopMembership.Counts(cats, products, Now);
            Assert.Equal(expected.OrderBy(kv => kv.Key), actual.OrderBy(kv => kv.Key));
            foreach (var c in cats) Assert.Equal(ShopCategories.SlugsUnder(cats, c.Slug).OrderBy(s => s), ShopCategories.SlugsUnderAll(cats)[c.Slug].OrderBy(s => s));
        }
    }

    [Fact]
    public void A_variant_without_its_own_stock_sells_from_the_products_stock_as_the_cart_does()
    {
        var counted = new Product { Id = 1, TrackStock = true, Stock = 0 };
        var free = new Product { Id = 2, TrackStock = false };
        Variant V(bool tracked, long stock) => new() { Id = 7, ProductId = 1, Name = "S", TrackStock = tracked, Stock = stock };
        Assert.False(ShopPublic.VariantAvailable(counted, V(false, 0)));                 // the product has none left: neither has a variant that counts nothing
        Assert.True(ShopPublic.VariantAvailable(counted with { Stock = 3 }, V(false, 0)));
        Assert.True(ShopPublic.VariantAvailable(counted, V(true, 2)));                   // its own stock wins
        Assert.False(ShopPublic.VariantAvailable(free, V(true, 0)));
        Assert.True(ShopPublic.VariantAvailable(free, V(false, 0)));
        var plan = ShopVariantPicker.Plan(new[] { new VariantOption("Größe", new[] { "S", "M" }) },
            new[] { new Variant { Id = 1, ProductId = 1, Name = "S", TrackStock = true, Stock = 4 }, new Variant { Id = 2, ProductId = 1, Name = "M" } }, 1000, counted)!;
        Assert.True(plan[0].Available); Assert.False(plan[1].Available);
        Assert.False(ShopPublic.SoldOut(counted, new[] { new Variant { Id = 1, TrackStock = true, Stock = 4 }, new Variant { Id = 2 } }));
        Assert.True(ShopPublic.SoldOut(counted, new[] { new Variant { Id = 2 } }));
    }

    [Fact]
    public void The_suggestions_attach_to_a_search_box_of_the_catalogue_and_of_a_category()
    {
        // /shop and a category's page, also under a language prefix (/en/shop) — whose suggestions are then asked for in that language.
        Assert.Contains(@"/^(\/[a-z]{2})?\/shop(\/categories\/[^\/]+)?$/", ShopSuggest.Script);
        Assert.Contains("fetch(pre(input.form)+'/shop/suggest", ShopSuggest.Script);
    }
}

/// <summary>The storefront's polish in the running shop: search, paging, noindex, blocks, variants, structured data, texts.</summary>
public class ShopPolishStorefrontTests : IClassFixture<AppFactory>, IAsyncLifetime
{
    private readonly AppFactory _app;
    private ShopApp _shop = null!;
    public ShopPolishStorefrontTests(AppFactory app) { _app = app; PluginPostLimiter.Reset(); }
    public async Task InitializeAsync() => _shop = await ShopApp.StartAsync(_app);
    public Task DisposeAsync() => Task.CompletedTask;

    private static string Decode(string html) => WebUtility.HtmlDecode(html);

    private Task<long> SaveAsync(Product p) => _shop.WithContextAsync((_, s) => s.SaveProductAsync(p));

    private async Task<string> BlockAsync(HttpClient visitor, string type, string json)
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var page = db.Pages.First(p => p.Slug == "home");
        var row = new ContentBlock { PageId = page.Id, BlockType = type, SortOrder = 900, DataJson = json };
        db.ContentBlocks.Add(row); await db.SaveChangesAsync();
        try
        {
            var html = Decode(await visitor.GetStringAsync("/"));
            var at = html.IndexOf("<div class=\"shop shop-block\">", StringComparison.Ordinal);
            return at < 0 ? html : html[at..html.IndexOf("</section>", at, StringComparison.Ordinal)];
        }
        finally { db.ContentBlocks.Remove(row); await db.SaveChangesAsync(); }
    }

    [Fact]
    public async Task Search_and_keywords_find_words_with_umlauts_in_any_case()
    {
        await SaveAsync(new Product { Slug = "ps-ueberzug-set", Title = "Ps Überzug-Set", PriceCents = 1500, Tags = "Öko, Pswort" });
        await SaveAsync(new Product { Slug = "ps-anderes", Title = "Ps Anderes Ding", PriceCents = 900, Tags = "Pswort" });
        var v = _app.Browser();
        foreach (var q in new[] { "überzug", "Überzug", "ÜBERZUG" })
            Assert.Contains("Ps Überzug-Set", Decode(await v.GetStringAsync("/shop?q=" + Uri.EscapeDataString(q))));
        var tagged = Decode(await v.GetStringAsync("/shop?tag=" + Uri.EscapeDataString("öko")));
        Assert.Contains("Ps Überzug-Set", tagged); Assert.DoesNotContain("Ps Anderes Ding", tagged);
        var both = Decode(await v.GetStringAsync("/shop?tag=" + Uri.EscapeDataString("öko,pswort")));
        Assert.Contains("Ps Überzug-Set", both); Assert.DoesNotContain("Ps Anderes Ding", both);
    }

    [Fact]
    public async Task A_search_on_a_page_in_another_language_finds_the_products_by_their_translated_words()
    {
        var (en, enByMain, de) = await _shop.WithContextAsync(async (ctx, s) =>
        {
            var id = await s.SaveProductAsync(new Product { Slug = "tx-kaffeebecher", Title = "Tx Kaffeebecher", PriceCents = 900 });
            await s.SaveTranslationAsync("product", id, "en", new Translation(Title: "Tx Coffee mug", Summary: "Holds a lot"));
            return (await new ShopStore(ctx.Data, "en").FindProductsAsync(new ProductQuery { Search = "coffee mug" }),
                await new ShopStore(ctx.Data, "en").FindProductsAsync(new ProductQuery { Search = "Kaffeebecher" }),
                await new ShopStore(ctx.Data, "de").FindProductsAsync(new ProductQuery { Search = "coffee mug" }));
        });
        Assert.Equal("Tx Coffee mug", Assert.Single(en.Items).Title);
        Assert.Equal("Tx Coffee mug", Assert.Single(enByMain.Items).Title);                    // the main language's words still find it
        Assert.Empty(de.Items);                                                                 // a German page does not look at the English words

        // And from the page itself: the English catalogue's search box stays on /en/shop, so the shop's own search finds the English words.
        var page = Decode(await _app.Browser().GetStringAsync("/en/shop?q=coffee+mug"));
        Assert.Contains("Tx Coffee mug", page);
        Assert.Contains("action=\"/en/shop\" class=\"shop-find\"", page);
    }

    [Fact]
    public async Task A_page_past_the_end_is_not_found_and_an_absurd_page_number_does_not_overflow()
    {
        await _shop.WithContextAsync(async (_, s) =>
        {
            await s.SaveCategoryAsync(new Category { Slug = "pg-kat", Name = "Pg Kat" });
            for (var i = 1; i <= 13; i++) await s.SaveProductAsync(new Product { Slug = $"pg-ding-{i}", Title = $"Pg Ding {i:00}", PriceCents = 100 * i, Category = "pg-kat" });
            var b = await s.SaveBrandAsync(new Brand { Slug = "pg-marke", Name = "Pg Marke" });
            await s.SetProductBrandAsync((await s.ProductBySlugAsync("pg-ding-1"))!.Id, "pg-marke");
            return 0;
        });
        var v = _app.Browser();
        var two = await v.GetAsync("/shop/categories/pg-kat?page=2");
        Assert.Equal(HttpStatusCode.OK, two.StatusCode);
        Assert.Contains("Pg Ding 13", Decode(await two.Content.ReadAsStringAsync()));
        var past = await v.GetAsync("/shop/categories/pg-kat?page=3");
        Assert.Equal(HttpStatusCode.NotFound, past.StatusCode);
        Assert.Contains("content=\"noindex\"", await past.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await v.GetAsync("/shop/categories/pg-kat?page=2147483647")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await v.GetAsync("/shop/categories/pg-kat?page=99999999999")).StatusCode);     // not a number of pages: the first one
        Assert.Equal(HttpStatusCode.OK, (await v.GetAsync("/shop?q=zzgibtsnichtzz&page=4")).StatusCode);                   // nothing found at all: the page that says so
        Assert.Equal(HttpStatusCode.OK, (await v.GetAsync("/shop/brands/pg-marke")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await v.GetAsync("/shop/brands/pg-marke?page=2")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await v.GetAsync("/shop/brands/pg-marke?page=2147483647")).StatusCode);
    }

    [Fact]
    public async Task Search_and_filter_pages_are_kept_out_of_the_index_and_a_category_page_carries_its_text_as_description()
    {
        await _shop.WithContextAsync(async (_, s) =>
        {
            await s.SaveCategoryAsync(new Category { Slug = "ix-kat", Name = "Ix Kat", Description = "Ix Becher aus Steingut, handgemacht." });
            await s.SaveProductAsync(new Product { Slug = "ix-becher", Title = "Ix Becher", PriceCents = 1200, Category = "ix-kat" });
            return 0;
        });
        var v = _app.Browser();
        var category = Decode(await v.GetStringAsync("/shop/categories/ix-kat"));
        Assert.DoesNotContain("content=\"noindex\"", category);
        Assert.Contains("<meta name=\"description\" content=\"Ix Becher aus Steingut, handgemacht.\"", category);
        Assert.Contains("content=\"noindex\"", await v.GetStringAsync("/shop?q=ix"));
        Assert.Contains("content=\"noindex\"", await v.GetStringAsync("/shop/categories/ix-kat?price.min=5"));
        Assert.DoesNotContain("content=\"noindex\"", await v.GetStringAsync("/shop/categories/ix-kat?sort=name"));
        // The header too: the layout writes a plugin's head entries as <meta property=…>, which is not what a search engine reads.
        var search = await v.GetAsync("/shop?q=ix");
        Assert.Equal("noindex", Assert.Single(search.Headers.GetValues("X-Robots-Tag")));
        Assert.False((await v.GetAsync("/shop/categories/ix-kat")).Headers.Contains("X-Robots-Tag"));
    }

    [Fact]
    public async Task A_hand_picked_list_shows_the_first_ones_picked_in_their_order_when_the_limit_is_smaller()
    {
        var ids = new List<long>();
        foreach (var t in new[] { "Pk F", "Pk E", "Pk D", "Pk C", "Pk B", "Pk A" }) ids.Add(await _shop.AddProductAsync(t, 1000));
        var html = await BlockAsync(_app.Browser(), "shop_products", $$"""{"source":"pick","products":"{{string.Join(",", ids)}}","limit":"4"}""");
        var shown = Regex.Matches(html, "Pk [A-F]").Select(m => m.Value).Distinct().ToList();
        Assert.Equal(new[] { "Pk F", "Pk E", "Pk D", "Pk C" }, shown);
    }

    [Fact]
    public async Task A_variant_that_sells_from_the_products_empty_stock_is_not_offered_and_the_structured_data_speaks_of_all_variants()
    {
        await _shop.AddProductAsync("Pv Hemd", 2000, trackStock: true, stock: 0, variants: new (string, long, long?)[] { ("Pv Eigen", 0, 5), ("Pv Ohne", 500, null) });
        var v = _app.Browser();
        var page = Decode(await v.GetStringAsync("/shop/pv-hemd"));
        Assert.Matches("<option value=\"\\d+\" disabled>Pv Ohne", page);
        Assert.Matches("<option value=\"\\d+\">Pv Eigen", page);
        var ld = JsonNode.Parse(Regex.Match(page, "<script type=\"application/ld\\+json\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value)!;
        var offers = ld["offers"]!;
        Assert.Equal("AggregateOffer", offers["@type"]!.GetValue<string>());
        Assert.Equal("20.00", offers["lowPrice"]!.GetValue<string>()); Assert.Equal("25.00", offers["highPrice"]!.GetValue<string>());
        Assert.Equal(2, offers["offerCount"]!.GetValue<int>());
        Assert.Equal("https://schema.org/InStock", offers["availability"]!.GetValue<string>());

        // Without variants the offer stays a plain one.
        await _shop.AddProductAsync("Pv Socke", 700);
        var plain = Decode(await v.GetStringAsync("/shop/pv-socke"));
        var plainOffer = JsonNode.Parse(Regex.Match(plain, "<script type=\"application/ld\\+json\">(.*?)</script>", RegexOptions.Singleline).Groups[1].Value)!["offers"]!;
        Assert.Equal("Offer", plainOffer["@type"]!.GetValue<string>()); Assert.Equal("7.00", plainOffer["price"]!.GetValue<string>());

        // The suggestion says the price the card says.
        var json = JsonNode.Parse(await v.GetStringAsync("/shop/suggest?q=" + Uri.EscapeDataString("Pv Hemd")))!;
        var hit = ((JsonArray)json["products"]!).First(x => x!["title"]!.GetValue<string>() == "Pv Hemd")!;
        Assert.Equal("ab 20,00 €", hit["price"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_gallery_names_its_buttons_and_pictures_and_one_category_is_one()
    {
        await SaveAsync(new Product { Slug = "gal-ding", Title = "Gal Ding", PriceCents = 500, Image = "/uploads/gal-a.jpg", GalleryJson = "[\"/uploads/gal-b.jpg\",\"/uploads/gal-c.jpg\"]", Tags = "Galwort" });
        var v = _app.Browser();
        var page = Decode(await v.GetStringAsync("/shop/gal-ding"));
        Assert.Contains("data-close=\"Schließen\" data-prev=\"Zurück\" data-next=\"Weiter\"", page);
        Assert.Contains("aria-label=\"Gal Ding (2/3)\"", page);
        Assert.DoesNotContain("aria-label=\"×\"", page);
        Assert.DoesNotContain("style=\"margin-top:14px\"", page);
        Assert.Contains("class=\"shop-tags shop-ptags\"", page);

        await _shop.WithContextAsync(async (_, s) =>
        {
            await s.SaveCategoryAsync(new Category { Slug = "ein-kat", Name = "Ein Kat", Tags = "Einzelwort" });
            await s.SaveProductAsync(new Product { Slug = "ein-ding", Title = "Ein Ding", PriceCents = 500, Category = "ein-kat" });
            return 0;
        });
        Assert.Contains("1 Kategorie<", Decode(await v.GetStringAsync("/shop/categories?tag=Einzelwort")));
    }

    [Fact]
    public async Task An_unchanged_brand_default_follows_the_pages_language_and_a_typed_one_stays()
    {
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.SiteSettings.FirstOrDefaultAsync(s => s.Key == MatCMS.Services.SettingKeys.Languages);
            if (row is null) db.SiteSettings.Add(new SiteSetting { Key = MatCMS.Services.SettingKeys.Languages, Value = "de,en" }); else row.Value = "de,en";
            await db.SaveChangesAsync();
        }
        await _shop.WithContextAsync((_, s) => s.SaveBrandAsync(new Brand { Slug = "en-prem", Name = "En Prem", Featured = true }));
        var v = _app.Browser();
        var en = Decode(await v.GetStringAsync("/en/shop/brands"));
        Assert.Contains("<h2>Our premium partners</h2>", en);
        Assert.Contains("<span class=\"badge\">Premium partner</span>", en);
        var de = Decode(await v.GetStringAsync("/shop/brands"));
        Assert.Contains("<h2>Unsere Premium-Partner</h2>", de);
        Assert.Contains("<span class=\"badge\">Premium-Partner</span>", de);
    }

    [Fact]
    public void Every_placeholder_of_the_shops_template_parts_has_a_text_in_both_languages()
    {
        var have = ShopStrings.All.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        var parts = _app.Services.GetRequiredService<MatCMS.Services.PluginRegistry>().TemplateParts.Where(p => p.Owner == "shop").ToList();
        Assert.NotEmpty(parts);
        var missing = parts.SelectMany(p => p.Spec.Placeholders.Select(ph => ph.Help)).Where(k => !have.Contains(k)).Distinct().OrderBy(k => k).ToList();
        Assert.Empty(missing);
    }
}
