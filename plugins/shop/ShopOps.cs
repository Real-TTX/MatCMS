using System.Globalization;
using System.Text.Json.Nodes;
using MatCMS.Plugin;

namespace MatCMS.Plugin.Shop;

/// <summary>
/// What the cloud's agent interface (MCP) can do in a shop beyond writing a product or a coupon: read orders, move an order along, set a product's variants, define attributes and give a product its
/// values. The same rules as the forms — an operation calls the code the admin calls (<see cref="ShopOrders"/>, <see cref="ShopVariants"/>, <see cref="ShopAttributes"/>), never a second implementation.
/// An answer is <c>{ status, message }</c>, and a READ also carries <c>data</c> (the content-op report's result).
/// </summary>
internal static class ShopOps
{
    public const int MaxOrders = 100;

    private static JsonObject Answer(string status, string message, JsonNode? data = null, JsonNode? undo = null)
    {
        var o = new JsonObject { ["status"] = status, ["message"] = message };
        if (data is not null) o["data"] = data;
        if (undo is not null) o["undo"] = undo;
        return o;
    }

    private static string Str(JsonObject o, string key) => (o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : o[key]?.ToString() ?? "").Trim();
    private static bool Flag(JsonObject o, string key, bool def) => ShopArgs.Flag(o[key]) ?? def;
    private static bool Whole(JsonNode? n, out long value) => ShopArgs.Whole(n, out value);

    // ---- orders ----------------------------------------------------------------------------------------------

    private static JsonObject AddressJson(Address a) => new() { ["name"] = a.Name, ["line1"] = a.Line1, ["line2"] = a.Line2, ["zip"] = a.Zip, ["city"] = a.City, ["country"] = a.Country };

    // Fields are only ever ADDED to this shape (an ERP reads it): billingAddress, phone, shippingMethod and the lines' productId/variantId came later.
    private static JsonObject OrderJson(Order o, IReadOnlyList<OrderItem> items) => new()
    {
        ["number"] = o.Number, ["status"] = o.Status, ["createdUtc"] = o.CreatedUtc.ToString("o", CultureInfo.InvariantCulture), ["paidUtc"] = o.PaidUtc?.ToString("o", CultureInfo.InvariantCulture),
        ["email"] = o.Email, ["name"] = o.Name, ["phone"] = o.Phone, ["currency"] = o.Currency, ["subtotalCents"] = o.SubtotalCents, ["discountCents"] = o.DiscountCents, ["shippingCents"] = o.ShippingCents,
        ["taxCents"] = o.TaxCents, ["totalCents"] = o.TotalCents, ["refundedCents"] = o.RefundedCents, ["payment"] = o.PaymentProvider, ["coupon"] = o.CouponCode, ["invoiceNumber"] = o.InvoiceNumber,
        ["carrier"] = o.Carrier, ["tracking"] = o.Tracking, ["note"] = o.Note, ["shippingMethod"] = o.ShippingMethod,
        ["billingAddress"] = AddressJson(o.Billing), ["shippingAddress"] = AddressJson(o.Shipping),
        ["items"] = new JsonArray(items.Select(i => (JsonNode)new JsonObject
        {
            ["title"] = i.Title, ["variant"] = i.VariantTitle, ["sku"] = i.Sku, ["qty"] = i.Qty, ["unitCents"] = i.UnitCents, ["taxBp"] = i.TaxBp, ["lineCents"] = i.LineCents,
            ["productId"] = i.ProductId, ["variantId"] = i.VariantId
        }).ToArray())
    };

