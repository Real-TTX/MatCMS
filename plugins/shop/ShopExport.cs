using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MatCMS.Plugin;
using static MatCMS.Plugin.Shop.ShopCsv;

namespace MatCMS.Plugin.Shop;

/// <summary>
/// Getting data out of the shop and into it: CSV of orders (one row per order, and one per order line), customers, products and variants — for the bookkeeper, for a spreadsheet, for moving
/// shops — and an import of products (and their variants) from the same files. Everything that is written is written by <see cref="ShopCsv"/> (formula-safe); everything that is read is
/// checked the way the product form checks it.
/// </summary>
internal static class ShopExport
{
    public const int MaxImportRows = 2000;
    public const long MaxImportBytes = 2 * 1024 * 1024;

    // ---- the files --------------------------------------------------------------------------------------

    /// <summary>The orders of a period (local dates, both ends included) and status as a table: one row per order, with the sums, the invoice number and the payment — what bookkeeping asks for.</summary>
    public static async Task<byte[]> OrdersAsync(ShopStore store, Format f, DateOnly? from, DateOnly? to, string? status, CancellationToken ct)
    {
        var rows = new List<List<string>> { new() { "Bestellnummer", "Datum", "Status", "Name", "E-Mail", "Land", "Zahlart", "Zwischensumme", "Rabatt", "Gutschein", "Versand", "Steuer", "Gesamt", "Erstattet", "Währung", "Rechnungsnummer", "Bezahlt am", "Paketdienst", "Sendungsnummer" } };
        foreach (var o in await OrdersOfAsync(store, from, to, status, ct))
            rows.Add(new List<string>
            {
                Text(o.Number, f), Date(o.CreatedUtc), Text(o.Status, f), Text(string.IsNullOrWhiteSpace(o.Name) ? o.Billing.Name : o.Name, f), Text(o.Email, f), Text(o.Billing.Country, f), Text(o.PaymentProvider, f),
                Money(o.SubtotalCents, f), Money(o.DiscountCents, f), Text(o.CouponCode, f), Money(o.ShippingCents, f), Money(o.TaxCents, f), Money(o.TotalCents, f), Money(o.RefundedCents, f), Text(o.Currency, f),
                Text(o.InvoiceNumber, f), o.PaidUtc is { } p ? Date(p) : "", Text(ShopTracking.NameOf(o.Carrier), f), Text(o.Tracking, f)
            });
        return Document(rows, f);
    }

    /// <summary>The same orders line by line: what was sold, how many, at what price and tax — for accounting by product or tax rate.</summary>
    public static async Task<byte[]> ItemsAsync(ShopStore store, Format f, DateOnly? from, DateOnly? to, string? status, CancellationToken ct)
    {
        var rows = new List<List<string>> { new() { "Bestellnummer", "Datum", "Status", "Artikel", "Variante", "Art.-Nr.", "Menge", "Einzelpreis", "Steuersatz %", "Rabatt", "Steuer", "Zeilensumme", "Währung" } };
        var orders = await OrdersOfAsync(store, from, to, status, ct);
        // The lines of all orders in a few queries — one query per order was thousands for a year's file.
        var lines = await store.ItemsOfOrdersAsync(orders.Select(o => o.Id), ct);
        foreach (var o in orders)
            foreach (var i in lines.TryGetValue(o.Id, out var items) ? items : new List<OrderItem>())
                rows.Add(new List<string>
                {
                    Text(o.Number, f), Date(o.CreatedUtc), Text(o.Status, f), Text(i.Title, f), Text(i.VariantTitle, f), Text(i.Sku, f), Number(i.Qty), Money(i.UnitCents, f), Percent(i.TaxBp, f), Money(i.DiscountCents, f), Money(i.TaxCents, f), Money(i.NetOfDiscountCents, f), Text(o.Currency, f)
                });
        return Document(rows, f);
    }

