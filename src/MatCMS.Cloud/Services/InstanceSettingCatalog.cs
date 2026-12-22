namespace MatCMS.Cloud.Services;

/// <summary>
/// The settings an instance understands, offered as a choice when a key/value row is added.
///
/// <para>Typing a key by hand is how it worked before, and it is the wrong shape of question: the
/// operator is picking from a fixed, known set, and a typo produced a row that looked perfectly fine
/// here and did nothing at all on the site — nothing rejects an unknown key, it simply sits in the
/// instance's settings table forever.</para>
///
/// <para><b>This is a suggestion list, not a contract.</b> The wire contract lives in
/// <c>MatCMS.Shared</c>; these strings are a copy of the CMS's own <c>SettingKeys</c>, and the copy is
/// deliberate. An entry that goes stale costs a wrong suggestion and nothing else — the field still
/// accepts any key, and the instance still applies whatever it is sent. Promoting them to the shared
/// contract would claim a guarantee neither side actually needs.</para>
///
/// <para>What is NOT here matters as much as what is: every key owned by a settings GROUP
/// (<c>smtp.*</c>, <c>translate.*</c>, <c>backup.*</c>, <c>mail.transport</c>) is left out, because
/// the rollout skips those rows unless their group is switched on
/// (<see cref="ProfileService.BuildConfigAsync"/>). Offering one here would let somebody add a free
/// row that can never arrive anywhere, with nothing on screen explaining why.</para>
/// </summary>
public static class InstanceSettingCatalog
{
    /// <param name="Key">The key as the instance stores it.</param>
    /// <param name="Label">What it is, in the operator's words.</param>
    /// <param name="Hint">Only where the key alone is genuinely unclear — otherwise empty.</param>
    /// <param name="Recommended">The value a profile should carry for a site to use everything the cloud offers.
    /// Non-null = a new profile starts with this row, and an existing one is offered to add it. Only for keys whose
    /// right value is the SAME on every site — nothing that depends on a site's own address (canonical URL,
    /// "hinter HTTPS-Proxy": those are set per instance when hosting publishes its domain or host address).</param>
    public sealed record Entry(string Key, string Label, string Hint = "", string? Recommended = null);

    /// <param name="Id">Stable name of the group for its text key (<see cref="Localized"/>).</param>
    public sealed record Group(string Id, string Name, IReadOnlyList<Entry> Entries);

