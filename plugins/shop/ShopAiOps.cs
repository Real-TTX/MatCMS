using System.Text.Json;
using System.Text.Json.Nodes;

namespace MatCMS.Plugin.Shop;

/// <summary>
/// The catalogue operations the site's AI assistant (and the cloud, MCP) needs besides "write a product": find, read and change products, list
/// and write categories — plus the descriptions of the operations the shop had before. Writes go through the same <see cref="ShopStore"/> calls as the
/// admin's forms, prices are whole cents, an AI's description HTML is sanitised, and every write answers with its <c>undo</c>. A product is never
/// deleted from here (orders and variants hang off it): it is switched off with <c>active: false</c>.
/// </summary>
internal static class ShopAiOps
{
    // ---- descriptions -------------------------------------------------------------------------------------------

    public static readonly PluginOperationSpec ProductList = new("product.list",
        "Produkte finden: id, Adresse, Titel, Preis (Cent, brutto), Kategorie, Schlagwörter, aktiv, Lager.",
        """{"search"?: "text", "category"?: "kategorie-slug", "tag"?: "…", "includeInactive"?: false, "limit"?: 40}""", Writes: false);
    public static readonly PluginOperationSpec ProductRead = new("product.read",
        "Ein Produkt vollständig lesen (Texte, Preise, Bilder, Varianten).", """{"product": "slug"} oder {"id": 12}""", Writes: false);
    public static readonly PluginOperationSpec ProductCreate = new("product.create",
        "Neues Produkt anlegen. Preis brutto: price_cents (Ganzzahl) oder price (\"19,90\"). Eine neue Kategorie wird mit angelegt. image: url aus der Mediathek. description_html: Absätze, Listen, Überschriften.",
        """{"title": "…", "price_cents": 1990, "slug"?, "summary"?, "description_html"?, "image"?: "/uploads/…", "category"?: "Kaffee", "brand"?: "Hersteller", "tags"?: "A, B", "stock"?: 10, "tax_percent"?: 19, "compare_price"?: "24,90", "featured"?: false, "kind"?: "physical|digital", "sku"?, "publish"?: true}""");
    public static readonly PluginOperationSpec ProductUpdate = new("product.update",
        "Ein Produkt ändern; nicht genannte Felder bleiben. active: false nimmt es aus dem Shop (gelöscht wird nie).",
        """{"product": "slug" oder "id": 12, "title"?, "summary"?, "description_html"?, "price_cents"?|"price"?, "compare_cents"?|"compare_price"?, "image"?, "gallery"?: ["/uploads/…"], "category"?: "slug", "brand"?: "Marke (Name oder slug, \"\" = keine)", "tags"?, "pickup_only"?: true, "featured"?, "stock"?: 5|null, "sku"?, "tax_percent"?, "seo_title"?, "seo_description"?, "active"?}""");
    public static readonly PluginOperationSpec CategoryList = new("category.list",
        "Alle Shop-Kategorien als Baum (id, slug, Name, Eltern-id, Bild, Text).", "{}", Writes: false);
    public static readonly PluginOperationSpec CategoryCreate = new("category.create",
        "Neue Kategorie anlegen (parent = slug der übergeordneten, leer = oberste Ebene).",
        """{"name": "…", "slug"?, "parent"?: "slug", "image"?: "/uploads/…", "description"?: "kurzer Text", "tags"?: "…"}""");
    public static readonly PluginOperationSpec CategoryUpdate = new("category.update",
        "Kategorie ändern (Name, Bild, Text, Eltern, Schlagwörter; die Adresse bleibt).",
        """{"category": "slug", "name"?, "parent"?: "slug"|"", "image"?, "description"?, "tags"?}""");
    public static readonly PluginOperationSpec BrandList = new("brand.list",
        "Alle Marken (Hersteller) des Shops: slug, Name, Kurztext, Logo, Website, aktiv, hervorgehoben, Anzahl Produkte.", "{}", Writes: false);
    public static readonly PluginOperationSpec BrandSave = new("brand.save",
        "Marke anlegen oder ändern (gefunden über brand = slug oder Name; neu, wenn es sie nicht gibt). summary: kurzer Text für Galerie und Listen; details_html: ausführlich, NUR auf der Markenseite; logo/image: url aus der Mediathek. Nicht genannte Felder bleiben.",
        """{"brand": "Transrotor", "name"?, "summary"?, "details_html"?, "logo"?: "/uploads/…", "image"?, "website"?: "https://…", "seo_title"?, "seo_description"?, "featured"?: false, "badge"?: "Exklusiv", "active"?: true}""");
    public static readonly PluginOperationSpec BrandRestore = new("brand.restore", "Stellt eine Marke wieder her (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec BrandRemove = new("brand.remove", "Entfernt eine eben angelegte Marke (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec CouponCreate = new("coupon.create",
        "Gutschein anlegen: kind percent (percent 0–100) oder fixed (amount_cents), optional Mindestwert, Kategorie, Ablaufdatum.",
        """{"code"?: "SOMMER10", "kind": "percent|fixed|shipping", "percent"?: 10, "amount_cents"?: 500, "min_order_cents"?: 2000, "category"?: "slug", "expires"?: "2026-12-31", "max_uses"?: 100, "note"?}""");
    public static readonly PluginOperationSpec VariantSet = new("variant.set",
        "Varianten eines Produkts setzen (Größe, Farbe …): gleicher Name = aktualisiert, neuer = angelegt; replace schaltet fehlende ab. Bei einer bestehenden Variante ändert sich nur, was angegeben ist (ein weggelassenes Feld bleibt, wie es ist); stock: null = Bestand nicht zählen.",
        """{"product": "slug", "variants": [{"name": "S / Rot", "delta_cents"?: 0, "stock"?: 5|null, "sku"?, "image"?}], "options"?: {"Größe": ["S","M"], "Farbe": ["Rot"]}, "replace"?: false}""");
    public static readonly PluginOperationSpec AttributeCreate = new("attribute.create",
        "Neue Produkt-Eigenschaft (für Filter und Tabelle): kind choice|text|number|bool.",
        """{"name": "Farbe", "slug"?, "kind": "choice", "options"?: ["Rot","Blau"], "unit"?, "filterable"?: true, "category"?: "slug"}""");
    public static readonly PluginOperationSpec ProductAttributes = new("product.attributes",
        "Einem Produkt Eigenschaftswerte geben (Eigenschafts-slug → Wert; Auswahl darf eine Liste sein).",
        """{"product": "slug", "values": {"farbe": ["Rot"], "gewicht": 1.5}}""");
    public static readonly PluginOperationSpec OrderList = new("order.list",
        "Bestellungen lesen, neueste zuerst – mit Kundendaten, Adressen und Positionen. number = genau EINE Bestellung über ihre Nummer; sonst filtern: status (awaiting_payment, paid, shipped, completed, cancelled, refunded), since = bestellt ab diesem Tag (yyyy-MM-dd, deutsche Zeit), limit = höchstens so viele (1–100, Standard 25). total = wie viele es mit diesen Filtern insgesamt gibt.",
        """{"number"?: "1042", "status"?: "paid", "since"?: "2026-11-01", "limit"?: 25}""", Writes: false, PersonalData: true);
    public static readonly PluginOperationSpec OrderUpdate = new("order.update",
        "Eine Bestellung weiterschalten wie im Admin – nur erlaubte Schritte, sonst kommt der Grund zurück. action: paid (als bezahlt markieren), ship (versendet; tracking = Sendungsnummer, carrier = dhl|dhl-express|dpd|hermes|gls|ups|fedex|post-at|post-ch|custom, notify = Kunden benachrichtigen, Standard true), complete (abschließen), cancel (stornieren; notify = Kunden benachrichtigen, Standard false), note (interne Notiz in den Verlauf, text nötig), tracking (nur Sendungsnummer und Versanddienst speichern, ohne Statuswechsel).",
        """{"number": "1042", "action": "paid|ship|complete|cancel|note|tracking", "tracking"?: "00340434161234567890", "carrier"?: "dhl", "notify"?: false, "text"?: "Per Telefon bestätigt"}""", PersonalData: true);

    public static readonly PluginOperationSpec ProductRestore = new("product.restore", "Stellt ein Produkt aus einer Rückgängig-Aufzeichnung wieder her.", Internal: true);
    public static readonly PluginOperationSpec ProductRemove = new("product.remove", "Entfernt ein eben angelegtes Produkt (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec CategoryRestore = new("category.restore", "Stellt eine Kategorie wieder her (Rückgängig).", Internal: true);
    public static readonly PluginOperationSpec CategoryRemove = new("category.remove", "Entfernt eine eben angelegte Kategorie (Rückgängig).", Internal: true);

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static JsonObject Answer(string status, string message, JsonNode? data = null, JsonNode? undo = null)
    {
        var o = new JsonObject { ["status"] = status, ["message"] = message };
        if (data is not null) o["data"] = data;
        if (undo is not null) o["undo"] = undo;
        return o;
    }

    private static JsonObject Undo(string name, JsonNode args) => new() { ["name"] = name, ["args"] = args };
    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToString()) : null;
    private static bool? Flag(JsonObject o, string key) => ShopArgs.Flag(o[key]);                // true/false, also as text ("false" must not be read as "not sent")

    private static bool Whole(JsonNode? n, out long value) => ShopArgs.Whole(n, out value);

    private static async Task<Product?> FindProductAsync(ShopStore store, JsonObject o, CancellationToken ct)
    {
        if (Whole(o["id"], out var id)) return await store.ProductAsync(id, ct);
        var key = (Str(o, "product") ?? Str(o, "slug") ?? "").Trim();
        if (long.TryParse(key, out id)) return await store.ProductAsync(id, ct);
        return key.Length > 0 ? await store.ProductBySlugAsync(key, ct) : null;
    }

    private static JsonObject Short(Product p) => new()
    {
        ["id"] = p.Id, ["slug"] = p.Slug, ["url"] = ShopUrls.Product(p.Slug), ["title"] = p.Title, ["priceCents"] = p.PriceCents, ["category"] = p.Category,
        ["tags"] = p.Tags, ["active"] = p.Active, ["stock"] = p.TrackStock ? p.Stock : null, ["image"] = p.Image, ["featured"] = p.Featured, ["pickupOnly"] = p.PickupOnly, ["brand"] = p.Brand,
    };

    // ---- products -----------------------------------------------------------------------------------------------

    public static async Task<JsonNode?> ListProductsAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? new JsonObject();
        var limit = Whole(o["limit"], out var l) ? (int)Math.Clamp(l, 1, 200) : 40;
        var (items, total) = await new ShopStore(ctx.Data).FindProductsAsync(new ProductQuery
        {
            ActiveOnly = !(Flag(o, "includeInactive") ?? false), Search = Str(o, "search"), Category = Str(o, "category"), Tag = Str(o, "tag"), SearchIn = "all", Take = limit,
        }, ct);
        return Answer("applied", $"{total} Produkte", new JsonArray(items.Select(p => (JsonNode)Short(p)).ToArray()));
    }

    public static async Task<JsonNode?> ReadProductAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var store = new ShopStore(ctx.Data);
        if (await FindProductAsync(store, args as JsonObject ?? new JsonObject(), ct) is not { } p) return Answer("failed", "Produkt nicht gefunden.");
        var data = Short(p);
        data["summary"] = p.Summary; data["descriptionHtml"] = p.DescriptionHtml; data["compareCents"] = p.CompareCents; data["taxPercent"] = p.TaxBp / 100.0;
        data["sku"] = p.Sku; data["gallery"] = JsonNode.Parse(string.IsNullOrWhiteSpace(p.GalleryJson) ? "[]" : p.GalleryJson); data["kind"] = p.Kind;
        data["seoTitle"] = p.SeoTitle; data["seoDescription"] = p.SeoDescription;
        data["variants"] = new JsonArray((await store.VariantsAsync(p.Id, false, ct)).Select(v => (JsonNode)new JsonObject
        {
            ["name"] = v.Name, ["deltaCents"] = v.PriceDeltaCents, ["stock"] = v.TrackStock ? v.Stock : null, ["sku"] = v.Sku, ["active"] = v.Active,
        }).ToArray());
        return Answer("applied", p.Title, data);
    }