    /// <summary>The orders of the period, oldest first. The period is German calendar days (both ends included), a condition of the query — not every order loaded and filtered in memory.</summary>
    private static async Task<IReadOnlyList<Order>> OrdersOfAsync(ShopStore store, DateOnly? from, DateOnly? to, string? status, CancellationToken ct)
    {
        var (all, _) = await store.OrdersAsync(OrderStatus.All.Contains(status ?? "") ? status : null, take: 0, ct: ct,
            sinceUtc: from is { } f ? ShopArgs.DayStartUtc(f) : null, untilUtc: to is { } t ? ShopArgs.DayStartUtc(t.AddDays(1)) : null);
        return all.OrderBy(o => o.CreatedUtc).ToList();
    }

    public static async Task<byte[]> CustomersAsync(ShopStore store, ShopConfig cfg, Format f, CancellationToken ct)
    {
        var rows = new List<List<string>> { new() { "E-Mail", "Name", "Konto", "Bestellungen", "Umsatz", "Letzte Bestellung", "Währung" } };
        foreach (var c in await store.CustomersAsync(ct))
            rows.Add(new List<string> { Text(c.Email, f), Text(c.Name, f), c.MemberId > 0 ? "ja" : "nein", Number(c.Orders), Money(c.SpentCents, f), Date(c.LastOrderUtc), Text(cfg.Currency, f) });
        return Document(rows, f);
    }

    public static readonly string[] ProductColumns =
        { "slug", "title", "summary", "description", "price", "compare", "tax", "sku", "category", "extra_categories", "tags", "stock", "weight", "active", "featured", "kind", "image", "gallery", "seo_title", "seo_description", "pickup_only", "brand", "image_focus" };

    public static async Task<byte[]> ProductsAsync(ShopStore store, Format f, CancellationToken ct)
    {
        var rows = new List<List<string>> { ProductColumns.Select(c => c).ToList() };
        foreach (var p in (await store.ProductsAsync(false, ct: ct)).Items)
        {
            var gallery = string.Join("|", ShopPublic.ParseGalleryUrls(p.GalleryJson));
            rows.Add(new List<string>
            {
                Text(p.Slug, f), Text(p.Title, f), Text(p.Summary, f), Text(p.DescriptionHtml, f), Money(p.PriceCents, f), p.CompareCents > 0 ? Money(p.CompareCents, f) : "", Percent(p.TaxBp, f), Text(p.Sku, f),
                Text(p.Category, f), Text(p.ExtraCategories.Replace(",", "|"), f), Text(string.Join("|", ShopTags.Split(p.Tags)), f), p.TrackStock ? Number(p.Stock) : "", Number(p.WeightGrams), Yes(p.Active), Yes(p.Featured), Text(p.Kind, f),
                Text(p.Image, f), Text(gallery, f), Text(p.SeoTitle, f), Text(p.SeoDescription, f), Yes(p.PickupOnly), Text(p.Brand, f), Text(p.ImageFocus, f)
            });
        }
        return Document(rows, f);
    }

    /// <summary>The empty form for an import: the header the importer knows and one example row, so nobody has to guess the columns.</summary>
    public static byte[] TemplateBytes(Format f)
    {
        var example = new[] { "tasse-blau", "Tasse „Blau“", "Handgemacht, spülmaschinenfest", "<p>Steinzeug, 300 ml.</p>", Money(1990, f), Money(2490, f), Percent(1900, f), "TASSE-B", "Geschirr", "Küche|Geschenke", "neu|handgemacht", "25", "420", "1", "0", "physical", "", "", "Blaue Tasse aus Steinzeug", "Handgemachte Tasse, 300 ml, spülmaschinenfest.", "0", "Töpferei Blau" };
        return Document(new[] { ProductColumns.Select(c => c), example.Select((c, i) => i is 5 or 4 or 6 or 11 or 12 or 13 or 14 ? c : Text(c, f)) }, f);
    }

    public static readonly string[] VariantColumns = { "product", "name", "delta", "stock", "sku", "image" };

