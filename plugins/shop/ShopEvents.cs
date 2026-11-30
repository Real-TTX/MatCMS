using System.Globalization;
using System.Text.Json.Nodes;
using MatCMS.Plugin;

namespace MatCMS.Plugin.Shop;

/// <summary>What the shop does on its own: the host's account events (an account deleted, exported, confirmed), a payment another plugin reports, the timed upkeep, and the
/// "write a product" operation the cloud and agents may ask for.</summary>
internal static class ShopEvents
{
    private static long IdOf(JsonNode? payload) => payload?["id"] is JsonValue v && v.TryGetValue<long>(out var id) ? id : 0;

    /// <summary>
    /// An account is being deleted. The shop forgets what it can — saved addresses and carts — and unlinks the orders. The ORDERS stay, with their invoices and the address
    /// they were billed to: a seller is bound by law to keep those for years, and that duty is a lawful ground for keeping exactly that data (and no more).
    /// </summary>
    public static async Task EraseAsync(IPluginContext ctx, JsonNode? payload)
    {
        var id = IdOf(payload);
        if (id <= 0) return;
        var store = new ShopStore(ctx.Data);
        await store.DeleteAddressesOfMemberAsync(id);
        await store.DeleteCartsOfMemberAsync(id);
        // A cart a guest asked a reminder for is found by its address: the address goes with the account.
        if ((payload?["email"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant() is { Length: > 0 } mail) await store.DeleteCartsOfEmailAsync(mail);
        await store.UnlinkMemberAsync(id);
        await store.UnlinkWithdrawalsOfMemberAsync(id);
    }

    public static async Task<JsonNode?> ExportAsync(IPluginContext ctx, JsonNode? payload, CancellationToken ct)
    {
        var id = IdOf(payload);
        if (id <= 0) return null;
        // By the account's number only: its address names no orders of its own (a guest order joins the account when the address is confirmed).
        var data = await ShopAccount.ExportAsync(new ShopStore(ctx.Data), id, ct);
        return new JsonObject { ["plugin"] = "shop", ["data"] = data };
    }

    /// <summary>An account's address was confirmed: the orders somebody placed as a guest with that address are theirs now, and show in their account.</summary>
    public static async Task ConfirmedAsync(IPluginContext ctx, JsonNode? payload)
    {
        var id = IdOf(payload);
        var email = (payload?["email"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant();
        if (id > 0 && email.Length > 0) await new ShopStore(ctx.Data).LinkGuestOrdersAsync(email, id);
    }

    /// <summary>
    /// Another plugin's payment provider reports that an order was paid: <c>{ "order": "1001", "ref": "…", "total": 4090, "currency": "EUR" }</c> (total and currency as
    /// <c>shop.payment.start</c> named them). Only an order that was placed with another plugin's method counts — a transfer the operator waits for, or a Stripe or PayPal
    /// order, is paid only by its own provider's word — and when the report names an amount it must be the order's.
    /// </summary>
    public static async Task ExternalPaidAsync(IPluginContext ctx, JsonNode? payload)
    {
        // The order's number as text or as a number (a plugin may send 1042) — never an exception out of a host event.
        var number = (ShopArgs.Text(payload?["order"]) ?? "").Trim();
        var store = new ShopStore(ctx.Data);
        if (number.Length == 0 || await store.OrderByNumberAsync(number) is not { } order) return;
        if (order.PaymentProvider != Payments.ExternalProvider)
        {
            ctx.Log($"Zahlungsmeldung für {order.Number} abgewiesen: die Bestellung wird über „{order.PaymentProvider}“ bezahlt.");
            return;
        }
        var reportedTotal = payload?["total"];
        var reportedCurrency = payload?["currency"];
        // Whole cents, as a number or as text (4090, 4090.0, "4090") — the same reader as the API and the operations; anything else does not match.
        var total = ShopArgs.Whole(reportedTotal, out var t) ? t : (long?)null;
        var currency = reportedCurrency is JsonValue cv && cv.TryGetValue<string>(out var c) ? c : null;
        if (reportedTotal is not null && total != order.TotalCents || reportedCurrency is not null && !string.Equals(currency, order.Currency, StringComparison.OrdinalIgnoreCase))
        {
            await store.AddEventAsync(order.Id, "warning",
                $"Zahlung gemeldet über {total?.ToString(CultureInfo.InvariantCulture) ?? "?"} {currency ?? "?"}, die Bestellung kostet {order.TotalCents} {order.Currency} — nicht als bezahlt übernommen.", "extern", null);
            return;
        }
        await ShopOrders.MarkPaidAsync(ctx, ShopConfig.From(ctx.Settings), order.Id, "extern", "Zahlung gemeldet" + (ShopArgs.Text(payload?["ref"]) is { Length: > 0 } r ? " (" + r + ")" : ""), ShopArgs.Text(payload?["ref"]));
    }

    // ---- upkeep ------------------------------------------------------------------------------------------

    /// <summary>
    /// Every fifteen minutes: an order whose time ran out is cancelled and its stock goes back (for Stripe, Stripe is asked first — the money may have arrived while the
    /// notification did not), an order Stripe has not reported for ten minutes is checked with Stripe, and old carts are dropped.
    /// </summary>
    public static async Task MaintenanceAsync(IPluginContext ctx, CancellationToken ct)
    {
        var cfg = ShopConfig.From(ctx.Settings);
        var store = new ShopStore(ctx.Data);
        var now = DateTime.UtcNow;

        var due = await store.OrdersWhereAsync(DataQuery.Everything.Eq("status", OrderStatus.AwaitingPayment).Where("reserved_until", DataOp.Lt, now).Page(0, 200), ct);
        foreach (var o in due)
        {
            if (o.PaymentProvider == Payments.Stripe) await StripePayments.ReconcileAsync(ctx, cfg, o, ct);
            else if (o.PaymentProvider == Payments.PayPal) await PayPalPayments.ReconcileAsync(ctx, cfg, o, ct);
            var fresh = await store.OrderAsync(o.Id, ct);
            // Still waiting AND still past its time: the check may just have found a payment on its way (a debit) and held the goods for it — that hold stands.
            if (fresh is { Status: OrderStatus.AwaitingPayment } && !(fresh.ReservedUntilUtc > now))
                await ShopOrders.CancelAsync(ctx, cfg, o.Id, "expired", "system", o.PaymentProvider == Payments.Bank ? "Zahlungsfrist abgelaufen" : "Nicht bezahlt, Reservierung abgelaufen", notifyCustomer: o.PaymentProvider == Payments.Bank, ct: ct);
        }

        if (cfg.StripeReady)
        {
            var waiting = await store.OrdersWhereAsync(DataQuery.Everything.Eq("status", OrderStatus.AwaitingPayment).Eq("payment_provider", Payments.Stripe)
                .Where("created", DataOp.Lt, now.AddMinutes(-10)).Where("reserved_until", DataOp.Ge, now).Page(0, 50), ct);
            foreach (var o in waiting) await StripePayments.ReconcileAsync(ctx, cfg, o, ct);
        }
        if (cfg.PayPalReady)
        {
            var waiting = await store.OrdersWhereAsync(DataQuery.Everything.Eq("status", OrderStatus.AwaitingPayment).Eq("payment_provider", Payments.PayPal)
                .Where("created", DataOp.Lt, now.AddMinutes(-10)).Where("reserved_until", DataOp.Ge, now).Page(0, 50), ct);
            foreach (var o in waiting) await PayPalPayments.ReconcileAsync(ctx, cfg, o, ct);
        }
        await ShopReminders.RunAsync(ctx, cfg, store, now, ct);
        await store.DeleteExpiredCartsAsync(ct);
    }

    // ---- the cloud's / an agent's "write a product" ----------------------------------------------------------

    public static async Task<JsonNode?> CreateProductAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        static JsonObject Answer(string status, string message) => new() { ["status"] = status, ["message"] = message };
        // Every value is read tolerantly ("sku": 12345, "publish": "true") and one that cannot be used is ANSWERED: GetValue<string> on a number used to throw, and the
        // agent saw a failure without a reason.
        string Text(string key) => (ShopArgs.Text(o[key]) ?? "").Trim();
        var cfg = ShopConfig.From(ctx.Settings);
        var title = Text("title");
        if (title.Length == 0) return Answer("failed", "Ein Produkt braucht einen Titel.");
        switch (ShopArgs.Cents(o, "price_cents", "price", out var cents, allowNegative: true))
        {
            case null: return Answer("failed", "Der Preis fehlt (price_cents oder price).");
            case false: return Answer("failed", "price_cents / price ist kein Preis (ganze Cent oder \"19,90\").");
        }
        if (cents < 0) return Answer("failed", "Der Preis darf nicht negativ sein.");
        var slug = PluginText.Slugify(Text("slug") is { Length: > 0 } wanted ? wanted : title);
        if (slug.Length == 0 || ShopPublic.ReservedSlugs.Contains(slug)) slug = "produkt-" + Guid.NewGuid().ToString("N")[..6];
        var store = new ShopStore(ctx.Data);
        if (await store.ProductBySlugAsync(slug, ct) is not null) return Answer("skipped-exists", $"Es gibt schon ein Produkt „{slug}“.");
        var bp = cfg.DefaultTaxBp;
        if (o["tax_percent"] is { } tp && !Money.TryParsePercent(tp.ToString(), out bp)) return Answer("failed", "tax_percent ist kein Steuersatz (z. B. 19 oder 7).");
        long? stock = null;
        if (o["stock"] is { } sv)
        {
            if (!ShopArgs.Whole(sv, out var s) || s < 0) return Answer("failed", "stock muss eine ganze Zahl ≥ 0 sein (weglassen = nicht gezählt).");
            stock = s;
        }
        long compare = 0;
        switch (ShopArgs.Cents(o, "compare_cents", "compare_price", out var cmp, allowNegative: true))
        {
            case false: return Answer("failed", "compare_cents / compare_price ist kein Preis.");
            case true: compare = cmp; break;
        }
        // The article number is the key an ERP finds the article by: never one another product or variant already has.
        var sku = Text("sku");
        if (sku.Length > 0 && await store.SkuTakenAsync(sku, ct: ct)) return Answer("failed", $"Die Artikelnummer „{sku}“ hat schon ein anderer Artikel.");
        // A category named by an agent is found by its address and made when it is new, so "put it in Kaffee" just works. (Only now: nothing is made for a call that is refused.)
        var category = "";
        if (Text("category") is { Length: > 0 } catName)
        {
            var catSlug = PluginText.Slugify(catName);
            if (catSlug.Length > 0)
            {
                if (await store.CategoryBySlugAsync(catSlug, ct) is null) await store.AddCategoryAsync(catSlug, catName, (await store.CategoriesAsync(ct)).Count, ct);
                category = catSlug;
            }
        }
        // A brand named by an agent ("Marke: Transrotor") is found by its name or address and made when it is new.
        var brand = Text("brand") is { Length: > 0 } brandName ? (await store.ResolveBrandAsync(brandName, true, ct))?.Slug ?? "" : "";
        var tags = o["tags"] is JsonArray ta ? string.Join(", ", ta.Select(x => x?.ToString() ?? "")) : o["tags"]?.ToString() ?? "";
        var newId = await store.SaveProductAsync(new Product
        {
            Category = category, Brand = brand, Tags = ShopTags.Normalise(tags), Featured = ShopArgs.Flag(o["featured"]) ?? false,
            Slug = slug, Title = title, Summary = Text("summary"), DescriptionHtml = ctx.Site.SanitizeHtml(ShopArgs.Text(o["description_html"])), Image = ShopPublic.SafeUrl(Text("image")),
            Kind = ProductKind.Normalise(Text("kind")), PriceCents = cents, CompareCents = compare > cents ? compare : 0, TaxBp = bp, Sku = sku,
            TrackStock = stock is not null, Stock = stock ?? 0, Active = ShopArgs.Flag(o["publish"]) ?? true
        }, ct);
        var done = Answer("applied", $"Produkt „{title}“ angelegt ({Money.Format(cents, cfg.Currency)}, /shop/{slug}).");
        done["data"] = new JsonObject { ["id"] = newId, ["slug"] = slug };
        // The undo of a product made a moment ago: the assistant's "Rückgängig" removes it again.
        done["undo"] = new JsonObject { ["name"] = "product.remove", ["args"] = new JsonObject { ["id"] = newId } };
        return done;
    }

    /// <summary>The cloud's / an agent's "write a coupon": the same rules as the form (a code that exists is skipped, never overwritten).</summary>
    public static async Task<JsonNode?> CreateCouponAsync(IPluginContext ctx, JsonNode? args, CancellationToken ct)
    {
        var o = args as JsonObject ?? throw new InvalidOperationException("PayloadJson ist kein Objekt.");
        static JsonObject Answer(string status, string message) => new() { ["status"] = status, ["message"] = message };
        var cfg = ShopConfig.From(ctx.Settings);
        // Tolerant readers (a code may come as a number) and the shop's one amount reader: "amount": 24.995 used to become 2 499 500 cents.
        string Text(string key) => (ShopArgs.Text(o[key]) ?? "").Trim();
        var kind = CouponKind.Normalise(Text("kind"));
        long value = 0;
        if (kind == CouponKind.Percent)
        {
            if (!Money.TryParsePercent(o["percent"]?.ToString(), out var bp) || bp <= 0) return Answer("failed", "Ein Prozent-Gutschein braucht \"percent\" zwischen 0 und 100.");
            value = bp;
        }
        else if (kind == CouponKind.Fixed)
        {
            if (ShopArgs.Cents(o, "amount_cents", "amount", out var cents) is not true || cents <= 0) return Answer("failed", "Ein Festbetrag-Gutschein braucht \"amount_cents\" oder \"amount\" größer als 0.");
            value = cents;
        }
        var code = Coupon.NormaliseCode(Text("code"));
        if (code.Length == 0) code = ShopAdminCoupons.RandomCode();
        long min = 0;
        switch (ShopArgs.Cents(o, "min_order_cents", "min_order", out var m))
        {
            case false: return Answer("failed", "\"min_order_cents\" ist kein Betrag.");
            case true: min = m; break;
        }
        DateTime? expires = null;
        if (Text("expires") is { Length: > 0 } ex)
        {
            if (!DateTime.TryParseExact(ex, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return Answer("failed", "\"expires\" muss ein Datum der Form JJJJ-MM-TT sein.");
            expires = DateTime.SpecifyKind(d.AddDays(1).AddSeconds(-1), DateTimeKind.Local).ToUniversalTime();
        }
        var store = new ShopStore(ctx.Data);
        var category = "";
        if (Text("category") is { Length: > 0 } cat)
        {
            var catSlug = PluginText.Slugify(cat);
            if (await store.CategoryBySlugAsync(catSlug, ct) is null) return Answer("failed", $"Die Kategorie „{cat}“ gibt es nicht.");
            category = catSlug;
        }
        var saved = await store.SaveCouponAsync(new Coupon
        {
            Code = code, Kind = kind, Value = value, MinOrderCents = min, Category = category, ExpiresUtc = expires, Note = Text("note"),
            MaxUses = ShopArgs.Whole(o["max_uses"], out var u) && u > 0 ? (int)Math.Min(u, int.MaxValue) : 0,
            OncePerCustomer = ShopArgs.Flag(o["once_per_customer"]) ?? false, Active = true
        }, ct);
        if (!saved.Ok) return Answer("skipped-exists", $"Es gibt schon einen Gutschein {code}.");
        var done = Answer("applied", $"Gutschein {code} angelegt ({ShopCoupons.Describe(ctx, new Coupon { Kind = kind, Value = value }, cfg.Currency)}).");
        done["data"] = new JsonObject { ["id"] = saved.Id, ["code"] = code };
        // The undo: the coupon goes again (or is only switched off, once an order carries it).
        done["undo"] = ShopOpsMore.Undo("coupon.remove", new JsonObject { ["id"] = saved.Id });
        return done;
    }
}
