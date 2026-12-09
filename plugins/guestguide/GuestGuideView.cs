using System.Collections.Concurrent;
using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// Everything one page of the guide needs, read once and already in the visitor's language: the active units, sections and entries with their
/// translations laid over the default language's texts. The guide is small (a handful of units, a few dozen entries), so a page reads it whole.
/// </summary>
public sealed class GuideView
{
    public required IReadOnlyList<Unit> Units { get; init; }
    public required IReadOnlyList<Section> Sections { get; init; }
    public required IReadOnlyList<Entry> Entries { get; init; }
    public required string Locale { get; init; }

    public static async Task<GuideView> LoadAsync(IPluginContext ctx, CancellationToken ct)
    {
        var store = new GuideStore(ctx.Data);
        var locale = ctx.Locale;
        var def = DefaultLocale(ctx);
        var texts = locale == def ? GuideTexts.None : await store.TextsAsync(locale, ct);
        return new GuideView
        {
            Locale = locale,
            Units = (await store.UnitsAsync(ct)).Where(u => u.Active).Select(u => texts.For(u, locale)).ToList(),
            Sections = (await store.SectionsAsync(ct)).Where(s => s.Active).Select(s => texts.For(s, locale)).ToList(),
            Entries = (await store.AllEntriesAsync(ct)).Where(e => e.Active).Select(e => texts.For(e, locale)).ToList()
        };
    }

    public static string DefaultLocale(IPluginContext ctx)
    {
        try { return ctx.Site.DefaultCulture; }
        catch (MissingMethodException) { return ctx.Site.Locales.Count > 0 ? ctx.Site.Locales[0] : "de"; }
    }

    /// <summary>The entries of a section for a unit; without a unit (the house page) only those meant for every unit.</summary>
    public IEnumerable<Entry> EntriesOf(Section s, Unit? unit) => Entries.Where(e => e.SectionId == s.Id && (unit is null ? e.Units.Count == 0 : e.AppliesTo(unit.Id)));

    /// <summary>The sections a guest sees for a unit (or the house without a chosen unit): switched on, meant for it, and with something to show.</summary>
    public IReadOnlyList<Section> Visible(Unit? unit) => Sections.Where(s => (unit is null ? s.Units.Count == 0 : s.AppliesTo(unit.Id)) && HasContent(s, unit)).ToList();

    public bool HasContent(Section s, Unit? unit)
    {
        if (s.Intro.Trim().Length > 0 || s.Body.Trim().Length > 0) return true;
        return s.Kind switch
        {
            SectionKind.Apartment => unit is not null,
            SectionKind.Arrival => s.Get("address").Length > 0 || EntriesOf(s, unit).Any() || unit is { Access.Length: > 0 },
            SectionKind.Help => s.Get("host_phone").Length > 0 || s.Get("host_whatsapp").Length > 0 || EntriesOf(s, unit).Any(),
            SectionKind.Closing => s.Get("book_url").Length > 0 || s.Get("code").Length > 0 || EntriesOf(s, unit).Any(),
            _ => EntriesOf(s, unit).Any()
        };
    }

    /// <summary>The host for the quick bar: phone, WhatsApp and name of the first help section that has a number.</summary>
    public (string Phone, string Whatsapp, string Name) Host(Unit? unit)
    {
        foreach (var s in Sections.Where(s => s.Kind == SectionKind.Help && (unit is null ? s.Units.Count == 0 : s.AppliesTo(unit.Id))))
            if (s.Get("host_phone").Length > 0 || s.Get("host_whatsapp").Length > 0) return (s.Get("host_phone"), s.Get("host_whatsapp"), s.Get("host_name"));
        return ("", "", "");
    }
}

/// <summary>
/// The QR key (docs/guestguide-plugin.md §5): the card's link carries <c>?k=</c>; a guest who comes with the right key gets a cookie with a fingerprint of
/// it and is sent on to the address without the key. Wi-Fi password and access code show only with that cookie (or for an open unit, or for the admin).
/// </summary>
public static class GuideAccess
{
    public static string CookieName(Unit u) => "u" + I(u.Id);
    public static readonly TimeSpan CookieAge = TimeSpan.FromDays(30);

    // wrong keys per address: at most 10 an hour, then no key is accepted from it (nothing to guess with). Only strings — nothing that holds the plugin.
    private static readonly ConcurrentDictionary<string, (int Count, DateTime Since)> Wrong = new();
    public const int MaxWrongPerHour = 10;

    public static bool Unlocked(IPluginContext ctx, Unit u) => u.Open || !u.HasSecrets || ctx.User.IsAdmin || HasKey(ctx, u);

    /// <summary>The guest came with this unit's card (a cookie with the fingerprint of its CURRENT key).</summary>
    public static bool HasKey(IPluginContext ctx, Unit u) => u.QrKey.Length > 0 && SameText(ctx.Request.Cookie(CookieName(u)), Fingerprint(u.Id, u.QrKey));

    /// <summary>The setting "Unterkünfte für Gäste": <c>all</c> (default) — every guest may look at every unit; <c>own</c> — only the unit whose card was scanned.</summary>
    public const string UnitListKey = "unitList";
    public static bool OwnOnly(IPluginContext ctx) => ctx.Settings.Get(UnitListKey) == "own";

    /// <summary>
    /// May this visitor open the unit's pages? Always with "all"; with "own" only with its card (or for a unit set to "everybody with the address", or for
    /// the admin). Not a secret like the Wi-Fi — the other apartments' pages are simply not the guest's business, and a guest finds their own at once.
    /// </summary>
    public static bool MaySee(IPluginContext ctx, Unit u) => !OwnOnly(ctx) || u.Open || ctx.User.IsAdmin || HasKey(ctx, u);

    /// <summary>The answer to a request that carries <c>?k=</c>: always a redirect to the address without it; with the right key it sets the cookie.</summary>
    public static PluginResult Take(IPluginContext ctx, Unit u, string cleanPath)
    {
        var key = ctx.Request.Q("k").Trim();
        var ip = ctx.Request.ClientIp;
        var now = DateTime.UtcNow;
        var blocked = Wrong.TryGetValue(ip, out var w) && w.Since > now.AddHours(-1) && w.Count >= MaxWrongPerHour;
        var right = !blocked && u.QrKey.Length > 0 && key.Length > 0 && SameText(key, u.QrKey);
        var result = PluginResult.Redirect(cleanPath).WithHeader("Referrer-Policy", "no-referrer").WithHeader("Cache-Control", "no-store");
        if (right) return result.WithCookie(CookieName(u), Fingerprint(u.Id, u.QrKey), CookieAge);
        if (!blocked && key.Length > 0)
            Wrong.AddOrUpdate(ip, _ => (1, now), (_, old) => old.Since > now.AddHours(-1) ? (old.Count + 1, old.Since) : (1, now));
        if (Wrong.Count > 10000) foreach (var k in Wrong.Where(x => x.Value.Since < now.AddHours(-1)).Select(x => x.Key).ToList()) Wrong.TryRemove(k, out _);
        return result;
    }

    /// <summary>For tests: forget the wrong keys counted so far.</summary>
    public static void Reset() => Wrong.Clear();
}
