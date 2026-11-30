using MatCMS.Plugin;

namespace MatCMS.Plugin.Shop;

internal sealed partial class ShopStore
{
    // ---- what the API needs: articles by number, a page of products, stock by line --------------------------------------

    public async Task<Product?> ProductBySkuAsync(string sku, CancellationToken ct = default) =>
        sku.Length > 0 && await T("products").FindAsync(DataQuery.Everything.Eq("sku", sku).OrderBy("id"), ct) is { } r ? await ProductAsync(r.Id, ct) : null;

    public async Task<Variant?> VariantBySkuAsync(string sku, CancellationToken ct = default) =>
        sku.Length > 0 && await T("variants").FindAsync(DataQuery.Everything.Eq("sku", sku).OrderBy("id"), ct) is { } r ? await VariantAsync(r.Id, ct) : null;

    /// <summary>The product an article number names — its own, or one of its variants' (then the variant too).</summary>
    public async Task<(Product? Product, Variant? Variant)> BySkuAsync(string sku, CancellationToken ct = default)
    {
        if (await ProductBySkuAsync(sku, ct) is { } p) return (p, null);
        if (await VariantBySkuAsync(sku, ct) is { } v && await ProductAsync(v.ProductId, ct) is { } owner) return (owner, v);
        return (null, null);
    }

    public async Task<(IReadOnlyList<Product> Items, long Total)> ProductsForApiAsync(DateTime? updatedSince, bool? active, int skip, int take, CancellationToken ct = default)
    {
        var q = DataQuery.Everything;
        if (updatedSince is { } since) q = q.Where("updated", DataOp.Ge, since);
        if (active is { } a) q = q.Eq("active", a);
        var total = await T("products").CountAsync(q, ct);
        var rows = await T("products").QueryAsync(q.OrderBy("id").Page(skip, take), ct);
        return (rows.Select(ProductOf).ToList(), total);
    }

    /// <summary>Stamps a product as changed. A variant's stock and price are part of the product an ERP reads (<c>?updated_since=</c>), so writing a variant stamps its product too.</summary>
    private Task TouchProductAsync(long productId, CancellationToken ct) =>
        T("products").UpdateAsync(productId, new Dictionary<string, object?> { ["updated"] = DateTime.UtcNow }, ct);

    /// <summary>Sets a product's or a variant's count; null stops counting.</summary>
    public async Task SetStockAsync(Product p, Variant? v, long? stock, CancellationToken ct = default)
    {
        var values = new Dictionary<string, object?> { ["track_stock"] = stock is not null, ["stock"] = stock ?? 0 };
        if (v is not null) { await T("variants").UpdateAsync(v.Id, values, ct); await TouchProductAsync(v.ProductId, ct); }
        else { values["updated"] = DateTime.UtcNow; await T("products").UpdateAsync(p.Id, values, ct); }
    }

    /// <summary>Changes a counted stock by <paramref name="delta"/>, atomically and never below 0; null when it is not counted or would fall below 0.</summary>
    public async Task<long?> AddStockAsync(Product p, Variant? v, long delta, CancellationToken ct = default)
    {
        if (v is not null)
        {
            if (!v.TrackStock) return null;
            var left = await T("variants").IncrementAsync(v.Id, "stock", delta, 0, ct);
            if (left is not null) await TouchProductAsync(v.ProductId, ct);
            return left;
        }
        if (!p.TrackStock) return null;
        var now = await T("products").IncrementAsync(p.Id, "stock", delta, 0, ct);
        if (now is not null) await TouchProductAsync(p.Id, ct);
        return now;
    }

    /// <summary>Writes a product's price and/or struck-through price and nothing else: a batch of prices must not write back a stock it read moments ago (a sale in
    /// between would be lost, the piece sold twice).</summary>
    public Task SetPriceAsync(long productId, long? priceCents, long? compareCents, CancellationToken ct = default)
    {
        var values = new Dictionary<string, object?> { ["updated"] = DateTime.UtcNow };
        if (priceCents is { } price) values["price_cents"] = price;
        if (compareCents is { } compare) values["compare_cents"] = Math.Max(0, compare);
        return T("products").UpdateAsync(productId, values, ct);
    }

    /// <summary>Writes a variant's price difference and nothing else (see <see cref="SetPriceAsync"/>).</summary>
    public async Task SetVariantDeltaAsync(Variant v, long deltaCents, CancellationToken ct = default)
    {
        await T("variants").UpdateAsync(v.Id, new Dictionary<string, object?> { ["price_delta"] = deltaCents }, ct);
        await TouchProductAsync(v.ProductId, ct);
    }
}