    /// <summary>Orders, newest first: optionally of one status, since a day, or ONE order by its number. Customers' names and addresses are in it — the caller needs the
    /// right to customers' data (the operation is <c>PersonalData</c>, the API route <see cref="ApiAccess.PersonalData"/>).</summary>
    public static async Task<JsonNode?> ListOrdersAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? new JsonObject();
        var store = new ShopStore(ctx.Data);
        if (Str(o, "number") is { Length: > 0 } number)
        {
            var one = await store.OrderByNumberAsync(number, ct);
            return one is null ? Answer("failed", $"Keine Bestellung „{number}“.") : Answer("applied", $"Bestellung {one.Number}.", new JsonObject { ["orders"] = new JsonArray(OrderJson(one, await store.ItemsAsync(one.Id, ct))) });
        }
        var status = Str(o, "status");
        if (status.Length > 0 && !OrderStatus.All.Contains(status)) return Answer("failed", $"Unbekannter Status „{status}“. Erlaubt: {string.Join(", ", OrderStatus.All)}.");
        DateTime? since = null;
        if (Str(o, "since") is { Length: > 0 } s)
        {
            if (!DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return Answer("failed", "since muss ein Datum yyyy-MM-dd sein.");
            since = ShopArgs.DayStartUtc(day);
        }
        var limit = Whole(o["limit"], out var l) ? (int)Math.Clamp(l, 1, MaxOrders) : 25;
        // The day is a condition of the query: it used to load EVERY order of the status and filter in memory, and the total ignored it.
        var (found, total) = await store.OrdersAsync(status.Length > 0 ? status : null, null, take: limit, ct: ct, sinceUtc: since);
        var lines = await store.ItemsOfOrdersAsync(found.Select(x => x.Id), ct);
        var list = new JsonArray();
        foreach (var order in found) list.Add(OrderJson(order, lines.TryGetValue(order.Id, out var items) ? items : new List<OrderItem>()));
        return Answer("applied", $"{found.Count} von {total} Bestellung(en).", new JsonObject { ["orders"] = list, ["total"] = total });
    }

