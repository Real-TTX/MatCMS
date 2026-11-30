using MatCMS.Plugin;

namespace MatCMS.Plugin.Shop;

/// <summary>Questions several parts of the shop ask the store: the lines of many orders at once, whether a product was ever ordered, whether an article number is taken.</summary>
internal sealed partial class ShopStore
{
    /// <summary>The lines of many orders in a few queries (reports and exports read thousands of orders — one query per order was one too many), by order id.</summary>
    public async Task<Dictionary<long, List<OrderItem>>> ItemsOfOrdersAsync(IEnumerable<long> orderIds, CancellationToken ct = default)
    {
        var result = new Dictionary<long, List<OrderItem>>();
        foreach (var chunk in orderIds.Distinct().Chunk(500))
            foreach (var i in (await T("order_items").QueryAsync(DataQuery.Everything.Where("order_id", DataOp.In, chunk.ToList()).OrderBy("id"), ct)).Select(ItemOf))
                (result.TryGetValue(i.OrderId, out var list) ? list : result[i.OrderId] = new List<OrderItem>()).Add(i);
        return result;
    }

    /// <summary>Whether any order holds this product. Such a product is switched off, never deleted: its files are the downloads customers paid for.</summary>
    public async Task<bool> ProductInOrdersAsync(long productId, CancellationToken ct = default) =>
        await T("order_items").CountAsync(DataQuery.Everything.Eq("product_id", productId), ct) > 0;

    /// <summary>Switches a product off and writes nothing else: the whole row would also write back a stock count an order may just have lowered.</summary>
    public Task SwitchOffProductAsync(long productId, CancellationToken ct = default) =>
        T("products").UpdateAsync(productId, new Dictionary<string, object?> { ["active"] = false, ["updated"] = DateTime.UtcNow }, ct);

    /// <summary>Whether <paramref name="sku"/> already names another product or another variant. The article number is the key an ERP updates stock and prices by
    /// (<see cref="BySkuAsync"/>), so two articles must never share one. A product and its own variants are told apart by the two "except" ids.</summary>
    public async Task<bool> SkuTakenAsync(string sku, long exceptProductId = 0, long exceptVariantId = 0, CancellationToken ct = default)
    {
        if (sku.Length == 0) return false;
        if (await T("products").CountAsync(DataQuery.Everything.Eq("sku", sku).Where("id", DataOp.Ne, exceptProductId), ct) > 0) return true;
        return await T("variants").CountAsync(DataQuery.Everything.Eq("sku", sku).Where("id", DataOp.Ne, exceptVariantId), ct) > 0;
    }
}

/// <summary>The time a customer or an operator reads on a page, a mail or a document.</summary>
internal static class ShopTime
{
    /// <summary>German time (the shop is German law's business — an invoice paid at 00:30 on 1 January is dated 1 January); UTC where the zone is unknown.
    /// The image sets no time zone, so <see cref="DateTime.ToLocalTime"/> is UTC there.</summary>
    public static DateTime Local(DateTime utc)
    {
        try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Berlin.Value); }
        catch { return utc; }
    }

    private static readonly Lazy<TimeZoneInfo> Berlin = new(() => TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
}
