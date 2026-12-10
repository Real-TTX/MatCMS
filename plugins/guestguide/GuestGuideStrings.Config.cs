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
        ("guestguide.admin.onboardingNav", "Ablauf Gästelink", "Guest link steps"),
        ("guestguide.admin.languages", "Sprachen", "Languages"),
        ("guestguide.admin.settingsNav", "Allgemein", "General"),
        ("guestguide.admin.chosenUnits", "Ausgewählte Unterkünfte", "Units chosen"),
        ("guestguide.admin.sourceBooking", "Buchungen", "Bookings"),

        // the settings' groups
        ("guestguide.set.groupLook", "Allgemein", "General"),
        ("guestguide.set.groupStay", "Aufenthalt", "Stay"),
        ("guestguide.set.groupCards", "QR-Karten & Gästelinks", "QR cards & guest links"),
        ("guestguide.set.quickbar", "Schnellleiste einer Unterkunft", "Quick bar of a unit"),
        ("guestguide.set.quickbarHelp", "Was oben auf der Startseite einer Unterkunft steht. Ein Punkt erscheint nur, wenn er auch ausgefüllt ist.",
            "What sits at the top of a unit's home page. A piece shows only when it is filled in, too."),
        ("guestguide.set.quickWifi", "WLAN", "Wi-Fi"),
        ("guestguide.set.quickTimes", "Check-in- und Check-out-Zeit", "Check-in and check-out time"),
        ("guestguide.set.quickHost", "Gastgeber (Anrufen, WhatsApp) – aus dem ersten Abschnitt „Hilfe & Notfall“", "Host (call, WhatsApp) – from the first \"Help & emergency\" section"),
        ("guestguide.set.checkIn", "Check-in ab (Zeit des Hauses)", "Check-in from (house time)"),
        ("guestguide.set.checkOut", "Check-out bis (Zeit des Hauses)", "Check-out by (house time)"),
        ("guestguide.set.houseTimesHelp", "Gelten für jede Unterkunft mit „Wie das Haus“. Leer = keine Zeit.", "Apply to every unit set to \"Times of the house\". Empty = no time."),
        ("guestguide.set.mapProvider", "Karten-Dienst für Routen aus der Adresse", "Map service for routes from the address"),
        ("guestguide.set.mapProviderHelp", "Öffnet die Route bei „Route aus der Adresse“. Ein eigener Link eines Ortes bleibt, wie er ist.",
            "Opens the route for \"Route from the address\". A place's own link stays as it is."),

        // choices
        ("guestguide.field.timesMode", "Check-in und Check-out", "Check-in and check-out"),
        ("guestguide.field.timesModeHelp", "Die Zeiten des Hauses: Einstellungen → Allgemein → Aufenthalt.", "The house's times: Settings → General → Stay."),
        ("guestguide.times.house", "Wie das Haus ({0})", "Times of the house ({0})"),
        ("guestguide.times.houseEmpty", "noch keine eingetragen", "none entered yet"),
        ("guestguide.times.own", "Eigene Zeiten", "Own times"),
        ("guestguide.times.none", "Keine Zeiten anzeigen", "Show no times"),
        ("guestguide.field.ownTimesHelp", "Nur bei „Eigene Zeiten“.", "Only with \"Own times\"."),
        ("guestguide.admin.times", "Check-in – Check-out", "Check-in – check-out"),
        ("guestguide.admin.timesOfHouse", "Haus", "house"),
        ("guestguide.field.whatsappMode", "WhatsApp", "WhatsApp"),
        ("guestguide.field.whatsappModeHelp", "Der WhatsApp-Knopf für Gäste. Ohne WhatsApp: „Kein WhatsApp“.", "The WhatsApp button for guests. Without WhatsApp: \"No WhatsApp\"."),
        ("guestguide.wa.phone", "Gleiche Nummer wie das Telefon", "The same number as the phone"),
        ("guestguide.wa.own", "Eigene WhatsApp-Nummer", "Own WhatsApp number"),
        ("guestguide.wa.none", "Kein WhatsApp", "No WhatsApp"),
        ("guestguide.field.emergencyMode", "Notruf-Knopf", "Emergency button"),
        ("guestguide.sos.on", "Zeigen", "Show"),
        ("guestguide.sos.none", "Nicht zeigen", "Don't show"),
        ("guestguide.field.emergencyHelp", "112 gilt in der ganzen EU. Nur bei „Zeigen“.", "112 works all over the EU. Only with \"Show\"."),
        ("guestguide.field.mapMode", "Route-Knopf", "Route button"),
        ("guestguide.field.mapModeHelp", "Den Karten-Dienst wählen Sie unter Einstellungen → Allgemein → Aufenthalt.", "Choose the map service under Settings → General → Stay."),
        ("guestguide.map.address", "Route aus der Adresse ({0})", "Route from the address ({0})"),
        ("guestguide.map.own", "Eigener Link", "Own link"),
        ("guestguide.map.none", "Kein Route-Knopf", "No route button"),
        ("guestguide.admin.forAll", "Für alle Unterkünfte", "For every unit"),
        ("guestguide.admin.forSome", "Nur für ausgewählte", "Only the ones chosen"),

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
        ("guestguide.admin.onboardingCard", "Ablauf Gästelink", "Guest link steps"),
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
        ("guestguide.err.timesMissing", "„Eigene Zeiten“ gewählt, aber keine Zeit eingetragen. Bitte eine Zeit eintragen oder „Keine Zeiten anzeigen“ wählen.", "\"Own times\" chosen, but no time entered. Please enter a time or choose \"Show no times\"."),
        ("guestguide.err.whatsappMissing", "„Eigene WhatsApp-Nummer“ gewählt, aber keine Nummer eingetragen.", "\"Own WhatsApp number\" chosen, but no number entered."),
        ("guestguide.err.emergencyMissing", "Notruf-Knopf ohne Nummer. Bitte eine Nummer eintragen (z. B. 112) oder „Nicht zeigen“ wählen.",
            "Emergency button without a number. Please enter one (e.g. 112) or choose \"Don't show\"."),
        ("guestguide.err.mapMissing", "„Eigener Link“ gewählt, aber kein gültiger https-Link eingetragen.", "\"Own link\" chosen, but no valid https link entered."),
        ("guestguide.err.noUnitChosen", "„Nur für ausgewählte“ gewählt, aber keine Unterkunft angehakt.", "\"Only the ones chosen\" chosen, but no unit ticked."),

        ("guestguide.err.timesIgnored", "Diese Unterkunft zeigt nicht ihre eigenen Zeiten. Für eigene Zeiten bitte auch „Eigene Zeiten“ wählen (times_mode own).", "This unit does not show its own times. For own times please also choose \"Own times\" (times_mode own)."),
        ("guestguide.err.whatsappIgnored", "Die WhatsApp-Nummer gilt nur bei „Eigene WhatsApp-Nummer“. Bitte das mitwählen (host_whatsapp_mode own).", "The WhatsApp number applies only with \"Own WhatsApp number\". Please choose that too (host_whatsapp_mode own)."),
        ("guestguide.err.whatsappNumber", "Für WhatsApp braucht die Nummer die Ländervorwahl (+385 …) – oder „Kein WhatsApp“ wählen.", "For WhatsApp the number needs its country code (+385 …) – or choose \"No WhatsApp\"."),
        ("guestguide.err.mapIgnored", "Der Link gilt nur bei „Eigener Link“. Bitte das mitwählen (map_mode own).", "The link applies only with \"Own link\". Please choose that too (map_mode own)."),
        ("guestguide.err.reviewUrl", "Ein Bewertungs-Knopf braucht seinen Link (https://…).", "A review button needs its link (https://…)."),
        ("guestguide.err.unitsUnknown", "„Für welche Unterkünfte“ nennt keine Unterkunft dieser Gästemappe (die ids aus unit.list).", "\"For which units\" names no unit of this guide (the ids of unit.list)."),

        // onboarding page
        ("guestguide.admin.step", "Schritt", "Step"),
        ("guestguide.admin.stepsHelp", "Reihenfolge und An/Aus der Schritte eines persönlichen Gästelinks. Ein Schritt ohne Inhalt erscheint nicht.", "Order and on/off of a personal guest link's steps. A step without content does not show."),
        ("guestguide.steps.travel.from", "Anfahrt der Unterkunft, Adresse und Punkte aus „Ankommen“, Check-in-Zeit", "The unit's way here, address and points of \"Arrival\", check-in time"),
        ("guestguide.steps.time.from", "Formular für die Ankunftszeit (bis zum Anreisetag)", "Form for the arrival time (until the day of arrival)"),
        ("guestguide.steps.checkin.from", "Online-Check-in einer Direktbuchung und der Check-in-Text der Unterkunft", "Online check-in of a direct booking and the unit's check-in text"),
        ("guestguide.steps.keys.from", "Schlüsselübergabe der Unterkunft und der Zugang (ab dem Tag vor der Anreise)", "The unit's key handover and the access (from the day before arrival)"),
        ("guestguide.steps.stay.from", "WLAN, Hausregeln und alle Abschnitte", "Wi-Fi, house rules and every section"),
        ("guestguide.steps.departure.from", "Check-out-Zeit, Hinweise zur Abreise, „Danke & bis bald“", "Check-out time, notes for leaving, \"Thank you & see you\""),

        // languages page
        ("guestguide.admin.languagesCard", "Sprachen der Gästemappe", "Languages of the guide"),
        ("guestguide.admin.languagesHelp", "{0} ist die Standardsprache und immer dabei. Eine abgewählte Sprache führt Gäste zur Standardsprache.", "{0} is the default language and always included. A language not chosen leads guests to the default language."),
        ("guestguide.admin.languagesTranslations", "Was in den gewählten Sprachen fehlt, zeigen die Übersetzungen.", "The translations show what is missing in the languages chosen."),
        ("guestguide.admin.oneLanguageSite", "Die Website hat nur eine Sprache.", "The site has one language.")
    ];
}