    /// <summary>Moves an order along the way the admin does: paid, ship (with carrier and tracking), complete, cancel — or adds a note. A move the order cannot make is refused with the reason, never forced.</summary>
    public static async Task<JsonNode?> UpdateOrderAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var store = new ShopStore(ctx.Data);
        var cfg = ShopConfig.From(ctx.Settings);
        var number = Str(o, "number");
        if (await store.OrderByNumberAsync(number, ct) is not { } order) return Answer("failed", $"Keine Bestellung „{number}“.");
        // Who did it, for the order's history: an API call names its key ("api:ERP Lager"), the agent tools stay "agent".
        var who = Str(o, "by") is { Length: > 0 } by ? by : "agent";
        var action = Str(o, "action").ToLowerInvariant();
        switch (action)
        {
            case "paid":
                return await ShopOrders.MarkPaidAsync(ctx, cfg, order.Id, who, "Per Agent als bezahlt markiert", ct: ct) ? Answer("applied", $"{order.Number} ist bezahlt.") : Answer("failed", $"{order.Number} kann nicht als bezahlt markiert werden (Status {order.Status}).");
            case "ship":
                return await ShopOrders.ShipAsync(ctx, order.Id, Str(o, "tracking"), who, Flag(o, "notify", true), ct, ShopTracking.Clean(Str(o, "carrier")))
                    ? Answer("applied", $"{order.Number} ist versendet.") : Answer("failed", $"{order.Number} kann nicht versendet werden (Status {order.Status}).");
            case "complete":
                return await ShopOrders.CompleteAsync(ctx, order.Id, who, ct) ? Answer("applied", $"{order.Number} ist abgeschlossen.") : Answer("failed", $"{order.Number} kann nicht abgeschlossen werden (Status {order.Status}).");
            case "cancel":
                return await ShopOrders.CancelAsync(ctx, cfg, order.Id, "admin", who, "Per Agent storniert", Flag(o, "notify", false), ct) ? Answer("applied", $"{order.Number} ist storniert.") : Answer("failed", $"{order.Number} kann nicht storniert werden (Status {order.Status}).");
            case "note":
                if (Str(o, "text").Length == 0) return Answer("failed", "Die Notiz ist leer.");
                await store.AddEventAsync(order.Id, "note", Str(o, "text"), who, null, ct);
                return Answer("applied", "Notiz gespeichert.");
            case "tracking":
                await store.UpdateOrderAsync(order.Id, new Dictionary<string, object?> { ["tracking"] = Str(o, "tracking"), ["carrier"] = ShopTracking.Clean(Str(o, "carrier")) }, ct);
                return Answer("applied", "Sendungsnummer gespeichert.");
            default: return Answer("failed", "action muss paid, ship, complete, cancel, note oder tracking sein.");
        }
    }

    // ---- variants ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Sets the variants of a product by its address. <c>variants</c> is a list of <c>{ name, delta_cents|delta, stock, sku, image }</c>; a variant with a known name is updated (it keeps its id, so old orders and carts keep
    /// pointing at it) in the fields the entry NAMES, a new name is added. With <c>replace</c> the variants not in the list are switched off — never deleted, so an order's snapshot still has its source. <c>options</c>
    /// (name → values) is remembered on the product for the storefront's separate pickers.
    /// </summary>
    public static async Task<JsonNode?> SetVariantsAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var store = new ShopStore(ctx.Data);
        var slug = Str(o, "product");
        if (await store.ProductBySlugAsync(slug, ct) is not { } product) return Answer("failed", $"Kein Produkt „{slug}“.");
        if (o["variants"] is not JsonArray list || list.Count == 0) return Answer("failed", "variants fehlt oder ist leer.");
        if (list.Count > ShopVariants.MaxVariants) return Answer("failed", $"Höchstens {ShopVariants.MaxVariants} Varianten.");

        // Every entry is read and checked before anything is written. An existing variant starts from what it IS and changes only what the entry names: an agent that
        // sends a new price used to wipe the SKU an ERP keeps the variant by and stop its stock being counted.
        var existing = (await store.VariantsAsync(product.Id, false, ct)).ToList();
        var wanted = new List<Variant>();
        var skus = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in list.OfType<JsonObject>())
        {
            var name = Str(node, "name");
            if (name.Length == 0 || name.Length > ShopVariants.MaxName) return Answer("failed", $"Ein Variantenname fehlt oder ist länger als {ShopVariants.MaxName} Zeichen.");
            if (wanted.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase))) return Answer("failed", $"Die Variante „{name}“ steht doppelt in der Liste.");
            var have = existing.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
            var v = (have ?? new Variant { ProductId = product.Id, Sort = existing.Count + wanted.Count(w => w.Id == 0) }) with { Name = name, Active = true };
            switch (ShopArgs.Cents(node, "delta_cents", "delta", out var delta, allowNegative: true))
            {
                case false: return Answer("failed", $"Der Aufpreis von „{name}“ ist kein Betrag (delta_cents in ganzen Cent oder delta wie \"2,50\").");
                case true:
                    // A variant keeps its price as a difference to the product's; below 0 the checkout would sell it for nothing. Checked when the price is SET — an
                    // entry that only changes the stock of a variant priced so earlier is not refused for it.
                    if (product.PriceCents + delta < 0) return Answer("failed", $"„{name}“ würde weniger als 0 kosten – ein Abschlag darf höchstens den Produktpreis ({product.PriceCents} Cent) abziehen.");
                    v = v with { PriceDeltaCents = delta }; break;
            }
            if (node.ContainsKey("stock"))
            {
                if (node["stock"] is null) v = v with { TrackStock = false };
                else if (Whole(node["stock"], out var s) && s >= 0) v = v with { TrackStock = true, Stock = s };
                else return Answer("failed", $"stock von „{name}“ muss eine ganze Zahl ≥ 0 oder null (nicht gezählt) sein.");
            }
            if (node.ContainsKey("sku"))
            {
                var sku = Str(node, "sku");
                // The article number is the key an ERP finds the variant by: never one that another article has (an unchanged one of an old duplicate still saves).
                var changed = sku != have?.Sku;
                var once = skus.Add(sku);                                                    // recorded even when unchanged: a CHANGED entry later must not take it
                if (sku.Length > 0 && changed && (!once || await store.SkuTakenAsync(sku, 0, have?.Id ?? 0, ct)))
                    return Answer("failed", $"Die Artikelnummer „{sku}“ hat schon ein anderer Artikel.");
                v = v with { Sku = sku };
            }
            if (node.ContainsKey("image")) v = v with { Image = ShopPublic.SafeUrl(Str(node, "image")) };
            wanted.Add(v);
        }

        // The undo (ShopOpsMore.RestoreVariantsAsync): the variants and the option list as they are before this writes.
        var undo = ShopOpsMore.Undo("variant.restore", await ShopOpsMore.VariantsBeforeAsync(store, product, ct));
        int added = 0, updated = 0, off = 0;
        foreach (var w in wanted)
        {
            await store.SaveVariantAsync(w, ct);
            if (w.Id == 0) added++; else updated++;
        }
        if (Flag(o, "replace", false))
            foreach (var v in existing.Where(v => v.Active && !wanted.Any(w => string.Equals(w.Name, v.Name, StringComparison.OrdinalIgnoreCase))))
            { await store.SaveVariantAsync(v with { Active = false }, ct); off++; }

        if (o["options"] is JsonObject opts)
        {
            var parsed = opts.Take(ShopVariants.MaxOptions).Select(kv => new VariantOption(kv.Key.Trim(), ShopVariants.Split(kv.Value is JsonArray a ? string.Join(",", a.Select(x => x?.ToString() ?? "")) : kv.Value?.ToString()))).Where(x => x.Values.Count > 0 && x.Name.Length > 0).ToList();
            await store.SaveProductAsync(product with { VariantOptions = ShopVariants.OptionsToJson(parsed) }, ct);
        }
        return Answer("applied", $"„{product.Title}“: {added} Variante(n) neu, {updated} aktualisiert" + (off > 0 ? $", {off} abgeschaltet." : "."), undo: undo);
    }

    // ---- attributes ---------------------------------------------------------------------------------------------

    /// <summary>Defines a NEW attribute (add-only: an existing address is skipped).</summary>
    public static async Task<JsonNode?> CreateAttributeAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var store = new ShopStore(ctx.Data);
        var name = Str(o, "name");
        if (name.Length == 0) return Answer("failed", "Eine Eigenschaft braucht einen Namen.");
        var slug = PluginText.Slugify(Str(o, "slug").Length > 0 ? Str(o, "slug") : name);
        if (slug.Length == 0) return Answer("failed", "Aus dem Namen lässt sich keine Adresse ableiten.");
        if (await store.AttributeBySlugAsync(slug, ct) is not null) return Answer("skipped-exists", $"Es gibt schon eine Eigenschaft „{slug}“.");
        var kind = AttributeKind.Normalise(Str(o, "kind"));
        var options = o["options"] is JsonArray oa ? string.Join("\n", oa.Select(x => x?.ToString() ?? "")) : Str(o, "options");
        var category = Str(o, "category");
        if (category.Length > 0)
        {
            var named = category;
            category = PluginText.Slugify(category);
            if (await store.CategoryBySlugAsync(category, ct) is null) return Answer("failed", $"Die Kategorie „{named}“ gibt es nicht.");
        }
        if (kind == AttributeKind.Choice && ShopAttributes.SplitOptions(options).Count == 0) return Answer("failed", "Eine Auswahl-Eigenschaft braucht options.");
        var sort = (await store.AttributesAsync(ct)).Count;
        var newId = await store.SaveAttributeAsync(new ShopAttribute
        {
            Slug = slug, Name = name.Length > 80 ? name[..80] : name, Kind = kind, Options = kind == AttributeKind.Choice ? options : "", Unit = kind == AttributeKind.Number ? Str(o, "unit") : "",
            Filterable = Flag(o, "filterable", true), Category = category, Sort = sort
        }, ct);
        return Answer("applied", $"Eigenschaft „{name}“ ({kind}) angelegt.", new JsonObject { ["id"] = newId, ["slug"] = slug },
            ShopOpsMore.Undo("attribute.remove", new JsonObject { ["id"] = newId }));
    }

    /// <summary>Gives a product its values: <c>values</c> is an object attribute address → value (a choice may be a list; true/false for yes/no). An unknown attribute or a value that is no option of a choice is reported, not stored.</summary>
    public static async Task<JsonNode?> SetProductAttributesAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        var store = new ShopStore(ctx.Data);
        var slug = Str(o, "product");
        if (await store.ProductBySlugAsync(slug, ct) is not { } product) return Answer("failed", $"Kein Produkt „{slug}“.");
        if (o["values"] is not JsonObject values || values.Count == 0) return Answer("failed", "values fehlt oder ist leer.");
        var cats = await store.CategoriesAsync(ct);
        var notes = new List<string>(); var set = 0;
        // The undo (ShopOpsMore.RestoreProductAttributesAsync): the product's values of every attribute named here, as they are before this writes.
        var named = new List<long>();
        foreach (var key in values.Select(kv => kv.Key).ToList())
            if (await store.AttributeBySlugAsync(PluginText.Slugify(key), ct) is { } attribute) named.Add(attribute.Id);
        var undo = await ShopOpsMore.ProductValuesUndoAsync(store, product.Id, named, ct);
        foreach (var (key, node) in values)
        {
            if (await store.AttributeBySlugAsync(PluginText.Slugify(key), ct) is not { } attr) { notes.Add($"„{key}“ ist keine Eigenschaft"); continue; }
            if (!ShopAttributes.AppliesTo(attr, cats, product.Category)) { notes.Add($"„{attr.Slug}“ gilt nicht für die Kategorie des Produkts"); continue; }
            string? text = node switch
            {
                JsonArray arr => string.Join(",", arr.Select(x => x?.ToString() ?? "")),
                JsonValue v when v.TryGetValue<bool>(out var b) => b ? "1" : "",
                null => "",
                _ => node.ToString()
            };
            var stored = ShopAttributes.ReadValues(attr, text, present: text is { Length: > 0 });
            if (stored.Count == 0 && text is { Length: > 0 }) { notes.Add($"„{attr.Slug}“: „{text}“ ist kein gültiger Wert"); continue; }
            await store.SetProductAttrAsync(product.Id, attr.Id, stored, ct);
            set++;
        }
        return Answer(set > 0 ? "applied" : "failed", $"„{product.Title}“: {set} Eigenschaft(en) gesetzt" + (notes.Count > 0 ? "; " + string.Join("; ", notes) : "") + ".",
            undo: set > 0 ? undo : null);
    }
}

