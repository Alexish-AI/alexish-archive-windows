export default {
  groups: [
    { title: "Erste Schritte", ids: ["start", "import", "update"] },
    { title: "Suchen und lesen", ids: ["search", "chats", "dates", "zoom", "missing"] },
    { title: "Materialien ordnen", ids: ["projects", "library", "memory", "archive"] },
    { title: "Sicherheit und Umzug", ids: ["journal", "conflicts", "backup", "storage", "diagnostics"] },
    { title: "Einstellungen und Zugriff", ids: ["settings", "access", "llm"] }
  ],
  topics: {
    start: {
      title: "Installation und erster Start",
      summary: "Das Archiv läuft auf diesem Computer und speichert Unterhaltungen, Anhänge und Einstellungen in einem lokalen Ordner. Für die tägliche Arbeit brauchst du weder Modelle noch eine Netzwerkverbindung.",
      steps: [
        "Starte den Alexish-Archive-Installer mit deinem Windows-Benutzerkonto, wähle die Sprache und den Programmordner. Für eine Installation im Benutzerprofil sind keine Administratorrechte nötig.",
        "Folge dem Einrichtungsassistenten: Wähle ein Design und einen eigenen Datenordner und aktiviere bei Bedarf Autoimport, Sicherungen und Modelle. Optionale Schritte kannst du mit „Später einrichten“ überspringen.",
        "Nach der Browserauswahl öffnet sich der Bereich „Suche“. Den Assistenten kannst du unter „Einstellungen“ → „Allgemein“ über „Einrichtungsassistent starten“ erneut aufrufen.",
        "Das Schließen des Tabs beendet das Archiv nicht: Es arbeitet im Infobereich weiter. Beende es über das Symbol im Infobereich; dabei werden Dienst und PostgreSQL gestoppt.",
        "Die Schaltfläche ⓘ neben einer Bereichsüberschrift oder die Taste F1 öffnet die Anleitung für den aktuellen Bereich. „Zurück zu“ bringt dich an dieselbe Stelle zurück und erhält Filter, Auswahl und Scrollposition."
      ],
      note: "Für die Installation wird ein lokales Windows-Laufwerk mit Dateiberechtigungen benötigt. Netzwerkordner und symbolische Verknüpfungen werden nicht unterstützt.",
      keywords: ["installation", "erster start", "assistent", "infobereich", "F1", "hilfe", "einrichten"]
    },
    import: {
      title: "Exporte importieren",
      summary: "Das Archiv nimmt offizielle Exporte von ChatGPT, Claude, DeepSeek, Gemini und Grok sowie das eigene Format Archive an. Der Import läuft lokal.",
      steps: [
        "Öffne „Einstellungen“ → „Import und Erfassung“ und klicke auf „Export importieren“. Wähle Quelle und Datei: ChatGPT und Claude akzeptieren ZIP oder JSON, DeepSeek braucht eine ZIP-Datei der Version 3, Gemini braucht Google Takeout mit dem russischsprachigen HTML-Aktivitätsverlauf und Grok eine xAI-ZIP-Datei.",
        "Gib eine dauerhafte Kontobezeichnung an. Verwende für verschiedene Konten verschiedene Bezeichnungen und behalte beim erneuten Import desselben Kontos die bisherige Bezeichnung bei.",
        "Für die automatische Ordnerüberwachung klicke im selben Bereich auf „Autoimport“, füge lokale Ordner hinzu, gib bei Bedarf ein Konto für den Ordner an, wähle die Behandlung der Quelldatei und klicke auf „Einstellungen speichern“.",
        "Aktiviere „Automatischen Import einschalten“ und bei Bedarf die Benachrichtigungen und klicke auf „Downloads prüfen“. „Prüfung stoppen“ bricht den laufenden Durchlauf ab, „Autoimport pausieren“ stoppt neue automatische Aufgaben.",
        "Fortschritt und Ergebnis findest du unter „Warteschlange und Verlauf“, Originale unter „Originale“ und strittige Aktualisierungen unter „Konflikte“."
      ],
      note: "Der Ordner „Downloads“ ist für das Archiv schreibgeschützt: Dateien lassen sich daraus weder verschieben noch dorthin speichern. Aus gemischten Gemini- und xAI-ZIP-Dateien wird nur der erlaubte Teil gespeichert.",
      keywords: ["import", "export", "autoimport", "downloads", "chatgpt", "claude", "deepseek", "gemini", "grok", "archive"]
    },
    search: {
      title: "Chats und Suche",
      summary: "Die allgemeine Suche findet Chats, Nachrichten, Anhänge, Gedächtnis, Projekte, Bibliotheken und technische Ereignisse innerhalb der sichtbaren Einträge.",
      steps: [
        "Gib unter „Suche“ Wörter oder eine Wortgruppe ein. „Wörter und Wortgruppen“ nutzt den PostgreSQL-Volltextindex; „Exakter Text / Code“ sucht eine wörtliche Fundstelle einschließlich Zeichen und Codefragmenten.",
        "Klappe links „Filter“ auf und schränke bei Bedarf Typ, Format, Name, Größe, Datum, Modell, Quelle, Projekt oder Archivanzeige ein. Die Bedingungen werden sofort angewendet.",
        "Klicke auf „Suchen“ oder drücke die Eingabetaste. Trefferzahl und Suchfortschritt erscheinen über der Liste; „Suche abbrechen“ beendet eine lange Anfrage.",
        "Wähle eine Zeile aus, um den Eintrag in der „Vorschau“ zu öffnen. Für eine gefundene Textstelle nutzt du die Hervorhebung und „Chat öffnen“ oder „In Vorschau öffnen“.",
        "Eine günstige Kombination von Bedingungen speicherst du mit „Satz speichern“; bis zu 20 Sätze stehen in der Liste „Suchsatz“ bereit. „Filter zurücksetzen“ löscht die Bedingungen."
      ],
      note: "Im Bereich „Chats“ gibt es Filter nach Quelle, Modell und Kategorie. In der „Suche“ gibt es außerdem den Modus „Mit LLM“: Er sendet Frage und Auszüge nur an das gewählte Modell und erst nach Bestätigung.",
      keywords: ["suche", "chats", "filter", "finden", "fts", "exakt", "satz", "suche mit llm"]
    },
    chats: {
      title: "Chats und Lesen",
      summary: "Der Bereich „Chats“ listet Unterhaltungen; rechts öffnet sich eine Vorschau mit Nachrichten, Anhängen, Zweigen und Bearbeitungsverlauf.",
      steps: [
        "Öffne „Chats“ und wähle eine Unterhaltung aus der Liste oder sortiere die Liste nach Titel. Du kannst sie nach Quelle, Modell und Kategorie filtern.",
        "Blättere in der Vorschau durch die Unterhaltung: Die Liste lädt Nachrichten beim Scrollen nach. Schaltflächen im Chat-Kopf springen zum Anfang oder Ende und ändern die Anzeigeoptionen.",
        "Öffne die Anzeigeeinstellungen für Nachrichten über die Zahnrad-Schaltfläche: Datum und Uhrzeit sind standardmäßig aktiv, technische Felder lassen sich getrennt einblenden.",
        "Mit „Im Chat suchen“ suchst du innerhalb einer Unterhaltung. Lesezeichen helfen beim Zurückkehren zu einer Nachricht, und das Zweig-Panel zeigt alternative Antworten, wenn sie in der Quelle gespeichert sind.",
        "„Bearbeiten“ erstellt eine Arbeitsfassung: Original und Verlauf bleiben verfügbar. Die Leseposition wird für jeden Chat getrennt gemerkt."
      ],
      note: "Eine Chat-Kategorie kannst du über „Aktionen“ von Hand vergeben; eine manuelle Auswahl hat Vorrang vor einem Modellvorschlag.",
      keywords: ["chats", "unterhaltung", "lesen", "vorschau", "lesezeichen", "zweige", "bearbeiten", "kategorie"]
    },
    dates: {
      title: "Daten in der Chatliste (0.8.2)",
      summary: "Seit Version 0.8.2 zeigt die Datumsspalte in „Chats“ die von dir gewählte Datumsbedeutung und nicht mehr immer das Änderungsdatum im Archiv.",
      steps: [
        "Öffne „Chats“ und klicke über der Liste auf „Spalten und Formate“. Unter „Datum in der Chatliste“ wählst du „Letzte Nachricht“, „Unterhaltung erstellt“, „Zum Archiv hinzugefügt“ oder „Im Archiv geändert“.",
        "„Letzte Nachricht“ ist der neue Standard: das späteste Datum einer Nutzer- oder Assistentennachricht laut Quellzeitstempel. Import- und Bearbeitungszeiten werden nicht verwendet.",
        "„Unterhaltung erstellt“ verwendet das Erstellungsdatum aus der Quelle. Fehlt es, wird das Datum der ersten bekannten Nachricht mit „≈“ und einem Hinweis im Tooltip angezeigt.",
        "„Zum Archiv hinzugefügt“ und „Im Archiv geändert“ sind eigene, ausdrückliche Modi. Sie ersetzen nicht das Unterhaltungsdatum und werden nicht automatisch anstelle der letzten Nachricht verwendet.",
        "Datum und Uhrzeit jeder Nachricht werden in den Anzeigeeinstellungen des Chats unabhängig voneinander aktiviert. Technische Datumsangaben wie die Importzeit sind in der normalen Vorschau ausgeblendet."
      ],
      note: "Nach dem Update wird die alte Kombination „Im Archiv geändert“ für die Datumssortierung einmalig auf „Letzte Nachricht“ umgestellt. Ein ausdrücklich gewählter Modus bleibt auch nach einem Neustart erhalten.",
      keywords: ["daten", "0.8.2", "letzte nachricht", "unterhaltung erstellt", "hinzugefügt", "geändert", "≈", "chats"]
    },
    zoom: {
      title: "Textzoom",
      summary: "Der Zoom ändert nur die Textgröße im Lesebereich und vergrößert weder Listen noch Panels oder die Kopfzeile des Archivs.",
      steps: [
        "Öffne eine Unterhaltung oder ein Textdokument. In der Kopfzeile der Vorschau findest du die kompakte Gruppe „− 100% +“.",
        "Die Schaltflächen „−“ und „+“ ändern den Zoom in Schritten von 10 Prozentpunkten zwischen 70% und 200%. Klicke auf die Zahl, um sofort auf 100% zurückzukehren.",
        "Chatzoom und Dokumentzoom werden getrennt gespeichert: Eine Änderung am Dokumentzoom verschiebt den Chatzoom nicht. Die Werte bleiben zwischen Einträgen und nach einem Neustart erhalten.",
        "Beim Ändern des Chatzooms bleibt die erste lesbare Nachricht an ihrer Stelle. Bilder und PDF-Dateien verwenden eigene Schaltflächen in der Vorschau."
      ],
      note: "Der Textzoom ersetzt weder den Seitenzoom des Browsers noch die Windows-Anzeigeskalierung (DPI).",
      keywords: ["zoom", "textgröße", "schrift", "70", "200", "100%", "dokument", "chat"]
    },
    projects: {
      title: "Projekte",
      summary: "Ein Projekt bündelt zusammengehörige Chats, Anhänge, Gedächtniseinträge und andere Materialien in einem Arbeitsbereich.",
      steps: [
        "Öffne „Projekte“ und klicke auf „Neues Projekt“. Gib einen Namen und bei Bedarf eine Beschreibung ein und speichere.",
        "Wähle links in der Liste ein Projekt aus. „Objekte hinzufügen“ öffnet die Auswahl der Archivmaterialien; markiere die gewünschten Zeilen und bestätige.",
        "Um ein Material zu entfernen, markiere es in der Projektliste und klicke auf „Aus Projekt entfernen“. Das Objekt bleibt im Archiv; nur die Verknüpfung mit diesem Projekt wird entfernt.",
        "Suchfeld sowie die Filter „Quellen“ und „LLM“ helfen beim Finden eines Projekts. Der Filter „Ohne Projekt“ zeigt Materialien, die zu keinem Projekt gehören.",
        "Modellvorschläge öffnest du mit „Vorschläge“. Eine übernommene Verknüpfung fügt das Objekt hinzu, überschreibt aber weder Name, Beschreibung noch manuelle Ausschlüsse."
      ],
      note: "Das Archivieren eines Projekts blendet es aus den Arbeitslisten aus. Den Zugriff externer Agenten auf ein Projekt aktivierst du separat unter „Einstellungen“ → „Verbindungen und Zugriff“.",
      keywords: ["projekte", "projekt", "verknüpfungen", "hinzufügen", "entfernen", "vorschläge"]
    },
    library: {
      title: "Bibliothek",
      summary: "Eine Bibliothek ist eine thematische Materialsammlung. Eine normale Bibliothek füllst du von Hand; eine dynamische sammelt Objekte nach Regeln.",
      steps: [
        "Öffne „Bibliothek“ und klicke auf „Neue Bibliothek“. Wähle den Typ „Normal“ oder „Dynamisch“, vergib einen Namen und speichere.",
        "Füge Materialien zu einer normalen Bibliothek mit „Materialien hinzufügen“ oder über „Aktionen“ → „Zur Bibliothek hinzufügen“ hinzu. „Aus Bibliothek entfernen“ nimmt einen Eintrag heraus.",
        "Lege für eine dynamische Bibliothek Regeln fest: Typen, Name, Endung, Quelle, Modell, Projekt, Größe und Datum. Passende Objekte erscheinen automatisch.",
        "Ein von Hand ausgeschlossenes Material kehrt in eine dynamische Bibliothek erst zurück, wenn du den Ausschluss mit „In Auswahl zurückholen“ aufhebst.",
        "Links stehen die Typkategorien und deine Bibliotheken; „Ohne Verknüpfung“ zeigt Dateien ohne Verbindung zu einem Chat."
      ],
      note: "Das Löschen einer Bibliothek entfernt nur die Sammlung und ihre Verknüpfungen: Die Materialien selbst bleiben im Archiv. Den Agentenzugriff auf eine Bibliothek stellst du unter „Verbindungen und Zugriff“ ein.",
      keywords: ["bibliothek", "sammlung", "dynamisch", "normal", "regeln", "ausschlüsse", "ohne verknüpfung"]
    },
    memory: {
      title: "Gedächtnis",
      summary: "Im Bereich „Gedächtnis“ werden langfristige Einträge und Anweisungen aus importierten Profilen gespeichert.",
      steps: [
        "Öffne „Gedächtnis“ und wähle einen Eintrag aus oder filtere die Liste links nach Quelle, Modell und Kategorie.",
        "In der Eintragsvorschau kannst du eine Kategorie vergeben: „Über mich“, „Vorlieben“, „Anweisungen für KI“ oder „Wissen und Erfahrung“. Eine manuelle Auswahl hat Vorrang vor der automatischen.",
        "„Bearbeiten“ erstellt eine Arbeitsfassung des Textes. Original, Bearbeitungsverlauf und eingehende Änderungen bleiben in der Vorschau verfügbar.",
        "„Widersprüche“ startet eine Analyse mit dem gewählten Modell: Es sucht mögliche Abweichungen und Verweise auf Originalquellen. Den Text eines strittigen Eintrags bearbeitet der Eigentümer.",
        "Einträge und Anweisungen lassen sich über „Aktionen“ mit einem Projekt oder einer Bibliothek verknüpfen; Verknüpfungen ändern den Originaltext nicht."
      ],
      note: "Einträge und Anweisungen sind für externe Modelle standardmäßig gesperrt. Der Schalter „Modellzugriff“ in der Vorschau öffnet den Zugriff und setzt zusätzlich die Berechtigungen der Verbindung voraus.",
      keywords: ["gedächtnis", "einträge", "anweisungen", "kategorie", "widersprüche", "original", "bearbeiten"]
    },
    missing: {
      title: "Striche und fehlende Dateien",
      summary: "Ein Strich und die Meldung über ein fehlendes Original bedeuten Verschiedenes: Der erste sagt, dass der Wert eines Feldes fehlt; die zweite, dass die Dateibytes nicht im Export waren.",
      steps: [
        "Ein Strich „—“ in einer Spalte oder Eigenschaft bedeutet, dass das Archiv diesen Wert nicht aus der Quelle erhalten hat: Zum Beispiel fehlen einer Unterhaltung gespeichertes Erstellungsdatum, Modell, Größe oder Projekt.",
        "Das ist kein leerer Eintrag und kein Anzeigefehler. Ist das Erstellungsdatum unbekannt, zeigt „Chats“ anhand der ersten bekannten Nachricht „≈“; ein genaues Datum wird nie erfunden.",
        "„Original nicht gespeichert“ bei einem Anhang oder „Das Original ist nicht verfügbar“ beim Öffnen bedeutet: Der Verweis ist da, aber das Archiv hat die Dateibytes nicht.",
        "Prüfe den Export: Anhänge können gefehlt haben oder für die Quelle nicht verfügbar gewesen sein. Das Archiv lädt keine Dateien beim Anbieter herunter und stellt fehlende Bytes nicht über den Namen wieder her.",
        "Prüfe unter „Einstellungen“ → „Speicher“ den Wert „Verweise ohne gespeicherte Datei“ und starte „Archivdateien prüfen“. Eine beschädigte oder fehlende gespeicherte Datei wird aus einer geprüften Sicherung wiederhergestellt."
      ],
      note: "Wird eine Datei von der integrierten Vorschau nicht unterstützt, lade das Original herunter und öffne es in einer passenden Anwendung.",
      keywords: ["strich", "—", "fehlend", "verweis", "ohne datei", "original nicht gespeichert", "nicht verfügbar", "≈"]
    },
    archive: {
      title: "Archiv und Entfernen aus aktiven Einträgen",
      summary: "Der Bereich „Archiv“ enthält Objekte, die aus normalen Listen entfernt wurden. Du kannst sie wiederherstellen oder unter Erhalt des Originals aus den aktiven Einträgen entfernen.",
      steps: [
        "Um ein Material aus den Arbeitslisten zu nehmen, markiere es und wähle „Ins Archiv verschieben“. Bestätige: Das Objekt verschwindet aus den normalen Bereichen, Inhalt und Verknüpfungen bleiben erhalten.",
        "Wähle im Bereich „Archiv“ ein Objekt und klicke auf „Wiederherstellen“ oder „In die Liste zurückholen“. Bei einem Chat bleibt der Modellzugriff nach der Wiederherstellung aus, bis du ihn separat erlaubst.",
        "„Aus aktiven Einträgen entfernen“ gibt es für Chats, Gedächtnis und Dateien. Der Eintrag bleibt mit Löschvermerk im Archiv; ein erneuter Import bringt ihn nicht in die aktiven Einträge zurück.",
        "Für ein archiviertes Objekt kann der Eigentümer eine Einmalberechtigung ausstellen: Wähle Verbindung und Dauer, klicke auf „Berechtigung ausstellen“ und gib die Kennung getrennt vom Schlüssel weiter. Die Berechtigung gilt für eine Anfrage."
      ],
      note: "Archivierte Objekte sind für die normale Suche, Anhänge und Agentenlesezugriffe verborgen. Das Archivieren eines Projekts oder einer Bibliothek verbirgt diese ebenfalls vor dem zugewiesenen Agenten.",
      keywords: ["archiv", "archivieren", "wiederherstellen", "aus aktiven entfernen", "einmaliger zugriff", "berechtigung"]
    },
    journal: {
      title: "Journal und seine Breite",
      summary: "Das Journal rechts in den „Einstellungen“ zeigt aktive Probleme sowie den Verlauf von Ereignissen, Importen, Konflikten und Aktionen des Eigentümers.",
      steps: [
        "Öffne „Einstellungen“: Das Journal steht rechts. Oben stehen aktive Probleme mit Ursache und möglicher Maßnahme, darunter der Ereignisverlauf.",
        "Der Filter „Alle / Wichtige / Kritische“ ändert die angezeigten Verlaufseinträge. „Aktualisieren“, „Kopieren“ und „In Datei speichern“ helfen, Informationen ohne Abtippen weiterzugeben.",
        "Ziehe den linken Rand des Journals mit der Maus oder fokussiere ihn und nutze die Tasten ← und →. Die Breite lässt sich zwischen 280 und 2000 Pixeln einstellen.",
        "Die Schaltfläche zum Einklappen verkleinert das Journal zu einem schmalen Streifen und stellt beim Ausklappen die gewählte Breite wieder her. In einem schmalen Fenster wird die sichtbare Breite vorübergehend begrenzt, der gespeicherte Wert bleibt aber erhalten.",
        "Die Schaltfläche „Zum Bereich wechseln“ bei einem Ereignis öffnet den passenden Einstellungs- oder Aufgabenbereich. Das Journal ersetzt keine Sicherung."
      ],
      note: "Die Journalbreite wird in den Oberflächeneinstellungen gespeichert und beim Umzug des Arbeitsordners mitgenommen. Werte über der früheren Grenze von 640 Pixeln werden unterstützt.",
      keywords: ["journal", "breite", "verlauf", "probleme", "ereignisse", "filter", "640", "2000", "280"]
    },
    conflicts: {
      title: "Importkonflikte",
      summary: "Ein Konflikt entsteht, wenn dasselbe Objekt in einer neuen Fassung ankommt, das Archiv den Text aber nicht sicher automatisch wählen kann.",
      steps: [
        "Öffne „Einstellungen“ → „Import und Erfassung“ → „Quellexporte“ oder klicke im Journal beziehungsweise im Importergebnis auf „Konflikte öffnen“.",
        "Suche den strittigen Eintrag und klicke auf „Vergleichen“. Das Archiv zeigt die aktuelle Fassung, die eingehende Quellfassung und, sofern vorhanden, das vorherige Original.",
        "Wurde eine Unterhaltung oder ein Eintrag von Hand bearbeitet, lies die Unterschiede und wähle „Aktuelle behalten“ oder „Neue übernehmen“. Du kannst „Zusammengeführter Text“ bearbeiten und „Zusammenführung speichern“ klicken.",
        "Erlaubt die Quelle keine zuverlässige Zuordnung, steht „Im Original belassen“ bereit: Der Eintrag wird nicht automatisch eingesetzt, die Datei bleibt im Original.",
        "Eine Entscheidung lässt sich nicht erneut öffnen: Veraltete Versionsnummern werden abgelehnt. Fehlt ein Eintrag in einem neuen Paket, wird nichts gelöscht."
      ],
      note: "Eine neue Fassung wird nur dann automatisch übernommen, wenn ihr Datum nachweislich neuer ist und keine manuellen Änderungen vorliegen. Bei gleichem oder unbekanntem Datum fragt das Archiv nach. Du kannst mehrere Konflikte auswählen und eine Entscheidung auf alle ausgewählten Einträge anwenden — das Archiv fragt vor dem Anwenden nach einer Bestätigung, und veraltete Zusammenführungsentwürfe werden mit einem eigenen Status übersprungen.",
      keywords: ["konflikt", "vergleichen", "version", "übernehmen", "behalten", "zusammenführen", "import"]
    },
    backup: {
      title: "Sicherung und Wiederherstellung",
      summary: "Eine Sicherung enthält einen Datenbankauszug, die Originaldateien laut Manifest, prüfbare Einstellungen und Prüfsummen. Sie ist freiwillig, schützt aber vor Laufwerksverlust und Fehlern.",
      steps: [
        "Öffne „Einstellungen“ → „Sicherung“. Aktiviere „Sicherungen automatisch erstellen“, wähle einen Ordner auf einem anderen physischen Datenträger und lege Intervall und Aufbewahrungsdauer fest.",
        "Klicke auf „Jetzt sichern“ oder „Speichern“. Intervall 0 bedeutet nur manuell; 0 Tage Aufbewahrung heißt unbegrenzt. Alte Sicherungen mit unbekanntem Inhalt werden nicht gelöscht.",
        "Klicke für SFTP auf „SFTP-Sicherung“, bewahre den Wiederherstellungsschlüssel getrennt von den Sicherungen auf und gib Server, Ordner, Benutzer, Passwort sowie den Hostschlüssel-Fingerabdruck im Format SHA256: an.",
        "Zur Wiederherstellung klicke auf „Sicherung wiederherstellen“, wähle eine lokale oder per SFTP gelistete Sicherung und einen neuen leeren Ordner. Das Archiv prüft Auszug und jedes Original und öffnet dann einen getrennten Speicher.",
        "Die Wiederherstellung überschreibt das aktuelle Archiv nicht und deaktiviert alte Verbindungen und Modellschlüssel. Prüfe nach dem Öffnen Anhänge, Berechtigungen und Zeitpläne."
      ],
      note: "API-Schlüssel und DPAPI-Geheimnisse sind nicht in der Sicherung enthalten. Für die Wiederherstellung auf einem anderen Computer brauchst du den SFTP-Wiederherstellungsschlüssel.",
      keywords: ["sicherung", "backup", "wiederherstellen", "sftp", "zeitplan", "aufbewahrung"]
    },
    storage: {
      title: "Speicher verschieben",
      summary: "Der Arbeitsordner des Archivs kann auf ein anderes lokales oder wechselbares Laufwerk umziehen. Der alte Ordner bleibt als Rückkehrpunkt erhalten.",
      steps: [
        "Öffne „Einstellungen“ → „Speicher“ und klicke auf „Speicherort ändern“. Wähle einen eigenen leeren Ordner auf einem lokalen oder wechselbaren Laufwerk.",
        "Klicke auf „Speicherort prüfen“: Das Archiv schätzt den benötigten Platz mit Reserve; danach wird „Archiv verschieben“ verfügbar.",
        "Bestätige das Verschieben. Das Archiv beendet aktive Aufgaben, stoppt PostgreSQL, kopiert Cluster, Dateien und lokale Einstellungen, prüft die Prüfsummen und testet die neue Datenbank.",
        "Nach erfolgreicher Prüfung öffnet sich der neue Ordner. Wurde die Aufzeichnung nicht automatisch fortgesetzt, starte das Archiv mit demselben Befehl oder derselben Verknüpfung erneut.",
        "Für die Rückkehr zum Stand des vorherigen Ordners öffne dasselbe Fenster und klicke auf „Zum vorherigen Ordner zurückkehren“. Neue Daten bleiben im aktuellen Ordner und sind beim erneuten Umschalten verfügbar."
      ],
      note: "Ist das Arbeitslaufwerk nicht erreichbar, schließe die Anwendung und starte sie mit --storage-rollback; bei einem abweichenden Ordner ergänze das bisherige --data. Sicherungs- und SFTP-Ordner werden beim Umzug nicht ersetzt.",
      keywords: ["verschieben", "speicher", "umschalten", "rückkehr", "rollback", "laufwerk", "ordner"]
    },
    settings: {
      title: "Einstellungen",
      summary: "Die Einstellungen sind links nach Kategorien gruppiert, das gewählte Formular öffnet in der Mitte und das Ereignisjournal steht rechts.",
      steps: [
        "„Allgemein“: Sprache, Startbereich, Autostart, Öffnen des Archivs beim Start, Problemmeldungen, Archivbrowser und „Einrichtungsassistent starten“.",
        "„Darstellung“: Design, Oberflächenschrift, Schriftgröße, Listendichte, Textgröße für Chats und Dokumente sowie Code-Schrift. Änderungen wirken sofort.",
        "„Speicher“: aktueller Ordner, Datenmenge, freier Platz, Prüfung der Originale, Organisationsassistent, Neuindizierung der Suche und Umzug.",
        "„Import und Erfassung“: Codex-Protokollordner und Import. „Sicherung“: Sicherungen, Zeitplan und SFTP.",
        "„Sprachmodelle“: Verbindungen, Daten- und Aufgabenberechtigungen, Limits und Verbindungstest. „Verbindungen und Zugriff“: externe Agenten, Erweiterung und lokales Netzwerk.",
        "„Chat-Kategorien“, „Aktuelle Aufgaben“ und „Über“: Kategorien umbenennen, LLM-Warteschlange und Zeitpläne, Version, Build, Änderungsverlauf und Suche nach Aktualisierungen in einem Ordner."
      ],
      note: "Jedes Formular speichert nur seine eigenen Felder. Nicht gespeicherte Änderungen in einer anderen Kategorie bleiben bis zum Wechsel oder Schließen der Seite im Formular erhalten.",
      keywords: ["einstellungen", "allgemein", "darstellung", "speicher", "sicherung", "sprachmodelle", "kategorien", "über"]
    },
    access: {
      title: "Zugriff und Privatsphäre",
      summary: "Standardmäßig lauscht das Archiv nur auf 127.0.0.1 und sendet keine Materialien an Modelle oder ins Netzwerk. Zugriffe werden einzeln erteilt und können widerrufen werden.",
      steps: [
        "Öffne unter „Einstellungen“ → „Verbindungen und Zugriff“ die „Verbindungen“. Erstelle für jeden Agenten oder Collector eine eigene Verbindung, wähle Typ, erlaubte Sammlungen und eine Schreibsammlung.",
        "Der Verbindungsschlüssel wird nur einmal angezeigt. Kopiere ihn in die Client-Einstellungen; das Archiv speichert nur einen Hash. Gib einem Modell keine Collector-Schlüssel und keine persönlichen Dateien.",
        "Weise einem Agenten erlaubte Projekte und Bibliotheken in seiner Verbindung zu. Den Zugriff auf einen bestimmten Chat oder ein Material kannst du unter „Aktionen“ oder in der Vorschau sperren; eine Archivberechtigung gilt für eine Anfrage und eine begrenzte Zeit.",
        "Der Schalter „Modellzugriff“ in der Vorschau eines Chats, Gedächtniseintrags oder einer Anweisung steht über der Sammlungsberechtigung. Profile und Collector erhalten keine Routen zum Lesen des Verlaufs; ein Agent kann Einträge weder ändern noch löschen.",
        "Für Zugriff von einem anderen Gerät im lokalen Netzwerk aktiviere „Agentenzugriff im lokalen Netzwerk“, wähle eine private IPv4-Adresse und einen HTTPS-Port, starte das Archiv neu und gib dem Client Adresse, Zertifikatsfingerabdruck und Schlüssel. Nach Wiederherstellung einer Sicherung sind alte Verbindungen deaktiviert."
      ],
      note: "Das Aktivieren eines LLM, das Senden von Auszügen und kostenpflichtige Vorgänge erfordern eine Handlung des Eigentümers. Das Archiv veröffentlicht keine Daten und kontaktiert ohne deine Einstellungen keine Cloud.",
      keywords: ["zugriff", "privatsphäre", "verbindungen", "agent", "schlüssel", "sammlungen", "https", "lokales netzwerk", "berechtigungen"]
    },
    llm: {
      title: "Sprachmodelle (LLM)",
      summary: "Modelle sind optional. Das Archiv arbeitet ohne sie, und selbst ein kurzer Auszug wird erst gesendet, nachdem du ein Modell gewählt und bestätigt hast.",
      steps: [
        "Öffne „Einstellungen“ → „Sprachmodelle“ und klicke auf „Modell verbinden“. Gib Name, API-Typ, Basisadresse, Modellkennung und API-Schlüssel an.",
        "Markiere erlaubte Sammlungen, Quellen und Datentypen und dann Aufgaben: Suche, Chat-Kategorien, Klassifizierung von Projekten und Gedächtnis, Gedächtnisanalyse, Bildanalyse oder Zeitpläne.",
        "Lege Kontext, maximale Antwort, Tokenlimits und Preise fest und speichere. „Verbindung testen“ sendet eine Testanfrage und zählt zum Limit der Verbindung.",
        "Wechsle in der „Suche“ auf „Mit LLM“ und stelle eine Frage. Vor dem Senden zeigt das Archiv Modell, Sammlungen, Daten und Höchstumfang; ohne Bestätigung wird nichts gesendet.",
        "Aufgaben und Vorschläge findest du unter „Einstellungen“ → „Aktuelle Aufgaben“ sowie in „Projekten“, „Gedächtnis“ und im Organisationsassistenten. Das Übernehmen von Vorschlägen überschreibt keine manuellen Entscheidungen."
      ],
      note: "Eine Änderung an Verbindung, Rechten oder Limits verlangt eine neue Bestätigung. Scheitert eine Aufgabe oder wird sie gestoppt, pausiert sie und kann ab der gespeicherten Position fortgesetzt werden.",
      keywords: ["llm", "modell", "api", "schlüssel", "limit", "tokens", "suche mit llm", "zeitplan", "analyse"]
    },
    update: {
      title: "Aktualisierung",
      summary: "Eine neue Version wird unter demselben Windows-Benutzer über das bisherige Programm installiert. Das Archiv bewahrt deine Daten und das alte Programm für eine mögliche Rückkehr auf.",
      steps: [
        "Erstelle eine Sicherung und beende das Archiv über das Symbol im Infobereich. Stelle sicher, dass das alte Programm nicht läuft und die Laufwerke mit Archiv und alter Installation verfügbar sind.",
        "Starte den Installer der neuen Version unter demselben Windows-Benutzer und lasse den Programmordner unverändert. Prüfe den vorgeschlagenen Ordner der aktiven Daten: Bei Unklarheit wähle den vorhandenen Archivordner.",
        "Schaffe Platz: Als Richtwert mindestens das Vierfache deines Datenordners plus 2 GiB auf dem Datenlaufwerk sowie Platz in TEMP und neben dem Programm. Schalte den Computer nicht aus und starte das Archiv nicht parallel.",
        "Warte auf den Abschluss. Der Installer kopiert und prüft Daten, wendet Migrationen auf die Kopie an, bewahrt die alte Version auf und schaltet erst dann den Start um.",
        "Öffne das Archiv, prüfe Chats, Anhänge, Einstellungen und Sicherungen und erstelle eine neue Sicherung. Richte das alte Programm niemals auf die aktualisierte Datenbank."
      ],
      note: "Die Update-Prüfung findest du unter „Einstellungen“ → „Über“. Die ausdrückliche Schaltfläche prüft den gewählten Installationsordner und merkt ihn sich; beim ersten Mal wählst du den Ordner aus. Im selben Bereich kannst du freiwillig einen lokalen Zeitplan (1–720 Stunden) aktivieren: Eine geplante Prüfung vergleicht nur die Version und schreibt das Ergebnis ins Journal, ohne etwas herunterzuladen oder zu installieren. Der Netzwerkkanal bleibt ausgeschaltet, bis eine vertrauenswürdige HTTPS-Quelle veröffentlicht und das Vertrauen in die Signatur konfiguriert ist; es gibt keinen automatischen Download und keine automatische Installation aus dem Netz. Das Installationsprogramm startest du von Hand; nach einer Unterbrechung starte dasselbe Installationsprogramm erneut und lösche weder Markierungen noch Ordner von Hand.",
      keywords: ["aktualisierung", "installer", "version", "migration", "zurück", "0.9.0", "zeitplan", "journal", "netzwerk"]
    },
    diagnostics: {
      title: "Diagnose",
      summary: "Archivzustand, Journal und Dateiprüfung helfen zu verstehen, was passiert ist, ohne die Datenbank von Hand zu öffnen.",
      steps: [
        "Das Symbol „Einstellungen“ links zeigt die Zustandsfarbe, und die untere Leiste „Archiv- und Aufgabenstatus“ nennt die Zahl aktiver Aufgaben und Probleme.",
        "Klicke unter „Einstellungen“ → „Über“ auf „Status“. Ein Fenster zeigt Version, aktuelle Probleme und das Fehlerprotokoll der Sitzung; das Protokoll lässt sich kopieren oder in eine Datei speichern.",
        "Klicke unter „Einstellungen“ → „Speicher“ auf „Archivdateien prüfen“, um die Prüfsummen der Originale abzugleichen. Das Ergebnis nennt die Zahl geprüfter, fehlender und beschädigter Dateien.",
        "Das Journal rechts in den „Einstellungen“ enthält Importereignisse, Konflikte, Zustandsänderungen und Aktionen des Eigentümers. Suche ein Ereignis, lies Ursache und mögliche Maßnahme und klicke auf „Zum Bereich wechseln“.",
        "Bei einem Datenbank- oder Dienstfehler starte die Anwendung über den Infobereich neu. Tritt das Problem erneut auf, speichere Journal und Status; lösche keine Ordner oder Dienstdateien von Hand."
      ],
      note: "Dateiprüfung und Wiederherstellung ersetzen keine Sicherung. Die Diagnose sendet keine Daten nach außen.",
      keywords: ["diagnose", "status", "journal", "dateien prüfen", "fehler", "prüfsummen", "version"]
    }
  }
};