    /// <summary>Grouped the way the CMS's own settings page groups them, so a key is looked for where
    /// the operator last saw it rather than in one alphabetical wall.</summary>
    public static readonly IReadOnlyList<Group> Groups =
    [
        new Group("website", "Website", [
            new Entry("SiteName", "Name der Website"),
            new Entry("LogoUrl", "Logo (URL)"),
            new Entry("LogoDarkUrl", "Logo für den dunklen Admin (URL)"),
            new Entry("FaviconUrl", "Favicon (URL)"),
            new Entry("FooterText", "Fußzeilen-Text"),
            new Entry("ContactRecipient", "Empfänger für Formular-Mails"),
            new Entry("antispam.level", "Spamschutz für Formulare (Standard)",
                "0 = aus, 1 = unsichtbar (empfohlen), 2 = zusätzlich Rechennachweis, 3 = zusätzlich Sicherheitsfrage. Standard für alle Formulare; ein Formular kann eine eigene Stufe wählen.",
                Recommended: "1"),
            new Entry("site.behindHttpsProxy", "Hinter HTTPS-Proxy",
                "1 = an. Nötig, wenn ein Proxy die Verschlüsselung beendet: sonst baut die Website alle absoluten Adressen mit http und ein https-Browser weist sie ab."),
            new Entry("site.canonicalUrl", "Kanonische URL",
                "Pro Website verschieden — als Profilwert nur sinnvoll, wenn wirklich alle Instanzen dieselbe Adresse haben."),
            new Entry("site.embedAuth", "Login im Cloud-iFrame",
                "1 = an. Erlaubt die Anmeldung im eingebetteten Cloud-Rahmen (Cookies SameSite=None; Secure). Erfordert HTTPS auf der Instanz; wirkt nach dem nächsten Neustart der Instanz."),
            new Entry("members.selfRegistration", "Besucher dürfen sich selbst ein Konto anlegen",
                "1 = an. Schaltet die Seite „/registrieren“ frei (E-Mail-Adresse + Passwort, Bestätigung per Link). Aus: Konten legt nur ein Administrator an. Ein Shop legt Konten beim Bestellen unabhängig davon an."),
            new Entry("sso.enabled", "Anmeldung mit Cloud-Konto",
                "1 = an. Zeigt auf der Anmeldeseite den Knopf „Mit Cloud-Konto anmelden“ und schaltet den SSO-Ablauf frei. Wirkt nur, wenn die Instanz mit dieser Cloud verbunden ist; der lokale Login bleibt daneben bestehen.",
                Recommended: "1"),
        ]),
        new Group("security", "Sicherheit", [
            new Entry("security.require2fa", "Zwei-Faktor-Pflicht",
                "1 = an. Admins der Instanz ohne Zwei-Faktor-Authentifizierung werden bei der nächsten Anmeldung zur Einrichtung geführt. Einzelne Konten können 2FA auch freiwillig aktivieren."),
        ]),
        new Group("topbar", "Kopfleiste", [
            new Entry("TopBarLink1Text", "Link 1: Text"),
            new Entry("TopBarLink1Url", "Link 1: Ziel"),
            new Entry("TopBarLink2Text", "Link 2: Text"),
            new Entry("TopBarLink2Url", "Link 2: Ziel"),
        ]),
        new Group("pages", "Seiten & Fehler", [
            new Entry("error.notFoundPage", "Seite für 404"),
            new Entry("error.errorPage", "Seite für Fehler"),
            new Entry("sitemap.enabled", "Sitemap ausliefern", "1 = an, 0 = aus", Recommended: "1"),
        ]),
        new Group("maintenance", "Wartungsmodus", [
            new Entry("maintenance.enabled", "Wartungsmodus", "1 = an, 0 = aus"),
            new Entry("maintenance.title", "Wartungsmodus: Überschrift"),
            new Entry("maintenance.message", "Wartungsmodus: Text"),
        ]),
        new Group("code", "Code & Tracking", [
            new Entry("code.head", "Code vor </head>"),
            new Entry("code.bodyStart", "Code nach <body>"),
            new Entry("code.bodyEnd", "Code vor </body>"),
            new Entry("analytics.ga4", "GA4 Mess-ID", "G-XXXXXXX — erzeugt das Snippet selbst"),
        ]),
        new Group("logs", "Protokoll & Statistik", [
            new Entry("stats.enabled", "Besucherstatistik", "1 = an (Standard), 0 = aus. Ohne Cookies, ohne gespeicherte IP."),
            new Entry("stats.retentionDays", "Statistik aufbewahren (Tage)", "Standard 400"),
            new Entry("log.requests", "Request-Log", "on = jede Anfrage protokollieren, off = nur Fehler"),
            new Entry("log.retentionErrorsDays", "Fehler aufbewahren (Tage)", "Standard 90"),
            new Entry("log.retentionRequestsDays", "Requests aufbewahren (Tage)", "Standard 14"),
        ]),
        new Group("language", "Sprache", [
            new Entry("i18n.default", "Standardsprache",
                "Welche Sprachen eine Website anbietet, wird bewusst nicht verteilt — nur die Voreinstellung."),
        ]),
    ];

    public static IEnumerable<Entry> All => Groups.SelectMany(g => g.Entries);

    /// <summary>The recommended rows (see <see cref="Entry.Recommended"/>).</summary>
    public static IEnumerable<Entry> Recommended => All.Where(e => e.Recommended is not null);

    /// <summary>
    /// A group in the language of the admin UI — for the PAGES only; the API and MCP keep the catalogue's own (German) texts.
    /// The keys are derived: <c>setting.group.{Id}</c>, <c>setting.{Key}.label</c> and <c>setting.{Key}.help</c>. An entry
    /// without a key keeps the text written here.
    /// </summary>
    public static Group Localized(Group group, Localizer t) => group with
    {
        Name = Text(t, $"setting.group.{group.Id}", group.Name),
        Entries = group.Entries.Select(e => e with
        {
            Label = Text(t, $"setting.{e.Key}.label", e.Label),
            Hint = e.Hint.Length == 0 ? "" : Text(t, $"setting.{e.Key}.help", e.Hint),
        }).ToList(),
    };

    // The localizer answers a missing key with the key itself.
    private static string Text(Localizer t, string key, string fallback) => t[key] is var text && text != key ? text : fallback;

    public static Entry? Find(string? key) =>
        key is null ? null : All.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
}