/// <summary>
/// How the shop's API and operations read what a caller sends — one reader per kind of value, so an amount means the same in the ERP's PUT, an agent's
/// <c>product.update</c> and a coupon. Tolerant of the shapes JSON gives (a number, a text of digits, a value built in code), strict about what is no value:
/// nothing is guessed from garbage.
/// </summary>
internal static class ShopArgs
{
    /// <summary>A whole number: a JSON integer, a number without a fraction (<c>5.0</c>) or a text of digits (<c>"5"</c>).</summary>
    public static bool Whole(JsonNode? n, out long value)
    {
        value = 0;
        if (n is not JsonValue v) return false;
        if (v.TryGetValue<long>(out value)) return true;
        if (v.TryGetValue<int>(out var i)) { value = i; return true; }
        if (v.GetValueKind() == System.Text.Json.JsonValueKind.Number)
        {
            if (!decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || d != decimal.Truncate(d) || d < long.MinValue || d > long.MaxValue) return false;
            value = (long)d;
            return true;
        }
        return v.TryGetValue<string>(out var s) && long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// An amount in cents. A JSON NUMBER is euros, read exactly as it is written (<c>24.99</c> → 2499, <c>19.990</c> → 1999); one with more than two decimals is no
    /// amount. It must not go through the text reader: to <see cref="Money.TryParse"/> "24.995" is a thousands mark, and 24.995 € became 2 499 500 cents.
    /// A TEXT goes through <see cref="Money.TryParse"/> as always (<c>"19,90"</c>, <c>"1.299,00"</c>).
    /// </summary>
    public static bool Amount(JsonNode? n, out long cents, bool allowNegative = false)
    {
        cents = 0;
        if (n is not JsonValue v) return false;
        if (v.GetValueKind() == System.Text.Json.JsonValueKind.Number)
        {
            if (!decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var euros) || Math.Abs(euros) > 100_000_000_000m) return false;
            var exact = euros * 100;
            if (exact != decimal.Truncate(exact)) return false;
            cents = (long)exact;
        }
        else if (!v.TryGetValue<string>(out var text) || !Money.TryParse(text, out cents)) return false;
        return allowNegative || cents >= 0;
    }

