using static MatCMS.Plugin.GuestGuide.GuideText;

namespace MatCMS.Plugin.GuestGuide;

/// <summary>
/// 0.7: the host hears by e-mail what a guest tells through the personal link — today the arrival time (Andrea, Villa Šogi: "ist es möglich, dass eine
/// Nachricht an E-Mail generiert wird, sobald der Gast was eingegeben hat? … ohne separat in die App reinzuschauen"). The address is a setting of its own
/// (empty = no mail, no silent "same as the bookings'": §19's rule); the text is a mail template the host edits in Admin → Mailvorlagen.
/// A mail that cannot go out never touches the guest's answer — it is logged.
/// </summary>
public static class GuideNotify
{
    public const string NotifyKey = "notifyEmail";
    public const string ArrivalTemplate = "guestguide.arrival.host";

    private static MailPlaceholder Ph(string t, string d) => new(t, d);

    /// <summary>German like every other host mail of the store's plugins (the booking plugin's); the host edits it in Admin → Mailvorlagen.</summary>
    public static readonly MailTemplateSpec ArrivalSpec = new(ArrivalTemplate, "Gästemappe: Ankunftszeit mitgeteilt (an den Gastgeber)",
        "Geht an die Adresse aus Gästemappe → Einstellungen, sobald ein Gast im persönlichen Link seine Ankunftszeit mitteilt oder ändert.",
        "Ankunftszeit {{ankunftszeit}} – {{name}}, {{unterkunft}}",
        "{{name}} hat die Ankunftszeit mitgeteilt:\n\n{{unterkunft}}\nAnreise {{anreise}} gegen {{ankunftszeit}} Uhr\nAbreise {{abreise}}\n{{vorher}}\n\nAlle Gästelinks:\n{{admin_link}}\n\n{{website}}\n")
    {
        Placeholders = new[]
        {
            Ph("name", "Name des Gastes, wie im Gästelink (z. B. „Familie Muster“)"), Ph("unterkunft", "Name der Unterkunft"), Ph("anreise", "Anreise (TT.MM.JJJJ)"),
            Ph("abreise", "Abreise (TT.MM.JJJJ)"), Ph("ankunftszeit", "Die mitgeteilte Uhrzeit (HH:MM)"),
            Ph("vorher", "Bei einer Änderung „Vorher: 14:00 Uhr“, sonst leer"), Ph("admin_link", "Der Gästelink im Backoffice"), Ph("website", "Name der Website")
        }
    };

    /// <summary>The addresses of the setting: comma, semicolon or space separated; anything without an "@" is left out.</summary>
    public static IReadOnlyList<string> Addresses(string? setting) =>
        (setting ?? "").Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.Trim()).Where(a => a.Length is > 2 and <= 254 && a.IndexOf('@') > 0 && a.IndexOf('@') < a.Length - 1).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The arrival time of <paramref name="g"/> changed from <paramref name="before"/> to <paramref name="time"/>: tell the host, if an address is set.</summary>
    public static async Task ArrivalTimeAsync(IPluginContext ctx, GuestLink g, Unit unit, string before, string time, CancellationToken ct)
    {
        if (before == time) return;
        var to = Addresses(ctx.Settings.Get(NotifyKey));
        if (to.Count == 0) return;
        var values = new Dictionary<string, string>
        {
            ["name"] = g.Name, ["unterkunft"] = unit.Name, ["anreise"] = GuideGuests.Shown(g.Arrival, "de"), ["abreise"] = GuideGuests.Shown(g.Departure, "de"),
            ["ankunftszeit"] = time, ["vorher"] = before.Length > 0 ? "Vorher: " + before + " Uhr" : "",
            ["admin_link"] = (ctx.Site.Origin ?? "").TrimEnd('/') + GuideAdmin.GuestUrl(g.Id), ["website"] = ctx.Site.Name
        };
        try
        {
            var r = await ctx.Mail.SendAsync(ArrivalTemplate, to, values, ct: ct);
            if (!r.Ok) ctx.Log("Gästemappe: Mail zur Ankunftszeit (Gästelink " + I(g.Id) + ") nicht gesendet: " + r.Error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.Log("Gästemappe: Mail zur Ankunftszeit (Gästelink " + I(g.Id) + ") nicht gesendet: " + ex.Message);
        }
    }
}
