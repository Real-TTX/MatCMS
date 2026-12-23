namespace MatCMS.Plugin.GuestGuide;

/// <summary>New texts of 0.6 (back office polish, docs/guestguide-plugin.md §20) for the area: Guests.</summary>
public static partial class GuideStrings
{
    private static readonly (string Key, string De, string En)[] UxGuestsRows =
    [
        // the list: tabs by state, what is empty, the state with what matters next, whether the guest opened the link
        ("guestguide.admin.guestTabCurrent", "Aktuell & kommend ({0})", "Current & upcoming ({0})"),
        ("guestguide.admin.guestTabPast", "Abgereist ({0})", "Departed ({0})"),
        ("guestguide.admin.guestTabRevoked", "Gesperrt ({0})", "Blocked ({0})"),
        ("guestguide.admin.guestTabAll", "Alle ({0})", "All ({0})"),
        ("guestguide.admin.noGuestsHint", "Noch keine Gästelinks. Legen Sie einen für Gäste von Booking.com oder Airbnb an – Direktbuchungen bekommen ihren Link von selbst.",
            "No guest links yet. Create one for guests from Booking.com or Airbnb – direct bookings get their link by themselves."),
        ("guestguide.admin.noGuestsNoUnit", "Legen Sie zuerst eine Unterkunft an.", "Create a unit first."),
        ("guestguide.admin.noGuestsCurrent", "Gerade erwarten Sie keine Gäste mit Link.", "No guests with a link are expected right now."),
        ("guestguide.admin.noGuestsPast", "Noch keine abgereisten Gäste.", "No departed guests yet."),
        ("guestguide.admin.noGuestsRevoked", "Keine gesperrten Links.", "No blocked links."),
        ("guestguide.admin.guestNeedsUnitButton", "Zuerst eine Unterkunft anlegen", "Create a unit first"),
        ("guestguide.admin.guestCol", "Gast", "Guest"),
        ("guestguide.admin.guestOpened", "Geöffnet", "Opened"),
        ("guestguide.admin.guestNotOpened", "Noch nicht geöffnet", "Not opened yet"),
        ("guestguide.admin.guestNotOpenedYet", "noch nicht", "not yet"),
        ("guestguide.admin.guestOpenedUnknown", "Unbekannt (älterer Link)", "Unknown (older link)"),
        ("guestguide.admin.guestOpenedByTime", "ja – Ankunftszeit mitgeteilt", "yes – arrival time told"),
        ("guestguide.admin.guestOpenedFirst", "Zuerst geöffnet", "First opened"),
        ("guestguide.admin.guestOpenedLast", "Zuletzt geöffnet", "Last opened"),
        ("guestguide.admin.guestArrivalAt", "Ankunft {0}", "Arrival {0}"),
        ("guestguide.admin.guestComingIn", "Anreise in {0} Tagen", "Arrives in {0} days"),
        ("guestguide.admin.guestComingTomorrow", "Anreise morgen", "Arrives tomorrow"),
        ("guestguide.admin.guestArrivesToday", "Anreise heute", "Arrives today"),
        ("guestguide.admin.guestLeavesToday", "Abreise heute", "Leaves today"),
        ("guestguide.admin.guestLeftUntil", "Abgereist · Link bis {0}", "Left · link until {0}"),

        // a new link and a link's page
        ("guestguide.admin.guestCard", "Gast", "Guest"),
        ("guestguide.admin.guestChooseUnit", "Unterkunft wählen …", "Choose a unit …"),
        ("guestguide.admin.guestCancel", "Abbrechen", "Cancel"),
        ("guestguide.admin.newGuestNext", "Danach zeigen wir den Link einmal – als Nachricht zum Kopieren, für WhatsApp und als QR-Code. Direktbuchungen bekommen ihren Link von selbst.",
            "Next we show the link once – as a message to copy, for WhatsApp and as a QR code. Direct bookings get their link by themselves."),
        ("guestguide.admin.guestNights", "{0} Nächte", "{0} nights"),
        ("guestguide.admin.guestFromBookingHelp", "Kommt aus der Buchung und folgt ihr – Daten und Unterkunft dort ändern.", "Comes from the booking and follows it – change dates and unit there."),
        ("guestguide.field.guestLocaleHelpEdit", "Gilt für den nächsten Link, den Sie teilen. Ein schon verschickter Link öffnet weiter in seiner Sprache.",
            "Applies to the next link you share. A link already sent keeps opening in its language."),
        ("guestguide.admin.guestLocaleChanged", "Sprache geändert – teilen Sie einen neuen Link, damit der Gast sie bekommt.", "Language changed – share a new link so the guest gets it."),
        ("guestguide.admin.guestUnrevoke", "Wieder freigeben", "Unblock"),
        ("guestguide.admin.guestUnrevoked", "Der Link öffnet wieder – auch der schon verschickte.", "The link opens again – the one already sent, too."),
        ("guestguide.admin.guestActionsHelp", "Sperren: Der Link öffnet nicht mehr, der Eintrag bleibt. Löschen: Alles zu diesem Gast wird entfernt.",
            "Block: the link stops opening, the entry stays. Delete: everything about this guest is removed."),
        ("guestguide.admin.viewAsGuest", "So sieht es der Gast", "See it as the guest"),

        // the one page that shows the link
        ("guestguide.admin.guestDuplicate", "Diesen Gästelink gab es schon – hier ist ein frischer Link dafür. Ein vorher angezeigter Link öffnet nicht mehr.",
            "This guest link already existed – here is a fresh link for it. A link shown before no longer opens."),
        ("guestguide.admin.shareMessageCard", "Nachricht an {0}", "Message to {0}"),
        ("guestguide.admin.shareCopyMessage", "Nachricht kopieren", "Copy message"),
        ("guestguide.admin.shareCopyLink", "Nur den Link kopieren", "Copy the link only"),
        ("guestguide.admin.shareWhere", "In den Chat von Booking.com oder Airbnb oder in eine SMS einfügen – oder direkt per WhatsApp senden.",
            "Paste it into the Booking.com or Airbnb chat or a text message – or send it straight on WhatsApp."),
        ("guestguide.admin.messageEditHelp", "Sie können den Text vor dem Kopieren ändern. WhatsApp sendet ihn, wie er vorgeschlagen ist.",
            "You can change the text before copying it. WhatsApp sends it as suggested."),
        ("guestguide.admin.shareDone", "Fertig – zur Liste", "Done – back to the list"),
        ("guestguide.admin.anotherGuest", "Weiteren Gästelink anlegen", "Create another guest link"),
        ("guestguide.admin.shareDoneConfirm", "Haben Sie den Link kopiert oder gesendet? Danach wird er nicht mehr angezeigt.", "Have you copied or sent the link? It will not be shown again."),

        // the preview of the guest's page
        ("guestguide.admin.stepsPreview", "Vorschau", "Preview"),
        ("guestguide.admin.previewGuestName", "Anna", "Anna"),
        ("guestguide.admin.guestPreviewBanner", "Vorschau – so sieht es ein Gast. Nichts wird gespeichert.", "Preview – this is what a guest sees. Nothing is saved."),
        ("guestguide.admin.previewPhaseBefore", "Vor der Anreise", "Before arrival"),
        ("guestguide.admin.previewPhaseArrival", "Am Anreisetag", "On arrival day"),
        ("guestguide.admin.previewPhaseDuring", "Während des Aufenthalts", "During the stay"),
        ("guestguide.admin.previewPhaseAfter", "Nach der Abreise", "After departure"),

        // the steps of a personal link: what guests actually see
        ("guestguide.admin.stepShown", "Sichtbar", "Shown"),
        ("guestguide.admin.stepShownSome", "Sichtbar bei {0} von {1} Unterkünften", "Shown for {0} of {1} units"),
        ("guestguide.admin.stepHidden", "Ausgeblendet", "Hidden"),
        ("guestguide.admin.stepEmpty", "Leer – Gäste sehen ihn nicht", "Empty – guests do not see it"),
        ("guestguide.admin.stepEmptyCheckin", "Leer – erscheint nur mit dem Online-Check-in einer Direktbuchung", "Empty – shows only with a direct booking's online check-in"),
        ("guestguide.admin.stepHide", "Ausblenden", "Hide"),
        ("guestguide.admin.stepShow", "Einblenden", "Show"),
        ("guestguide.admin.editStepTexts", "Texte eintragen", "Enter the texts"),
        ("guestguide.admin.editStepSections", "Abschnitte bearbeiten", "Edit the sections"),
        // 0.8: the guest's own door code and Wi-Fi
        ("guestguide.guest.ownSecrets", "Eigener Zugang für diesen Gast", "This guest's own access"),
        ("guestguide.guest.ownSecretsHelp", "Optional. Was Sie hier eintragen, sieht dieser Gast statt der Angaben der Unterkunft – zum Beispiel einen Türcode nur für diesen Aufenthalt. Leer = wie bei der Unterkunft. Codes und Passwörter erscheinen erst ab dem Tag vor der Anreise.",
            "Optional. What you enter here is what this guest sees instead of the unit's – a door code for this stay only, for example. Empty = as for the unit. Codes and passwords show only from the day before arrival."),
        ("guestguide.guest.ownAccessHelp", "Türcode, Schlüsselbox-Code oder wie der Gast hineinkommt.", "Door code, key box code or how the guest gets in."),
        ("guestguide.guest.ownAsUnit", "Wie die Unterkunft: {0}", "As the unit: {0}"),
        ("guestguide.guest.ownAsUnitEmpty", "Wie die Unterkunft (dort leer)", "As the unit (empty there)"),
        ("guestguide.admin.guestOwnSecrets", "Eigener Zugang", "Own access"),
    ];
}