    /// <summary>An amount sent as whole cents (<paramref name="centsKey"/>, wins when both are there) or as money (<paramref name="moneyKey"/>): null when neither is
    /// sent (or JSON null), false when one is sent but holds no amount — a caller answers that, it never passes as "not sent".</summary>
    public static bool? Cents(JsonObject o, string centsKey, string moneyKey, out long cents, bool allowNegative = false)
    {
        cents = 0;
        if (o[centsKey] is { } c) return Whole(c, out cents) && (allowNegative || cents >= 0);
        if (o[moneyKey] is { } m) return Amount(m, out cents, allowNegative);
        return null;
    }

    /// <summary>A text: a JSON string as it is, a number or yes/no as written (<c>"sku": 12345</c> is "12345"); null when it is not there or is a list or object.</summary>
    public static string? Text(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToJsonString()) : null;

    /// <summary>A yes/no: JSON true/false, or the texts and numbers an agent may send for them ("true", "false", "1", "0"); null for anything else.</summary>
    public static bool? Flag(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<bool>(out var b)) return b;
        return (Text(v) ?? "").Trim().ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null };
    }

    /// <summary>
    /// A gallery as the product form keeps it — <c>[{"url", "alt"}]</c> — from a list of addresses or of <c>{url, alt}</c> objects (what a read answers, so read →
    /// write keeps it). Plain strings were stored before, and the admin form, which reads only objects, saved such a gallery away. Unsafe addresses are dropped, at most 30.
    /// </summary>
    public static string Gallery(JsonArray list) => new JsonArray(list
        .Select(x => x is JsonObject g ? (Url: Text(g["url"]) ?? "", Alt: Text(g["alt"]) ?? "") : (Url: Text(x) ?? "", Alt: ""))
        .Select(x => (Url: ShopPublic.SafeUrl(x.Url), Alt: x.Alt.Trim()))
        .Where(x => x.Url.Length > 0).Take(30)
        .Select(x => (JsonNode)new JsonObject { ["url"] = x.Url, ["alt"] = x.Alt }).ToArray()).ToJsonString();

    /// <summary>The first switched-on variant of a product that would cost less than 0 at <paramref name="priceCents"/> (a variant keeps its price as a difference to the
    /// product's, so a lower product price moves it too) — leaving out <paramref name="except"/>; null when none would. The checkout would sell such a variant for nothing.</summary>
    public static async Task<Variant?> BelowZeroAsync(ShopStore store, long productId, long priceCents, CancellationToken ct, ICollection<long>? except = null) =>
        productId <= 0 ? null : (await store.VariantsAsync(productId, true, ct)).FirstOrDefault(v => priceCents + v.PriceDeltaCents < 0 && (except is null || !except.Contains(v.Id)));

    /// <summary>
    /// The first moment of a German calendar day, in UTC — what "since 2026-11-01" and an export's period mean. The image has no time zone, so a "local" midnight was a UTC one
    /// there. <see cref="ShopTime"/> only goes from UTC to German time; a German clock change never happens at midnight (2 and 3 o'clock), so one correction is exact.
    /// </summary>
    public static DateTime DayStartUtc(DateOnly day)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var utc = midnight - (ShopTime.Local(midnight) - midnight);
        return DateTime.SpecifyKind(midnight - (ShopTime.Local(utc) - utc), DateTimeKind.Utc);
    }
}
