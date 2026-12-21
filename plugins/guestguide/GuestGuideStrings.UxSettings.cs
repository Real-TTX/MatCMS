namespace MatCMS.Plugin.GuestGuide;

/// <summary>New texts of 0.6 (back office polish, docs/guestguide-plugin.md §20) for the area: Settings — the menu, the overview, the translations and the languages.</summary>
public static partial class GuideStrings
{
    private static readonly (string Key, string De, string En)[] UxSettingsRows =
    [
        // the menu
        ("guestguide.nav.units", "Unterkünfte", "Units"),
        ("guestguide.set.checkOutHelp", "Uhrzeit, z. B. 10:00.", "A time, e.g. 10:00."),

        // the overview (the section's first page)
        ("guestguide.home.title", "Übersicht", "Overview"),
        ("guestguide.home.printCards", "QR-Karten drucken", "Print QR cards"),
        ("guestguide.home.statUnits", "Unterkünfte für Gäste", "Units for guests"),
        ("guestguide.home.statHidden", "{0} ausgeblendet", "{0} hidden"),
        ("guestguide.home.statGuests", "Gäste diese Woche", "Guests this week"),
        ("guestguide.home.statEmpty", "Leere Abschnitte", "Empty sections"),
        ("guestguide.home.statTranslations", "Fehlende Übersetzungen", "Missing translations"),
        ("guestguide.home.todo", "Noch zu tun", "Still to do"),
        ("guestguide.home.todoWhat", "Was fehlt", "What is missing"),
        ("guestguide.home.allReady", "Alles bereit – Ihre Gäste finden alles Wichtige.", "All set – your guests find everything important."),
        ("guestguide.home.fillIn", "Eintragen", "Fill in"),
        ("guestguide.home.change", "Ändern", "Change"),
        ("guestguide.home.todoCreate", "Anlegen", "Create"),
        ("guestguide.home.todoNoUnit", "Noch keine Unterkunft angelegt", "No unit yet"),
        ("guestguide.home.missWifi", "WLAN fehlt", "Wi-Fi missing"),
        ("guestguide.home.missAccess", "Zugang fehlt", "Access missing"),
        ("guestguide.home.missBoth", "WLAN und Zugang fehlen", "Wi-Fi and access missing"),
        ("guestguide.home.todoHostPhone", "„{0}“: Telefon des Gastgebers fehlt", "\"{0}\": the host's phone is missing"),
        ("guestguide.home.todoHouseTimes", "Check-in- und Check-out-Zeit für alle Unterkünfte fehlen", "Check-in and check-out times for all units are missing"),
        ("guestguide.home.todoGuestUrl", "Die Webadresse der QR-Karten ist ungültig und wird nicht benutzt", "The QR cards' web address is invalid and not used"),
        ("guestguide.home.todoEmpty", "Abschnitt „{0}“ ist leer – Gäste sehen ihn nicht", "Section \"{0}\" is empty – guests do not see it"),
        ("guestguide.home.todoTranslations", "{0}: noch {1} nicht übersetzt", "{0}: {1} not translated yet"),
        ("guestguide.home.attentionOne", "Gästemappe: {0}", "Guest guide: {0}"),
        ("guestguide.home.attentionMany", "Bei {0} Unterkünften fehlen WLAN oder Zugang.", "{0} units lack Wi-Fi or access."),
        ("guestguide.home.editHouseTimes", "Zeiten für alle Unterkünfte ändern", "Change the times for all units"),
        ("guestguide.home.changeMapService", "Karten-Dienst ändern", "Change the map service"),
        ("guestguide.home.guestUrlInvalid", "Die Webadresse in den Einstellungen wird nicht benutzt, weil sie ungültig ist: {0}. Sie muss mit https:// beginnen und darf kein „?“ enthalten.",
            "The web address in the settings is not used because it is invalid: {0}. It must start with https:// and contain no \"?\"."),

        // the translations: the list and the page for one thing
        ("guestguide.tr.allLanguages", "Alle Sprachen ({0})", "All languages ({0})"),
        ("guestguide.tr.missingFields", "Fehlt", "Missing"),
        ("guestguide.tr.notYet", "Noch nicht übersetzt", "Not translated yet"),
        ("guestguide.tr.missingList", "Fehlt: {0}", "Missing: {0}"),
        ("guestguide.tr.entryIn", "Eintrag in „{0}“", "Entry in \"{0}\""),
        ("guestguide.tr.filterAll", "Alle Arten", "All kinds"),
        ("guestguide.tr.translate", "Übersetzen", "Translate"),
        ("guestguide.tr.allTranslatedIn", "Alles auf {0} übersetzt.", "Everything is translated into {0}."),
        ("guestguide.tr.fieldMissing", "Noch nicht übersetzt – Gäste sehen hier den Text auf {0}.", "Not translated yet – guests see the {0} text here."),
        ("guestguide.tr.tabMissing", "{0} · {1} fehlen", "{0} · {1} missing"),
        ("guestguide.tr.translateTitle", "„{0}“ auf {1}", "\"{0}\" in {1}"),
        ("guestguide.tr.translateFrom", "Sprachen", "Languages"),
        ("guestguide.tr.openEditor", "Alle Angaben bearbeiten", "Edit all details"),
        ("guestguide.tr.saveNext", "Speichern und nächster Text", "Save and next text"),
        ("guestguide.tr.backToTranslations", "Zurück zu den Übersetzungen", "Back to translations"),
        ("guestguide.tr.aiSuggest", "Leere Felder mit KI vorschlagen", "Suggest empty fields with AI"),
        ("guestguide.tr.aiHint", "Die KI füllt nur leere Felder und speichert nichts. Zugang und Schlüsselübergabe übersetzen Sie selbst. Das kann einen Moment dauern.",
            "The AI fills empty fields only and saves nothing. Access and key handover you translate yourself. This can take a moment."),
        ("guestguide.tr.aiSuggested", "Vorschläge der KI – bitte prüfen und speichern.", "AI suggestions – please check and save."),
        ("guestguide.tr.aiCheck", "Vorschlag der KI – bitte prüfen.", "AI suggestion – please check."),
        ("guestguide.tr.aiNothing", "Kein leeres Feld, das die KI übersetzen darf.", "No empty field the AI may translate."),
        ("guestguide.tr.aiFailed", "Die KI hat keinen Vorschlag geliefert: {0}", "The AI gave no suggestion: {0}"),
        ("guestguide.tr.aiUnreadable", "Die Antwort war nicht lesbar.", "The answer could not be read."),

        // the languages page
        ("guestguide.lang.translationState", "Stand der Übersetzungen", "Translation status"),
        ("guestguide.lang.language", "Sprache", "Language"),
        ("guestguide.lang.translationProgress", "Stand", "Status"),
        ("guestguide.lang.complete", "Vollständig", "Complete"),
        ("guestguide.lang.textsMissing", "Noch {0} offen", "{0} still open"),
        ("guestguide.lang.siteLanguagesHint", "Weitere Sprachen fügen Sie in den Einstellungen der Website hinzu.", "Further languages are added in the website's settings."),
        ("guestguide.lang.siteLanguages", "Sprachen der Website", "Website languages"),

        // 0.7: mail to the host when a guest tells the arrival time; the further rule icons
        ("guestguide.set.notify", "E-Mail bei Angaben eines Gastes", "E-mail when a guest tells something"),
        ("guestguide.set.notifyHelp", "Teilt ein Gast im persönlichen Link seine Ankunftszeit mit oder ändert sie, geht sofort eine E-Mail an diese Adresse (mehrere mit Komma trennen). Den Text ändern Sie unter Mailvorlagen. Leer = keine E-Mail.",
            "When a guest tells or changes the arrival time in the personal link, an e-mail goes to this address at once (separate several with commas). Change the text under mail templates. Empty = no e-mail."),
        ("guestguide.icon.warning", "Wichtiger Hinweis", "Important notice"),
        ("guestguide.icon.umbrella", "Sonnenschirm", "Parasol"),
        ("guestguide.icon.wind", "Wind / Markise", "Wind / awning")
    ];
}
