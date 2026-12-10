namespace MatCMS.Plugin.GuestGuide;

/// <summary>The texts of 0.5 (docs/guestguide-plugin.md §19): the explicit choices, the reordered back office, the onboarding and language pages.</summary>
public static partial class GuideStrings
{
    private static readonly (string Key, string De, string En)[] ConfigRows =
    [
        // the section's menu
        ("guestguide.nav.content", "Inhalt", "Content"),
        ("guestguide.nav.guests", "Gäste", "Guests"),
        ("guestguide.nav.onsite", "Vor Ort", "On site"),
        ("guestguide.nav.settings", "Einstellungen", "Settings"),
        ("guestguide.admin.onboardingNav", "Onboarding", "Onboarding"),
        ("guestguide.admin.languages", "Sprachen", "Languages"),
        ("guestguide.admin.settingsNav", "Allgemein", "General"),

        // the settings' groups
        ("guestguide.set.groupLook", "Darstellung", "Display"),
        ("guestguide.set.groupStay", "Aufenthalt & Karten-Dienst", "Stay & map service"),
        ("guestguide.set.groupCards", "QR-Karten", "QR cards"),
        ("guestguide.set.groupLinks", "Gästelinks", "Guest links"),
        ("guestguide.set.quickbar", "Schnellleiste einer Unterkunft", "Quick bar of a unit"),
        ("guestguide.set.quickbarHelp", "Was oben auf der Startseite einer Unterkunft steht. Ein Punkt erscheint nur, wenn er auch ausgefüllt ist.",
            "What sits at the top of a unit's home page. A piece shows only when it is filled in, too."),
        ("guestguide.set.quickWifi", "WLAN", "Wi-Fi"),
        ("guestguide.set.quickTimes", "Check-in- und Check-out-Zeit", "Check-in and check-out time"),
        ("guestguide.set.quickHost", "Gastgeber (Anrufen, WhatsApp) – aus dem ersten Abschnitt „Hilfe & Notfall“", "Host (call, WhatsApp) – from the first \"Help & emergency\" section"),
        ("guestguide.set.checkIn", "Check-in ab (Haus)", "Check-in from (house)"),
        ("guestguide.set.checkOut", "Check-out bis (Haus)", "Check-out by (house)"),
        ("guestguide.set.houseTimesHelp", "Gelten für jede Unterkunft mit „Zeiten wie das Haus“. Leer = keine Zeit anzeigen.",
            "Apply to every unit set to \"Times of the house\". Empty = no time shown."),
        ("guestguide.set.mapProvider", "Karten-Dienst für Routen aus der Adresse", "Map service for routes from the address"),
        ("guestguide.set.mapProviderHelp", "Öffnet die Route bei „Route aus der Adresse“. Ein eigener Link eines Ortes bleibt, wie er ist.",
            "Opens the route for \"Route from the address\". A place's own link stays as it is."),

        // choices
        ("guestguide.field.timesMode", "Check-in und Check-out", "Check-in and check-out"),
        ("guestguide.field.timesModeHelp", "Die Zeiten des Hauses stehen unter Einstellungen → Aufenthalt.", "The house's times are under Settings → Stay."),
        ("guestguide.times.house", "Wie das Haus ({0})", "Times of the house ({0})"),
        ("guestguide.times.houseEmpty", "noch keine eingetragen", "none entered yet"),
        ("guestguide.times.own", "Eigene Zeiten", "Times of its own"),
        ("guestguide.times.none", "Keine Zeiten anzeigen", "Show no times"),
        ("guestguide.field.ownTimesHelp", "Nur bei „Eigene Zeiten“.", "Only with \"Times of its own\"."),
        ("guestguide.admin.times", "Check-in – Check-out", "Check-in – check-out"),
        ("guestguide.admin.timesOfHouse", "Haus", "house"),
        ("guestguide.field.whatsappMode", "WhatsApp", "WhatsApp"),
        ("guestguide.field.whatsappModeHelp", "Der WhatsApp-Knopf für Gäste. Ohne WhatsApp: „Kein WhatsApp“.", "The WhatsApp button for guests. Without WhatsApp: \"No WhatsApp\"."),
        ("guestguide.wa.phone", "Gleiche Nummer wie das Telefon", "The same number as the phone"),
        ("guestguide.wa.own", "Eigene WhatsApp-Nummer", "A WhatsApp number of its own"),
        ("guestguide.wa.none", "Kein WhatsApp", "No WhatsApp"),
        ("guestguide.field.emergencyMode", "Notruf-Knopf", "Emergency button"),
        ("guestguide.sos.on", "Zeigen", "Show"),
        ("guestguide.sos.none", "Nicht zeigen", "Don't show"),
        ("guestguide.field.emergencyHelp", "112 gilt in der ganzen EU. Nur bei „Zeigen“.", "112 works all over the EU. Only with \"Show\"."),
        ("guestguide.field.mapMode", "Route-Knopf", "Route button"),
        ("guestguide.field.mapModeHelp", "Den Karten-Dienst für „aus der Adresse“ wählen Sie unter Einstellungen → Aufenthalt.", "Choose the map service for \"from the address\" under Settings → Stay."),
        ("guestguide.map.address", "Route aus der Adresse ({0})", "Route from the address ({0})"),
        ("guestguide.map.own", "Eigener Link", "A link of its own"),
        ("guestguide.map.none", "Kein Route-Knopf", "No route button"),
        ("guestguide.admin.forAll", "Für alle Unterkünfte", "For every unit"),
        ("guestguide.admin.forSome", "Nur für ausgewählte", "Only for the ones chosen"),

        // cards of the editors
        ("guestguide.admin.cardGeneral", "Allgemein", "General"),
        ("guestguide.admin.cardShown", "Anzeige", "Display"),
        ("guestguide.admin.cardContent", "Inhalt", "Content"),
        ("guestguide.admin.cardRoute", "Adresse & Route", "Address & route"),
        ("guestguide.admin.cardHost", "Gastgeber", "Host"),
        ("guestguide.admin.cardEmergency", "Notruf", "Emergency"),
        ("guestguide.admin.cardRebook", "Wieder buchen", "Book again"),
        ("guestguide.admin.rebookHelp", "Die Karte erscheint, sobald ein Link oder ein Code eingetragen ist.", "The card shows as soon as a link or a code is entered."),
        ("guestguide.admin.cardEntry", "Eintrag", "Entry"),
        ("guestguide.admin.cardPlace", "Lage & Öffnungszeiten", "Location & opening hours"),
        ("guestguide.admin.cardContact", "Kontakt", "Contact"),
        ("guestguide.admin.onboardingCard", "Onboarding", "Onboarding"),
        ("guestguide.admin.translation", "Übersetzung", "Translation"),
        ("guestguide.admin.source", "Herkunft", "Origin"),
        ("guestguide.admin.cardSettings", "Einstellungen der Karten", "Card settings"),
        ("guestguide.admin.backToUnits", "Zur Liste", "To the list"),
        ("guestguide.admin.backToSections", "Zur Liste", "To the list"),
        ("guestguide.admin.backTo", "Zurück zu „{0}“", "Back to \"{0}\""),
        ("guestguide.admin.guestLinkField", "Link", "Link"),
        ("guestguide.field.summaryHelp", "Eine Zeile unter dem Namen (Stockwerk, Zimmer, Terrasse).", "One line under the name (floor, rooms, terrace)."),
        ("guestguide.field.wifiPassHelp", "Sehen nur Gäste mit dem QR-Link oder einem Gästelink (ab dem Tag vor der Anreise).",
            "Only guests with the QR link or a guest link (from the day before arrival) see it."),
        ("guestguide.field.bodyHelp", "Erscheint unter dem Inhalt des Abschnitts.", "Shows below the section's content."),
        ("guestguide.field.houseAddressHelp", "Die Adresse des Hauses – mit Route und „Adresse kopieren“.", "The house's address – with route and \"copy address\"."),
        ("guestguide.field.entryWhatsappHelp", "Nur wenn der Ort WhatsApp hat – leer = kein WhatsApp-Knopf. Mit Ländervorwahl.",
            "Only when the place has WhatsApp – empty = no WhatsApp button. With the country code."),

        // errors
        ("guestguide.err.choice", "Ungültige Auswahl für „{0}“.", "Invalid choice for \"{0}\"."),
        ("guestguide.err.timesMissing", "„Eigene Zeiten“ gewählt, aber keine Zeit eingetragen. Bitte eine Zeit eintragen oder „Keine Zeiten anzeigen“ wählen.",
            "\"Times of its own\" chosen, but no time entered. Please enter a time or choose \"Show no times\"."),
        ("guestguide.err.whatsappMissing", "„Eigene WhatsApp-Nummer“ gewählt, aber keine Nummer eingetragen.", "\"A WhatsApp number of its own\" chosen, but no number entered."),
        ("guestguide.err.emergencyMissing", "Notruf-Knopf ohne Nummer. Bitte eine Nummer eintragen (z. B. 112) oder „Nicht zeigen“ wählen.",
            "Emergency button without a number. Please enter one (e.g. 112) or choose \"Don't show\"."),
        ("guestguide.err.mapMissing", "„Eigener Link“ gewählt, aber kein https-Link eingetragen.", "\"A link of its own\" chosen, but no https link entered."),
        ("guestguide.err.noUnitChosen", "„Nur für ausgewählte“ gewählt, aber keine Unterkunft angehakt.", "\"Only for the ones chosen\" chosen, but no unit ticked."),

        // onboarding page
        ("guestguide.admin.step", "Schritt", "Step"),
        ("guestguide.admin.stepsHelp", "Die Schritte eines persönlichen Gästelinks, in dieser Reihenfolge. Ein eingeschalteter Schritt ohne Inhalt erscheint nicht.",
            "The steps of a personal guest link, in this order. A step switched on without content does not show."),
        ("guestguide.steps.travel.from", "Anfahrt der Unterkunft, Adresse und Punkte aus „Ankommen“, Check-in-Zeit", "The unit's way here, address and points of \"Arrival\", check-in time"),
        ("guestguide.steps.time.from", "Formular für die Ankunftszeit (bis zum Anreisetag)", "Form for the arrival time (until the day of arrival)"),
        ("guestguide.steps.checkin.from", "Online-Check-in einer Direktbuchung und der Check-in-Text der Unterkunft", "Online check-in of a direct booking and the unit's check-in text"),
        ("guestguide.steps.keys.from", "Schlüsselübergabe der Unterkunft und der Zugang (ab dem Tag vor der Anreise)", "The unit's key handover and the access (from the day before arrival)"),
        ("guestguide.steps.stay.from", "WLAN, Hausregeln und alle Abschnitte", "Wi-Fi, house rules and every section"),
        ("guestguide.steps.departure.from", "Check-out-Zeit, Hinweise zur Abreise, „Danke & bis bald“", "Check-out time, notes for leaving, \"Thank you & see you\""),

        // languages page
        ("guestguide.admin.languagesCard", "Sprachen der Gästemappe", "Languages of the guide"),
        ("guestguide.admin.languagesHelp", "Gäste sehen die Gästemappe in diesen Sprachen der Website. {0} ist die Standardsprache und immer dabei – in ihr stehen alle Texte, die anderen Sprachen fallen auf sie zurück. Eine abgewählte Sprache führt Gäste zur Standardsprache.",
            "Guests see the guide in these languages of the site. {0} is the default language and always included – all texts are written in it, the other languages fall back on it. A language not chosen leads guests to the default language."),
        ("guestguide.admin.languagesTranslations", "Was in den gewählten Sprachen noch fehlt, zeigt die Übersicht der Übersetzungen.", "The translations overview shows what is still missing in the languages chosen."),
        ("guestguide.admin.oneLanguageSite", "Die Website hat nur eine Sprache.", "The site has one language.")
    ];
}
