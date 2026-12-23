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
    /// <summary>
    /// The guest of a personal link (its cookie) whose secret window is open today — from the day before arrival to the day of departure. Their unit's
    /// Wi-Fi and way in show on every page of the guide then, as with the card's key.
    /// </summary>
    public GuestLink? Guest { get; init; }
    /// <summary>The languages the guide is offered in (Gästemappe → Sprachen): the site's, or the ones chosen of them.</summary>
    public IReadOnlyList<string> Languages { get; init; } = Array.Empty<string>();

    /// <param name="link">The personal link the page is drawn for (<c>/guide/g/{token}</c>) — its own door code and Wi-Fi (0.8) stand in for its unit's.
    /// Without one, the cookie's guest's do (only in their window, like <see cref="Guest"/>).</param>
    public static async Task<GuideView> LoadAsync(IPluginContext ctx, CancellationToken ct, GuestLink? link = null)
    {
        var store = new GuideStore(ctx.Data);
        var locale = ctx.Locale;
        var def = DefaultLocale(ctx);
        var texts = locale == def ? GuideTexts.None : await store.TextsAsync(locale, ct);
        var guest = await GuestAsync(ctx, ct);
        var own = link ?? guest;
        var extras = await GuideFields.OverlayAsync(ctx.Data, texts, locale, own, ct);
        return new GuideView
        {
            Locale = locale,
            // the times a guest sees: the house's, the unit's own or none (GuideChoices) — from here on every page reads Unit.CheckIn/CheckOut as shown;
            // 0.8: and the guest's own way in and Wi-Fi in place of the unit's, so every page that shows them (unit page, sections, steps) shows the guest's
            Units = (await store.UnitsAsync(ct)).Where(u => u.Active).Select(u => extras(GuideGuests.ForGuest(GuideChoices.WithTimes(ctx, texts.For(u, locale)), own))).ToList(),
            Sections = (await store.SectionsAsync(ct)).Where(s => s.Active).Select(s => texts.For(s, locale)).ToList(),
            Entries = (await store.AllEntriesAsync(ct)).Where(e => e.Active).Select(e => texts.For(e, locale)).ToList(),
            Guest = guest,
            Languages = await GuideChoices.LanguagesAsync(ctx, ct)
        };
    }

    private static async Task<GuestLink?> GuestAsync(IPluginContext ctx, CancellationToken ct)
    {
        var token = ctx.Request.Cookie(GuideGuests.Cookie);
        if (!GuideGuests.LooksLikeToken(token) || GuideAccess.Blocked(ctx)) return null;
        var g = await GuideGuests.FindAsync(ctx.Data, token, ct);
        var today = GuideGuests.Today;
        if (g is null || !GuideGuests.Valid(g, today, GuideGuests.Days(ctx)) || !GuideGuests.SecretsOpen(g, today)) return null;
        return await GuideGuests.FollowStayAsync(ctx, g, ct) is { } current && GuideGuests.SecretsOpen(current, today) ? current : null;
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
            SectionKind.Help => s.Get("host_phone").Length > 0 || GuideChoices.HostWhatsapp(s).Length > 0 || EntriesOf(s, unit).Any(),
            SectionKind.Closing => s.Get("book_url").Length > 0 || s.Get("code").Length > 0 || EntriesOf(s, unit).Any(),
            _ => EntriesOf(s, unit).Any()
        };
    }

    /// <summary>
    /// The host for the quick bar and a personal link's head: phone, the WhatsApp number as chosen (the phone's, its own, none) and name of the first
    /// help section for this unit that has a number.
    /// </summary>
    public (string Phone, string Whatsapp, string Name) Host(Unit? unit)
    {
        foreach (var s in Sections.Where(s => s.Kind == SectionKind.Help && (unit is null ? s.Units.Count == 0 : s.AppliesTo(unit.Id))))
            if (s.Get("host_phone").Length > 0 || GuideChoices.HostWhatsapp(s).Length > 0) return (s.Get("host_phone"), GuideChoices.HostWhatsapp(s), s.Get("host_name"));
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

    public static bool Unlocked(IPluginContext ctx, Unit u, GuestLink? guest = null) => u.Open || !u.HasSecrets || ctx.User.IsAdmin || HasKey(ctx, u) || guest?.UnitId == u.Id;

    /// <summary>The guest came with this unit's card (a cookie with the fingerprint of its CURRENT key).</summary>
    public static bool HasKey(IPluginContext ctx, Unit u) => u.QrKey.Length > 0 && SameText(ctx.Request.Cookie(CookieName(u)), Fingerprint(u.Id, u.QrKey));

    /// <summary>The setting "Unterkünfte für Gäste": <c>all</c> (default) — every guest may look at every unit; <c>own</c> — only the unit whose card was scanned.</summary>
    public const string UnitListKey = "unitList";
    public static bool OwnOnly(IPluginContext ctx) => ctx.Settings.Get(UnitListKey) == "own";

    /// <summary>
    /// May this visitor open the unit's pages? Always with "all"; with "own" only with its card (or for a unit set to "everybody with the address", or for
    /// the admin). Not a secret like the Wi-Fi — the other apartments' pages are simply not the guest's business, and a guest finds their own at once.
    /// </summary>
    public static bool MaySee(IPluginContext ctx, Unit u, GuestLink? guest = null) => !OwnOnly(ctx) || u.Open || ctx.User.IsAdmin || HasKey(ctx, u) || guest?.UnitId == u.Id;

    /// <summary>The answer to a request that carries <c>?k=</c>: always a redirect to the address without it; with the right key it sets the cookie.</summary>
    public static PluginResult Take(IPluginContext ctx, Unit u, string cleanPath)
    {
        var key = ctx.Request.Q("k").Trim();
        var blocked = Blocked(ctx);
        var right = !blocked && u.QrKey.Length > 0 && key.Length > 0 && SameText(key, u.QrKey);
        var result = PluginResult.Redirect(cleanPath).WithHeader("Referrer-Policy", "no-referrer").WithHeader("Cache-Control", "no-store");
        if (right) return result.WithCookie(CookieName(u), Fingerprint(u.Id, u.QrKey), CookieAge);
        if (!blocked && key.Length > 0) CountWrong(ctx);
        return result;
    }

    /// <summary>This address tried too many wrong keys or links in the last hour: nothing it sends is accepted now, not even a right one.</summary>
    public static bool Blocked(IPluginContext ctx) =>
        Wrong.TryGetValue(ctx.Request.ClientIp, out var w) && w.Since > DateTime.UtcNow.AddHours(-1) && w.Count >= MaxWrongPerHour;

    /// <summary>One more wrong card key or personal link from this address (both count together — guessing one or the other is the same game).</summary>
    public static void CountWrong(IPluginContext ctx)
    {
        var now = DateTime.UtcNow;
        Wrong.AddOrUpdate(ctx.Request.ClientIp, _ => (1, now), (_, old) => old.Since > now.AddHours(-1) ? (old.Count + 1, old.Since) : (1, now));
        if (Wrong.Count > 10000) foreach (var k in Wrong.Where(x => x.Value.Since < now.AddHours(-1)).Select(x => x.Key).ToList()) Wrong.TryRemove(k, out _);
    }

    /// <summary>For tests: forget the wrong keys counted so far.</summary>
    public static void Reset() => Wrong.Clear();
}
