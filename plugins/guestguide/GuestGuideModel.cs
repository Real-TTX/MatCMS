using System.Text.Json.Nodes;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>The kinds of section: each has its own look on the guest's phone and its own fields in the back office (docs/guestguide-plugin.md §4.2).</summary>
public static class SectionKind
{
    public const string Arrival = "arrival", Apartment = "apartment", Rules = "rules", Help = "help", Places = "places", Closing = "closing", Text = "text";

    public static readonly string[] All = { Arrival, Apartment, Rules, Help, Places, Closing, Text };

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind);

    /// <summary>The Tabler icon a section shows while it has none of its own.</summary>
    public static string DefaultIcon(string kind) => kind switch
    {
        Arrival => "ti-map-pin", Apartment => "ti-home", Rules => "ti-list-check", Help => "ti-lifebuoy", Places => "ti-map-2", Closing => "ti-heart", _ => "ti-info-circle"
    };

    /// <summary>Whether the kind has a list of entries at all (the apartment's section shows the unit's own data).</summary>
    public static bool HasEntries(string kind) => kind is Rules or Help or Places or Closing or Arrival;
}

/// <summary>An apartment, a villa, a room, a finca — what a QR card is printed for. The texts are in the site's default language; <see cref="GuideTexts"/> overlay them.</summary>
public sealed record Unit(long Id, string Slug, string Name, string Summary, string Image, string WifiName, string WifiPass, string Access,
    string CheckIn, string CheckOut, string CheckoutNotes, string Appliances, string SecretMode, string QrKey, bool WifiQr, string Source, long Sort, bool Active,
    string ObTravel = "", string ObCheckin = "", string ObKeys = "", string TimesMode = "")
{
    /// <summary>The secret part is protected by the QR key (default) — the other way is "open": everybody with the address sees it.</summary>
    public bool Open => SecretMode == "open";
    /// <summary>0.9: the host's own fields with a value, as the visitor sees them (<see cref="GuideFields"/>) — filled only by <see cref="GuideView.LoadAsync"/>.</summary>
    public IReadOnlyList<Extra> Extras { get; init; } = Array.Empty<Extra>();
    public bool HasSecrets => WifiPass.Length > 0 || Access.Length > 0 || Extras.Any(e => e.Secret);
    /// <summary>One of the secret fields holds a value entered for this guest alone.</summary>
    public bool HasOwnSecretExtras => Extras.Any(e => e.Secret && e.Own);
}

/// <summary>One tile of the guide's home page.</summary>
public sealed record Section(long Id, string Kind, string Slug, string Title, string Intro, string Body, string Icon, JsonObject Data, IReadOnlyList<long> Units, long Sort, bool Active)
{
    public string Get(string key) => Data[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    /// <summary>For every unit when the list is empty, else only for the units named.</summary>
    public bool AppliesTo(long unitId) => Units.Count == 0 || unitId == 0 || Units.Contains(unitId);
    public string ShownIcon => Icon.Length > 0 ? Icon : SectionKind.DefaultIcon(Kind);
}

/// <summary>A point of a section: a restaurant, a beach, a house rule, an emergency contact, a review button.</summary>
public sealed record Entry(long Id, long SectionId, string Name, string Text, string Category, string Icon, string Image, string Address, string MapUrl,
    string Phone, string Whatsapp, string WebUrl, string Hours, string Distance, string Discount, IReadOnlyList<long> Units, long Sort, bool Active, string MapMode = "")
{
    public bool AppliesTo(long unitId) => Units.Count == 0 || unitId == 0 || Units.Contains(unitId);
}