    public static async Task<byte[]> VariantsAsync(ShopStore store, Format f, CancellationToken ct)
    {
        var rows = new List<List<string>> { VariantColumns.Select(c => c).ToList() };
        var products = (await store.ProductsAsync(false, ct: ct)).Items.ToDictionary(p => p.Id);
        foreach (var v in await store.VariantsOfAsync(products.Keys, ct))
            if (v.Active && products.TryGetValue(v.ProductId, out var p))
                rows.Add(new List<string> { Text(p.Slug, f), Text(v.Name, f), v.PriceDeltaCents == 0 ? "" : Money(v.PriceDeltaCents, f), v.TrackStock ? Number(v.Stock) : "", Text(v.Sku, f), Text(v.Image, f) });
        return Document(rows, f);
    }

    // ---- the import -------------------------------------------------------------------------------------

    public sealed record ImportLine(int Row, string Subject, string Outcome, bool Ok);
    public sealed record ImportReport(bool DryRun, int Created, int Updated, int Skipped, int CategoriesMade, IReadOnlyList<ImportLine> Lines, IReadOnlyList<string> Ignored, string? Fatal = null);

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["slug"] = "slug", ["adresse"] = "slug", ["url"] = "slug",
        ["title"] = "title", ["titel"] = "title", ["name"] = "title", ["produkt"] = "title", ["produktname"] = "title",
        ["summary"] = "summary", ["kurztext"] = "summary", ["kurzbeschreibung"] = "summary",
        ["description"] = "description", ["beschreibung"] = "description",
        ["price"] = "price", ["preis"] = "price", ["compare"] = "compare", ["statt-preis"] = "compare", ["streichpreis"] = "compare", ["tax"] = "tax", ["steuer"] = "tax", ["mwst"] = "tax", ["steuersatz"] = "tax",
        ["sku"] = "sku", ["art.-nr."] = "sku", ["artikelnummer"] = "sku", ["art-nr"] = "sku",
        ["category"] = "category", ["kategorie"] = "category", ["extra_categories"] = "extra_categories", ["weitere kategorien"] = "extra_categories",
        ["tags"] = "tags", ["schlagwörter"] = "tags", ["schlagworte"] = "tags", ["stock"] = "stock", ["bestand"] = "stock", ["weight"] = "weight", ["gewicht"] = "weight",
        ["active"] = "active", ["aktiv"] = "active", ["featured"] = "featured", ["hervorgehoben"] = "featured", ["kind"] = "kind", ["art"] = "kind", ["image"] = "image", ["bild"] = "image",
        ["gallery"] = "gallery", ["galerie"] = "gallery", ["seo_title"] = "seo_title", ["meta-titel"] = "seo_title", ["seo_description"] = "seo_description", ["meta-beschreibung"] = "seo_description",
        ["pickup_only"] = "pickup_only", ["nur abholung"] = "pickup_only", ["abholung"] = "pickup_only",
        ["brand"] = "brand", ["marke"] = "brand", ["hersteller"] = "brand", ["vendor"] = "brand", ["manufacturer"] = "brand",
        ["image_focus"] = "image_focus", ["bildfokus"] = "image_focus", ["fokus"] = "image_focus"
    };

    private static readonly Dictionary<string, string> VariantAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["product"] = "product", ["produkt"] = "product", ["slug"] = "product", ["name"] = "name", ["variante"] = "name", ["delta"] = "delta", ["aufpreis"] = "delta",
        ["stock"] = "stock", ["bestand"] = "stock", ["sku"] = "sku", ["art.-nr."] = "sku", ["image"] = "image", ["bild"] = "image"
    };

    private static bool Truth(string s) => s.Trim().ToLowerInvariant() is "1" or "ja" or "yes" or "true" or "j" or "x" or "wahr";

    /// <summary>
    /// Reads a product file (and optionally a variants file). A product is found by its address (slug; without one it is made from the title): an existing one is updated — only the columns the file HAS,
    /// an empty cell clears an optional field — and an unknown one is created. A category that does not exist is created at the top level. With <paramref name="dryRun"/> nothing is saved: the report says
    /// what would happen, row by row.
    /// </summary>
    /// <summary>The surcharges a variants file sets: (product slug, variant name in lower case) → cents. Rows without a readable surcharge are left out.</summary>
    private static Dictionary<(string Slug, string Name), long> VariantDeltasOf(string? variantsCsv)
    {
        var result = new Dictionary<(string, string), long>();
        if (string.IsNullOrWhiteSpace(variantsCsv)) return result;
        var vt = ShopCsv.Parse(variantsCsv, out _);
        if (vt.Count < 2) return result;
        var vh = vt[0].Select(h => VariantAliases.TryGetValue(h.Trim(), out var c) ? c : "").ToArray();
        int pi = Array.IndexOf(vh, "product"), ni = Array.IndexOf(vh, "name"), di = Array.IndexOf(vh, "delta");
        if (pi < 0 || ni < 0 || di < 0) return result;
        foreach (var row in vt.Skip(1))
        {
            string Cell(int i) => i < row.Length ? ShopCsv.Unguard(row[i].Trim()).Trim() : "";
            if (Cell(di).Length > 0 && Money.TryParse(Cell(di).TrimStart('+'), out var delta)) result[(PluginText.Slugify(Cell(pi)), Cell(ni).ToLowerInvariant())] = delta;
        }
        return result;
    }

    public static async Task<ImportReport> ImportProductsAsync(IPluginContext ctx, ShopStore store, ShopConfig cfg, string? productsCsv, string? variantsCsv, bool dryRun, CancellationToken ct)
    {
        var lines = new List<ImportLine>(); var ignored = new List<string>();
        int created = 0, updated = 0, skipped = 0, catsMade = 0;
        var cats = (await store.CategoriesAsync(ct)).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The article numbers this file gives out: in a dry run nothing is saved, so a second row with the same new number would not see the first one in the database.
        var skusOfFile = new Dictionary<string, string>(StringComparer.Ordinal);
        // The surcharges the variants file of the same import sets, by product and variant name: a product row that lowers the price is checked against THEM —
        // the file may lower a variant's discount in the same go (the variants file is read after the products).
        var deltasOfFile = VariantDeltasOf(variantsCsv);

        if (!string.IsNullOrWhiteSpace(productsCsv))
        {
            var table = ShopCsv.Parse(productsCsv, out _);
            if (table.Count < 2) return new ImportReport(dryRun, 0, 0, 0, 0, lines, ignored, ctx.T("shop.imp.noRows"));
            if (table.Count - 1 > MaxImportRows) return new ImportReport(dryRun, 0, 0, 0, 0, lines, ignored, ctx.T("shop.imp.tooMany", MaxImportRows));
            var header = table[0].Select(h => Aliases.TryGetValue(h.Trim(), out var c) ? c : "").ToArray();
            foreach (var (h, i) in table[0].Select((h, i) => (h, i))) if (header[i].Length == 0 && h.Trim().Length > 0) ignored.Add(h.Trim());
            if (!header.Contains("title") && !header.Contains("slug")) return new ImportReport(dryRun, 0, 0, 0, 0, lines, ignored, ctx.T("shop.imp.needTitle"));
            if (header.Count(h => h == "price") == 0) ignored.Add(ctx.T("shop.imp.noPriceCol"));

            for (var r = 1; r < table.Count; r++)
            {
                var row = table[r];
                // Unguard: the export put a quote in front of a cell a spreadsheet would run as a formula ("-123"); it comes off again here.
                string Cell(string col) { var i = Array.IndexOf(header, col); return i >= 0 && i < row.Length ? ShopCsv.Unguard(row[i].Trim()).Trim() : ""; }
                bool Has(string col) => Array.IndexOf(header, col) >= 0;
                var title = Cell("title");
                var slug = PluginText.Slugify(Cell("slug").Length > 0 ? Cell("slug") : title);
                var subject = title.Length > 0 ? title : slug;
                if (slug.Length == 0) { lines.Add(new(r + 1, subject, ctx.T("shop.imp.skipped", ctx.T("shop.imp.noTitleSlug")), false)); skipped++; continue; }
                if (ShopPublic.ReservedSlugs.Contains(slug)) slug += "-1";
                if (!seen.Add(slug)) { lines.Add(new(r + 1, subject, ctx.T("shop.imp.skipped", ctx.T("shop.imp.dupSlug", slug)), false)); skipped++; continue; }

                var existing = await store.ProductBySlugAsync(slug, ct);
                var p = existing ?? new Product { Slug = slug, Active = true, TaxBp = cfg.DefaultTaxBp };
                string? problem = null;
                if (Has("title") && title.Length > 0) p = p with { Title = title };
                if (existing is null && p.Title.Length == 0) problem = ctx.T("shop.imp.noTitle");
                if (Has("summary")) p = p with { Summary = Cell("summary") };
                if (Has("description")) p = p with { DescriptionHtml = ctx.Site.SanitizeHtml(row.Length > Array.IndexOf(header, "description") ? ShopCsv.Unguard(row[Array.IndexOf(header, "description")]) : "") };
                if (Has("price") && Cell("price").Length > 0)
                {
                    if (Money.TryParse(Cell("price"), out var price) && price >= 0) p = p with { PriceCents = price }; else problem ??= ctx.T("shop.imp.badPrice", Cell("price"));
                }
                else if (existing is null) problem ??= ctx.T("shop.imp.noPrice");
                // A variant keeps its price as a difference to the product's: a lower product price must not take one below 0 (the checkout would give it away).
                if (problem is null && existing is not null && p.PriceCents != existing.PriceCents
                    && (await store.VariantsAsync(existing.Id, true, ct)).FirstOrDefault(v => p.PriceCents + (deltasOfFile.TryGetValue((existing.Slug, v.Name.ToLowerInvariant()), out var d) ? d : v.PriceDeltaCents) < 0) is { } low)
                    problem = ctx.T("shop.imp.variantBelowZero", low.Name);
                if (Has("compare")) { if (Cell("compare").Length == 0) p = p with { CompareCents = 0 }; else if (Money.TryParse(Cell("compare"), out var cmp) && cmp >= 0) p = p with { CompareCents = cmp }; else problem ??= ctx.T("shop.imp.badCompare", Cell("compare")); }
                if (Has("tax") && Cell("tax").Length > 0) { if (Money.TryParsePercent(Cell("tax"), out var bp)) p = p with { TaxBp = bp }; else problem ??= ctx.T("shop.imp.badTax", Cell("tax")); }
                if (Has("sku"))
                {
                    // The article number is the key an ERP finds the article by: never one another article has (an unchanged one of an old duplicate still imports).
                    var sku = Cell("sku");
                    if (sku.Length > 0 && sku != existing?.Sku
                        && ((skusOfFile.TryGetValue(sku, out var owner) && owner != slug) || await store.SkuTakenAsync(sku, existing?.Id ?? 0, 0, ct)))
                        problem ??= ctx.T("shop.imp.skuTaken", sku);
                    else p = p with { Sku = sku };
                }
                if (Has("tags")) p = p with { Tags = ShopTags.Normalise(Cell("tags").Replace('|', ',')) };
                if (Has("stock"))
                {
                    if (Cell("stock").Length == 0) p = p with { TrackStock = false, Stock = 0 };
                    else if (long.TryParse(Cell("stock"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var st) && st >= 0) p = p with { TrackStock = true, Stock = st };
                    else problem ??= ctx.T("shop.imp.badStock", Cell("stock"));
                }
                if (Has("weight") && Cell("weight").Length > 0) { if (int.TryParse(Cell("weight"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) && w >= 0) p = p with { WeightGrams = w }; else problem ??= ctx.T("shop.imp.badWeight", Cell("weight")); }
                if (Has("active") && Cell("active").Length > 0) p = p with { Active = Truth(Cell("active")) };
                if (Has("featured") && Cell("featured").Length > 0) p = p with { Featured = Truth(Cell("featured")) };
                if (Has("pickup_only") && Cell("pickup_only").Length > 0) p = p with { PickupOnly = Truth(Cell("pickup_only")) };
                if (Has("kind") && Cell("kind").Length > 0) p = p with { Kind = Cell("kind").ToLowerInvariant() is "digital" or "download" ? ProductKind.Digital : ProductKind.Physical };
                if (Has("image")) p = p with { Image = ShopPublic.SafeUrl(Cell("image")) };
                // "50% 20%" — empty = the default again; anything else is a problem of the row, never a style written as it came.
                if (Has("image_focus")) { var fo = ShopImages.Clean(Cell("image_focus")); if (fo.Length == 0 && Cell("image_focus").Length > 0) problem ??= ctx.T("shop.imp.badFocus", Cell("image_focus")); else p = p with { ImageFocus = fo }; }
                if (Has("gallery")) p = p with { GalleryJson = new JsonArray(Cell("gallery").Split('|', StringSplitOptions.RemoveEmptyEntries).Select(u => ShopPublic.SafeUrl(u.Trim())).Where(u => u.Length > 0).Select(u => (JsonNode)new JsonObject { ["url"] = u, ["alt"] = "" }).ToArray()).ToJsonString() };
                if (Has("seo_title")) p = p with { SeoTitle = Cell("seo_title").Length > 120 ? Cell("seo_title")[..120] : Cell("seo_title") };
                if (Has("seo_description")) p = p with { SeoDescription = Cell("seo_description").Length > 320 ? Cell("seo_description")[..320] : Cell("seo_description") };
                if (Has("category") && Cell("category").Length > 0) p = p with { Category = await CategoryFor(Cell("category"), r + 1) };
                // A brand by its address or name; one that does not exist yet is made (in a dry run only named). An empty cell takes the brand off.
                if (Has("brand"))
                {
                    var bt = Cell("brand");
                    if (bt.Length == 0) p = p with { Brand = "" };
                    else if (await store.ResolveBrandAsync(bt, !dryRun, ct) is { } br) p = p with { Brand = br.Slug };
                    else p = p with { Brand = PluginText.Slugify(bt) };
                }
                if (Has("extra_categories"))
                {
                    // One after the other: a new category is written and counted, and two at once on the same connection collided.
                    var extra = new List<string>();
                    foreach (var x in Cell("extra_categories").Split('|', StringSplitOptions.RemoveEmptyEntries)) extra.Add(await CategoryFor(x.Trim(), r + 1));
                    p = p with { ExtraCategories = string.Join(",", extra.Where(x => x.Length > 0 && x != p.Category).Distinct()) };
                }

                if (problem is not null) { lines.Add(new(r + 1, subject, ctx.T("shop.imp.skipped", problem), false)); skipped++; continue; }
                if (!dryRun) await store.SaveProductAsync(p, ct);
                if (p.Sku.Length > 0) skusOfFile[p.Sku] = slug;
                if (existing is null) { created++; lines.Add(new(r + 1, p.Title, ctx.T(dryRun ? "shop.imp.wouldCreate" : "shop.imp.created"), true)); }
                else { updated++; lines.Add(new(r + 1, p.Title, ctx.T(dryRun ? "shop.imp.wouldUpdate" : "shop.imp.updated"), true)); }
            }
        }

        if (!string.IsNullOrWhiteSpace(variantsCsv))
        {
            var vt = ShopCsv.Parse(variantsCsv, out _);
            if (vt.Count >= 2 && vt.Count - 1 <= MaxImportRows * 10)
            {
                var vh = vt[0].Select(h => VariantAliases.TryGetValue(h.Trim(), out var c) ? c : "").ToArray();
                if (vh.Contains("product") && vh.Contains("name"))
                    for (var r = 1; r < vt.Count; r++)
                    {
                        var row = vt[r];
                        string Cell(string col) { var i = Array.IndexOf(vh, col); return i >= 0 && i < row.Length ? ShopCsv.Unguard(row[i].Trim()).Trim() : ""; }
                        bool Has(string col) => Array.IndexOf(vh, col) >= 0;
                        var slug = PluginText.Slugify(Cell("product")); var name = Cell("name");
                        var product = await store.ProductBySlugAsync(slug, ct);
                        var inFile = seen.Contains(slug);
                        var subject = $"{slug} / {name}";
                        string Skip(string reason) => ctx.T("shop.imp.varSkipped", reason);
                        if (name.Length == 0 || name.Length > ShopVariants.MaxName) { lines.Add(new(r + 1, subject, Skip(ctx.T("shop.imp.varName")), false)); skipped++; continue; }
                        if (product is null && !(dryRun && inFile)) { lines.Add(new(r + 1, subject, Skip(ctx.T("shop.imp.varNoProduct")), false)); skipped++; continue; }
                        long delta = 0; if (Cell("delta").Length > 0 && !Money.TryParse(Cell("delta").TrimStart('+'), out delta)) { lines.Add(new(r + 1, subject, Skip(ctx.T("shop.imp.badAmount", Cell("delta"))), false)); skipped++; continue; }
                        long? stock = null; if (Cell("stock").Length > 0) { if (long.TryParse(Cell("stock"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) && s >= 0) stock = s; else { lines.Add(new(r + 1, subject, Skip(ctx.T("shop.imp.badStock", Cell("stock"))), false)); skipped++; continue; } }
                        if (product is not null)
                        {
                            // An existing variant changes only in the columns the file HAS (as the product import does): a file without "sku" or "stock" used to clear them.
                            var all = await store.VariantsAsync(product.Id, false, ct);
                            var have = all.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                            var v = (have ?? new Variant { ProductId = product.Id, Sort = all.Count }) with { Name = name, Active = true };
                            if (Has("delta")) v = v with { PriceDeltaCents = delta };
                            if (Has("stock")) v = v with { TrackStock = stock is not null, Stock = stock ?? 0 };
                            if (Has("image")) v = v with { Image = ShopPublic.SafeUrl(Cell("image")) };
                            var sku = Cell("sku");
                            if (Has("sku") && sku.Length > 0 && sku != have?.Sku
                                && ((skusOfFile.TryGetValue(sku, out var owner) && owner != subject) || await store.SkuTakenAsync(sku, 0, have?.Id ?? 0, ct)))
                            { lines.Add(new(r + 1, subject, Skip(ctx.T("shop.imp.skuTaken", sku)), false)); skipped++; continue; }
                            if (Has("sku")) v = v with { Sku = sku };
                            // A variant keeps its price as a difference to the product's; below 0 the checkout would sell it for nothing. Checked when the file sets its
                            // price — a row that only carries the stock of a variant priced so earlier (an export read back) is not skipped for it.
                            if (Has("delta") && product.PriceCents + v.PriceDeltaCents < 0) { lines.Add(new(r + 1, subject, Skip(ctx.T("shop.imp.belowZero")), false)); skipped++; continue; }
                            if (!dryRun) await store.SaveVariantAsync(v, ct);
                            if (v.Sku.Length > 0) skusOfFile[v.Sku] = subject;
                        }
                        lines.Add(new(r + 1, subject, ctx.T(dryRun ? "shop.imp.varWouldSave" : "shop.imp.varSaved"), true));
                    }
                else ignored.Add(ctx.T("shop.imp.varCols"));
            }
        }
        return new ImportReport(dryRun, created, updated, skipped, catsMade, lines, ignored);

        // A category by slug, else by name; a new one at the top level (or, in a dry run, only counted).
        async Task<string> CategoryFor(string text, int row)
        {
            var hit = cats.FirstOrDefault(c => string.Equals(c.Slug, text, StringComparison.OrdinalIgnoreCase)) ?? cats.FirstOrDefault(c => string.Equals(c.Name, text, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit.Slug;
            var slug = PluginText.Slugify(text);
            if (slug.Length == 0 || ShopPublic.ReservedSlugs.Contains(slug)) return "";
            if (!dryRun) await store.AddCategoryAsync(slug, text, cats.Count, ct);
            cats.Add(new Category { Id = -cats.Count - 1, Slug = slug, Name = text });
            catsMade++;
            return slug;
        }
    }
}