    public static async Task<JsonNode?> UpdateProductAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var store = new ShopStore(ctx.Data);
        if (await FindProductAsync(store, o, ct) is not { } p) return Answer("failed", "Produkt nicht gefunden.");
        // The undo writes the stored row back, not the translated view a read may give.
        var before = JsonSerializer.SerializeToNode(p, ShopJson.Default.Product)!;
        var n = p;
        if (Str(o, "title") is { } t) { if (t.Trim().Length == 0) return Answer("failed", "Ein Produkt braucht einen Titel."); n = n with { Title = t.Trim() }; }
        if (Str(o, "summary") is { } su) n = n with { Summary = su.Trim() };
        if ((Str(o, "description_html") ?? Str(o, "descriptionHtml")) is { } d) n = n with { DescriptionHtml = ctx.Site.SanitizeHtml(d) };
        switch (ShopArgs.Cents(o, "price_cents", "price", out var price, allowNegative: true))
        {
            case false: return Answer("failed", "price_cents / price ist kein Preis (ganze Cent oder \"19,90\").");
            case true: if (price < 0) return Answer("failed", "Der Preis darf nicht negativ sein."); n = n with { PriceCents = price }; break;
        }
        // A variant keeps its price as a difference to the product's: a lower product price must not take one below 0 (the checkout would give it away).
        if (n.PriceCents != p.PriceCents && await ShopArgs.BelowZeroAsync(store, p.Id, n.PriceCents, ct) is { } low)
            return Answer("failed", $"Mit diesem Preis würde die Variante „{low.Name}“ weniger als 0 kosten – erst ihren Aufpreis ändern (variant.set).");
        switch (ShopArgs.Cents(o, "compare_cents", "compare_price", out var cmp, allowNegative: true))
        {
            case false: return Answer("failed", "compare_cents / compare_price ist kein Preis.");
            case true: n = n with { CompareCents = Math.Max(0, cmp) }; break;
        }
        if (o.ContainsKey("image")) n = n with { Image = ShopPublic.SafeUrl(Str(o, "image")) };
        // The form's shape ({url, alt}); a read answers it, so read → update keeps the gallery (plain strings used to be stored, and the next admin save wiped them).
        if (o["gallery"] is JsonArray g) n = n with { GalleryJson = ShopArgs.Gallery(g) };
        if (Str(o, "category") is { } cat)
        {
            var slug = cat.Trim();
            if (slug.Length > 0 && await store.CategoryBySlugAsync(slug, ct) is null) return Answer("failed", $"Die Kategorie „{slug}“ gibt es nicht – erst category.create.");
            n = n with { Category = slug };
        }
        if (o["tags"] is JsonArray ta) n = n with { Tags = ShopTags.Normalise(string.Join(", ", ta.Select(x => x?.ToString() ?? ""))) };
        else if (Str(o, "tags") is { } tags) n = n with { Tags = ShopTags.Normalise(tags) };
        if (Flag(o, "featured") is { } f) n = n with { Featured = f };
        if (Flag(o, "pickup_only") is { } po) n = n with { PickupOnly = po && !n.IsDigital };
        if (Str(o, "brand") is { } bt)
        {
            if (bt.Trim().Length == 0) n = n with { Brand = "" };
            else if (await store.ResolveBrandAsync(bt, false, ct) is { } br) n = n with { Brand = br.Slug };
            else return Answer("failed", $"Die Marke „{bt.Trim()}“ gibt es nicht – erst brand.save.");
        }
        if ((Flag(o, "active") ?? Flag(o, "publish")) is { } a) n = n with { Active = a };
        // null = not counted; anything else must be a count — "5" used to switch counting OFF, and -1 too.
        if (o.ContainsKey("stock"))
        {
            if (o["stock"] is null) n = n with { TrackStock = false };
            else if (Whole(o["stock"], out var st) && st >= 0) n = n with { TrackStock = true, Stock = st };
            else return Answer("failed", "stock muss eine ganze Zahl ≥ 0 oder null (nicht gezählt) sein.");
        }
        if (Str(o, "sku") is { } sku)
        {
            // The article number is the key an ERP finds the article by: never one another product or variant has (an unchanged one of an old duplicate still saves).
            var clean = sku.Trim();
            if (clean.Length > 0 && clean != p.Sku && await store.SkuTakenAsync(clean, p.Id, 0, ct)) return Answer("failed", $"Die Artikelnummer „{clean}“ hat schon ein anderer Artikel.");
            n = n with { Sku = clean };
        }
        if (o["tax_percent"] is { } tp)
        {
            if (!Money.TryParsePercent(tp.ToString(), out var bp)) return Answer("failed", "tax_percent ist kein Steuersatz (z. B. 19 oder 7).");
            n = n with { TaxBp = bp };
        }
        if (Str(o, "seo_title") is { } stt) n = n with { SeoTitle = stt.Trim() };
        if (Str(o, "seo_description") is { } sd) n = n with { SeoDescription = sd.Trim() };
        await store.SaveProductAsync(n with { UpdatedUtc = DateTime.UtcNow }, ct);
        return Answer("applied", $"Produkt „{n.Title}“ geändert.", Short(n), Undo("product.restore", before));
    }

    public static async Task<JsonNode?> RestoreProductAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var p = args.Deserialize(ShopJson.Default.Product) ?? throw new InvalidOperationException("Kein Produkt.");
        var store = new ShopStore(ctx.Data);
        if (await store.ProductAsync(p.Id, ct) is null) return Answer("failed", "Das Produkt gibt es nicht mehr.");
        await store.SaveProductAsync(p, ct);
        return Answer("applied", $"Produkt „{p.Title}“ wiederhergestellt.");
    }

    /// <summary>The undo of a product made a moment ago. Deleted while nothing hangs off it; once an order holds it or a file was added to it since, it is only switched off
    /// — an order keeps its source and a customer's download its file, as everywhere in the shop.</summary>
    public static async Task<JsonNode?> RemoveProductAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? new JsonObject();
        if (!Whole(o["id"], out var id)) return Answer("failed", "id fehlt.");
        var store = new ShopStore(ctx.Data);
        if (await store.ProductAsync(id, ct) is not { } p) return Answer("applied", "Das Produkt gibt es schon nicht mehr.");
        if (await store.ProductInOrdersAsync(id, ct) || (await store.FilesOfProductAsync(id, ct)).Count > 0)
        {
            await store.SwitchOffProductAsync(id, ct);
            return Answer("applied", $"Produkt „{p.Title}“ abgeschaltet – es wurde inzwischen bestellt oder hat Dateien, darum bleibt es erhalten.");
        }
        await store.DeleteProductAsync(id, ct);
        return Answer("applied", "Produkt entfernt.");
    }

    // ---- brands -------------------------------------------------------------------------------------------------

    private static JsonObject BrandJson(Brand x, int products) => new()
    {
        ["id"] = x.Id, ["slug"] = x.Slug, ["name"] = x.Name, ["url"] = ShopUrls.Brand(x.Slug), ["summary"] = x.Summary, ["logo"] = x.Logo, ["image"] = x.Image, ["website"] = x.Website,
        ["active"] = x.Active, ["featured"] = x.Featured, ["badge"] = x.Badge, ["products"] = products,
    };

    public static async Task<JsonNode?> ListBrandsAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var store = new ShopStore(ctx.Data);
        var all = await store.BrandsAsync(false, ct);
        var counts = await store.BrandCountsAsync(false, ct);
        return Answer("applied", $"{all.Count} Marken", new JsonArray(all.Select(x => (JsonNode)BrandJson(x, counts.GetValueOrDefault(x.Slug))).ToArray()));
    }

    public static async Task<JsonNode?> SaveBrandAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var key = (Str(o, "brand") ?? Str(o, "slug") ?? Str(o, "name") ?? "").Trim();
        if (key.Length == 0) return Answer("failed", "Welche Marke? brand fehlt.");
        var store = new ShopStore(ctx.Data);
        var existing = await store.ResolveBrandAsync(key, false, ct);
        var x = existing ?? new Brand { Name = key, Active = true, Sort = (await store.BrandsAsync(false, ct)).Count };
        var before = existing is null ? null : JsonSerializer.SerializeToNode(existing, ShopJson.Default.Brand);
        if (Str(o, "name") is { } name && name.Trim().Length > 0) x = x with { Name = name.Trim() };
        if (Str(o, "summary") is { } su) x = x with { Summary = su.Trim() };
        if ((Str(o, "details_html") ?? Str(o, "detailsHtml")) is { } d) x = x with { DetailsHtml = ctx.Site.SanitizeHtml(d) };
        if (o.ContainsKey("logo")) x = x with { Logo = ShopPublic.SafeUrl(Str(o, "logo")) };
        if (o.ContainsKey("image")) x = x with { Image = ShopPublic.SafeUrl(Str(o, "image")) };
        if (Str(o, "website") is { } w) x = x with { Website = ShopBrands.SafeWebsite(w) };
        if (Str(o, "seo_title") is { } st) x = x with { SeoTitle = st.Trim() };
        if (Str(o, "seo_description") is { } sd) x = x with { SeoDescription = sd.Trim() };
        if (Flag(o, "featured") is { } f) x = x with { Featured = f };
        if (Str(o, "badge") is { } bd) x = x with { Badge = ShopBrands.CleanBadge(bd) };
        if (Flag(o, "active") is { } a) x = x with { Active = a };
        if (existing is null)
        {
            var slug = await store.FreeBrandSlugAsync(Str(o, "slug") ?? x.Name, ct);
            if (slug.Length == 0) return Answer("failed", "Keine gültige Adresse.");
            var id = await store.SaveBrandAsync(x with { Slug = slug }, ct);
            return Answer("applied", $"Marke „{x.Name}“ angelegt ({ShopUrls.Brand(slug)}).", new JsonObject { ["id"] = id, ["slug"] = slug }, Undo("brand.remove", new JsonObject { ["id"] = id }));
        }
        await store.SaveBrandAsync(x, ct);
        return Answer("applied", $"Marke „{x.Name}“ geändert.", BrandJson(x, (await store.BrandCountsAsync(false, ct)).GetValueOrDefault(x.Slug)), Undo("brand.restore", before!));
    }

    public static async Task<JsonNode?> RestoreBrandAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var x = args.Deserialize(ShopJson.Default.Brand) ?? throw new InvalidOperationException("Keine Marke.");
        var store = new ShopStore(ctx.Data);
        if (await store.BrandAsync(x.Id, ct) is null) return Answer("failed", "Die Marke gibt es nicht mehr.");
        await store.SaveBrandAsync(x, ct);
        return Answer("applied", $"Marke „{x.Name}“ wiederhergestellt.");
    }

    public static async Task<JsonNode?> RemoveBrandAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? new JsonObject();
        if (!Whole(o["id"], out var id)) return Answer("failed", "id fehlt.");
        await new ShopStore(ctx.Data).DeleteBrandAsync(id, ct);
        return Answer("applied", "Marke entfernt.");
    }

    // ---- categories ---------------------------------------------------------------------------------------------

    private static JsonObject CategoryJson(Category c) => new()
    {
        ["id"] = c.Id, ["slug"] = c.Slug, ["name"] = c.Name, ["parentId"] = c.ParentId, ["url"] = ShopUrls.Category(c.Slug), ["image"] = c.Image,
        ["description"] = c.Description, ["tags"] = c.Tags,
    };

    public static async Task<JsonNode?> ListCategoriesAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var all = await new ShopStore(ctx.Data).CategoriesAsync(ct);
        return Answer("applied", $"{all.Count} Kategorien", new JsonArray(all.Select(c => (JsonNode)CategoryJson(c)).ToArray()));
    }

    public static async Task<JsonNode?> CreateCategoryAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var name = (Str(o, "name") ?? "").Trim();
        if (name.Length == 0) return Answer("failed", "Eine Kategorie braucht einen Namen.");
        var slug = PluginText.Slugify(Str(o, "slug") ?? name);
        if (slug.Length == 0) return Answer("failed", "Keine gültige Adresse.");
        var store = new ShopStore(ctx.Data);
        if (await store.CategoryBySlugAsync(slug, ct) is not null) return Answer("skipped-exists", $"Die Kategorie „{slug}“ gibt es schon.");
        long parent = 0;
        if ((Str(o, "parent") ?? "").Trim() is { Length: > 0 } ps)
        {
            // An answer, not an exception: the agent reads the reason and can make the parent first.
            if (await store.CategoryBySlugAsync(ps, ct) is not { } pc) return Answer("failed", $"Die übergeordnete Kategorie „{ps}“ gibt es nicht – erst category.create.");
            parent = pc.Id;
        }
        var id = await store.SaveCategoryAsync(new Category
        {
            Slug = slug, Name = name, ParentId = parent, Image = ShopPublic.SafeUrl(Str(o, "image")), Description = (Str(o, "description") ?? "").Trim(),
            Tags = Str(o, "tags") ?? "", Sort = (await store.CategoriesAsync(ct)).Count,
        }, ct);
        return Answer("applied", $"Kategorie „{name}“ angelegt ({ShopUrls.Category(slug)}).", new JsonObject { ["id"] = id, ["slug"] = slug },
            Undo("category.remove", new JsonObject { ["id"] = id }));
    }

    public static async Task<JsonNode?> UpdateCategoryAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var store = new ShopStore(ctx.Data);
        var key = (Str(o, "category") ?? Str(o, "slug") ?? "").Trim();
        if (await store.CategoryBySlugAsync(key, ct) is not { } c) return Answer("failed", $"Die Kategorie „{key}“ gibt es nicht.");
        var before = JsonSerializer.SerializeToNode(c, ShopJson.Default.Category)!;
        var n = c;
        if (Str(o, "name") is { } name && name.Trim().Length > 0) n = n with { Name = name.Trim() };
        if (o.ContainsKey("image")) n = n with { Image = ShopPublic.SafeUrl(Str(o, "image")) };
        if (Str(o, "description") is { } d) n = n with { Description = d.Trim() };
        if (Str(o, "tags") is { } t) n = n with { Tags = t };
        if (Str(o, "parent") is { } ps)
        {
            if (ps.Trim().Length == 0) n = n with { ParentId = 0 };
            else if (await store.CategoryBySlugAsync(ps.Trim(), ct) is { } pc) n = n with { ParentId = pc.Id };
            else return Answer("failed", $"Die übergeordnete Kategorie „{ps.Trim()}“ gibt es nicht – erst category.create.");
        }
        await store.SaveCategoryAsync(n, ct);
        return Answer("applied", $"Kategorie „{n.Name}“ geändert.", CategoryJson(n), Undo("category.restore", before));
    }

    public static async Task<JsonNode?> RestoreCategoryAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var c = args.Deserialize(ShopJson.Default.Category) ?? throw new InvalidOperationException("Keine Kategorie.");
        await new ShopStore(ctx.Data).SaveCategoryAsync(c, ct);
        return Answer("applied", $"Kategorie „{c.Name}“ wiederhergestellt.");
    }

    public static async Task<JsonNode?> RemoveCategoryAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? new JsonObject();
        if (!Whole(o["id"], out var id)) return Answer("failed", "id fehlt.");
        await new ShopStore(ctx.Data).DeleteCategoryAsync(id, ct);
        return Answer("applied", "Kategorie entfernt.");
    }
}
