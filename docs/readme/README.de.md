# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | **Deutsch** | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive** ist eine Windows-11-App, die **Dateien verschlüsselt und ohne lokalen Speicherverbrauch direkt auf Google Drive hochlädt** (**kompatibel mit Cryptomator 1.7+ Vault Format 8 / `SIV_GCM`**). Ziehen Sie Dateien per Drag & Drop oder Kopieren/Verschieben in den **eigenen Explorer** – im vertrauten Design und Funktionsumfang des Windows-Explorers – für den direkten Upload ohne lokalen Speicherverbrauch, oder nutzen Sie den integrierten **Windows-Explorer**, wenn Sie Dateien auch lokal behalten und dabei den echten Online- (nur in der Cloud ☁) / Offline-Status (auf dem PC gespeichert ✓) sehen möchten.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-de-dark.gif">
    <img src="../assets/gifs/hero-vault-de.gif" alt="CryptDrive-Vorschau: eigener Explorer, direkter verschlüsselter Drag-&-Drop-Upload, Windows-Explorer-Integration und 1-Klick-Sperre" width="880">
  </picture>
</p>

Sowohl Dateinamen als auch Dateiinhalte im Tresor werden vor dem Hochladen lokal auf Ihrem PC mit AES-256 verschlüsselt (die passwortgeschützte Schlüsseldatei `masterkey.cryptomator` sowie Änderungsdaten, Dateigrößen, Objektanzahlen und der Name des Tresorordners selbst liegen unverschlüsselt auf Google Drive).

- **Eigener Explorer im Look & Feel des Windows-Explorers – null Einarbeitungszeit**: Nutzen Sie Tabs, Adressleiste, Navigationsbereich, 7 Ansichtsmodi, Rahmenauswahl, Umbenennen per `F2`, Sofortsuche mit `Strg+F` (verschlüsselter lokaler Suchindex) sowie Hell-/Dunkel-Design genauso intuitiv wie im Windows-Explorer.
- **Per Drag & Drop oder Kopieren/Verschieben in den eigenen Explorer direkt verschlüsselt auf Google Drive hochladen (ohne lokalen Speicherverbrauch)**: Ziehen Sie Dateien aus dem Windows-Explorer per Drag & Drop oder Kopieren/Einfügen (Verschieben `Strg+X`→`Strg+V` / Kopieren `Strg+C`→`Strg+V`) in den eigenen Explorer, um Dateinamen und Inhalte im Arbeitsspeicher zu verschlüsseln und direkt auf Google Drive hochzuladen – für Google unsichtbar (Schutz vor Fehlalarmen automatischer Scans und Kontosperrungen) und selbst bei großen Übertragungen von externen HDDs/SSDs ohne lokalen Speicherverbrauch für Dateidaten (kleine Verwaltungsdaten wie Protokolle, Synchronisationsstatus und Suchindex werden lokal gespeichert). Verschieben und Kopieren innerhalb eines Tresors erfolgt vollständig in der Cloud (`0` Byte Download).
- **Wenn Sie Dateien auch lokal behalten möchten, nutzen Sie einfach den Windows-Explorer (Online-/Offline-Status (☁/✓) & 1-Klick-Verbergen)**: Jeder Tresor ist direkt in den Windows-Explorer integriert, sodass Sie Dateien bei Bedarf auch lokal auf dem PC vorhalten können. Nutzen Sie echten Online- (nur in der Cloud ☁) / Offline-Status (auf dem PC gespeichert ✓) und Rechtsklick **„Speicherplatz freigeben“** – was mit Cryptomator + Google Drive für Desktop nicht möglich war –, samt täglichem automatischem Entsperren und 1-Klick-Sperren & Verbergen beim Weggehen oder Teilen des Bildschirms (das Panel **„Letzte Aktivitäten“** im Infobereich zeigt zudem die echten entschlüsselten Dateinamen an).
- **Dual-Mount-Architektur pro Tresor (Virtuelles USB-Laufwerk `D:`/`Z:` mit 0 Byte SSD-Verbrauch + Treiberfreier Standardmodus) & Cryptomator-Kompatibilität**: Der **Standardmodus** nutzt direkt die native Windows 11 Cloud Files API (`cldapi.dll`) ganz ohne Zusatztreiber, Google Drive für Desktop oder Adminrechte. Mit separat installiertem Open-Source-**`Dokan` Library v2** steht zusätzlich der **Virtuelle USB-Laufwerk-Modus (`D:`–`Z:`)** außerhalb von „Dieser PC“ mit **0 Byte lokalem SSD-Dateiverbrauch** bereit (32-KiB-RAM-Entschlüsselung für Videos, Direktbearbeitung <= 16 MiB, Stream-Upload neuer Kopien > 16 MiB; bei Teilüberschreibungen > 16 MiB zuerst lokal speichern und dann kopieren). In **12 Sprachen** im Microsoft Store verfügbar und kompatibel mit **Cryptomator 1.7+ (Vault Format 8 / `SIV_GCM`)** (altes `SIV_CTRMAC` nicht unterstützt).

Unterstütztes OS: **Windows 11 (64-Bit)** | Unterstützte Cloud: **Google Drive**.

> **Produktkennzeichnung (Hinweis auf Unabhängigkeit)**: CryptDrive ist eine eigenständige Windows-App des unabhängigen Entwicklers `hinatamaxxx`. Es besteht keinerlei Verbindung zu „abylon CRYPTDRIVE“ der abylonsoft GmbH, Google LLC (Google Drive) oder Skymatic GmbH (Cryptomator).

---

## Bezug über den Microsoft Store

Die offizielle Verteilung erfolgt über den **Microsoft Store** (kostenloser App-Download + einmaliges In-App-Add-on): https://apps.microsoft.com/detail/9PDQ866BBNL0

- **Kostenloser Download + Einmalkauf (Einmalzahlung, kein Abo)**: Laden Sie die App kostenlos herunter und klicken Sie im Einrichtungsassistenten auf **„Demo-Tresor ohne Einrichtung testen“**, um den schreibgeschützten Online-Demo-Tresor direkt ohne OAuth-Schlüssel und ohne Google-Anmeldung auszuprobieren. Für eigene Tresore führen Sie vor dem Kauf die kurze OAuth-Schlüsselprüfung durch und erwerben anschließend das dauerhafte Einmalkauf-Add-on (keine monatlichen Gebühren), um sich bei Google anzumelden, den Lese-/Schreibzugriff auf Google Drive zu prüfen und Ihr eigenes Google Drive (kostenloses Kontingent oder große Tarife wie `Google AI Plus / Pro / Ultra` usw.) unverändert mit allen Funktionen und ohne Limit bei Tresoren, Dateien oder Speicher zu nutzen.
- **Keine Administratorrechte & automatische Updates**: Die Microsoft-Store-Version installiert ohne Adminrechte und erhält Updates automatisch. Private und geschäftliche Nutzung sind zulässig.
- **Einmalige Google-Drive-API-Einrichtung nur für eigene Tresore**: Für den Demo-Tresor ist keine Einrichtung nötig. Für eigene Tresore erstellen Sie einmalig in Ihrem eigenen Google-Cloud-Projekt einen kostenlosen Desktop-OAuth-Schlüssel (JSON, ca. 5–10 Minuten). Folgen Sie der [Google-API-Einrichtungsanleitung](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=de) ([Markdown auf Japanisch](../google-api-setup-guide.md)) oder fügen Sie den Prompt einfach in die Chrome-Erweiterung [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) ein.

---

## Funktionsvorschau (GIFs)

### 1. Dateien verschlüsseln und ohne lokalen Speicherverbrauch direkt auf Google Drive hochladen

Dateien werden im Arbeitsspeicher verschlüsselt und ohne lokale temporäre Kopie direkt zu Google Drive gestreamt. Selbst große Übertragungen von externen SSDs oder HDDs füllen Laufwerk C: nicht (Protokolle, Synchronisationsstatus und Suchindex werden lokal gespeichert).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-de-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-de.gif" alt="Drag & Drop in den eigenen Explorer für direkten verschlüsselten Upload ohne lokale temporäre Kopien" width="840">
  </picture>
</p>

### 2. Windows-Explorer-Integration & 1-Klick-Sperren und Verbergen

Im Alltag automatisch entsperrt wie ein externes Laufwerk, beim Weggehen oder Teilen des Bildschirms mit 1 Klick gesperrt und sofort aus dem Windows-Explorer verborgen.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-de-dark.gif">
    <img src="../assets/gifs/lock-and-tray-de.gif" alt="Windows-Explorer-Integration sowie 1-Klick-Sperren und Verbergen" width="840">
  </picture>
</p>

### 3. Automatische lokale AES-256-Verschlüsselung von Dateinamen (`.c9r`) und Inhalten

Vor dem Upload verschlüsselt CryptDrive lokal Dateinamen (AES-SIV) und Dateiinhalte (AES-256-GCM in 32-KiB-Blöcken). Dank Kompatibilität zu Cryptomator Vault Format 8 lässt sich derselbe Tresor auch auf Smartphones öffnen.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-de-dark.gif">
    <img src="../assets/gifs/cipher-transform-de.gif" alt="Lokale Umwandlung von Dateinamen und Inhalten in .c9r-Chiffrat vor dem Speichern in Google Drive" width="840">
  </picture>
</p>

### 4. Sofortiger Wechsel zwischen Hell- und Dunkel-Design (native 12-Sprachen-UI)

Unter **Allgemein → Erscheinungsbild (Design)** wechseln Sie mit einem Klick das Hell-/Dunkel-Design aller offenen Fenster und des Infobereich-Panels sofort.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-de.gif" alt="Ein-Klick-Wechsel zwischen hellem und dunklem Design in den App-Einstellungen" width="840">
</p>

---

## Offizielle Website & Dokumentation

- **Offizielle Website (Überblick, Vergleich, FAQ)**: https://hinatamaxxx.github.io/CryptDrive/?lang=de
- **Google-Drive-API-Anleitung (ca. 5–10 Min., bebildert)**: [Web-Anleitung](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=de) / [Markdown (Japanisch)](../google-api-setup-guide.md)
- **Praxisratgeber & Artikel (8 Artikel)**: [Ratgeber-Übersicht](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=de)
  - [Verschlüsseltes Google Drive unter Windows 11 als virtuelles USB-Laufwerk (D:/Z:) mit 0 Byte SSD-Verbrauch einbinden](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=de)
  - [Verschlüsselter Tresor-Workflow für volle SSDs durch KI-Ausgaben und große Video- oder Bildsammlungen](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=de)
  - [Sensible persönliche Daten und private Hobby-Dateien verschlüsselt in Google Drive speichern | Lokalen Speicher freigeben und Dateinamen verbergen](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=de)
  - [Private Ordner vor Bildschirmfreigaben oder beim Verlassen des Platzes verbergen | Tresor-Workflow mit 1-Klick-Sperre](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=de)
  - [Google Drive unter Windows 11 verschlüsseln | Praxisanleitung zur clientseitigen Verschlüsselung](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=de)
  - [Kann man Google-Drive-Ordner mit einem Passwort schützen? Standardverhalten & sichere Lösungen](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=de)
  - [Cryptomator-Tresore unter Windows ohne WinFsp und Sync-App nutzen | Direkt über die Windows Cloud Files API](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=de)
  - [Google-Drive-Verschlüsselungssoftware für Windows im Vergleich | CryptDrive, Cryptomator, VeraCrypt & OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=de)
- **Support & Fehlerbehebung**: https://hinatamaxxx.github.io/CryptDrive/support.html?lang=de
- **Kontakt- & Feedback-Formular**: https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=de
- **Datenschutzerklärung**: [Datenschutzerklärung (Web)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=de) / [docs/privacy.html](../privacy.html)
- **Technische Architektur**: [docs/architecture.md](../architecture.md)
- **Einrichtungsleitfaden für KI-Agenten**: [AGENTS.md](../../AGENTS.md)

---

## Erste Schritte (4 Schritte)

1. **Google-Verbindungsschlüssel (JSON) vorbereiten (einmalig, kostenlos, ca. 5–10 Min.)**
   Erstellen Sie in Ihrem eigenen Google-Cloud-Projekt einen OAuth-Schlüssel vom Typ „Desktopanwendung“. Folgen Sie der [Google-API-Anleitung](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=de) ([Markdown](../google-api-setup-guide.md)) oder fügen Sie den Prompt in die Chrome-Erweiterung [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) ein.
2. **Mit Google Drive verbinden**
   Öffnen Sie den Assistenten über **„Google-Drive-Einrichtungsassistent öffnen…“** (oder unter **„Konto“** in den Einstellungen), wählen Sie die heruntergeladene JSON-Datei aus (oder klicken Sie auf **„ID direkt eingeben“** für Client-ID und Secret) und klicken Sie auf **„Registrieren & Schlüssel prüfen“** / **„Registrieren und bei Google anmelden“**. Bei der Anmeldung erscheint ein mehrsprachiges 3-Schritte-Hinweisfenster; zeigt der Browser (synchron zur CryptDrive-Sprache) „Google hat diese App nicht überprüft“, wählen Sie **Erweitert** → **Öffnen von (App-Name)** → **Google-Drive-Berechtigung anhaken und Weiter**. Weitere Google-Konten fügen Sie über **„+ Google-Konto hinzufügen…“** auf derselben Seite hinzu und bleiben gleichzeitig angemeldet.
3. **Tresor einrichten**
   - **Neu erstellen**: Klicken Sie oben rechts auf **„Neuen Tresor erstellen“** und durchlaufen Sie 3 Schritte: (1) Name → (2) Speicherort (Standard `/My Drive/CryptDrive`) → (3) Passwort (mind. 8 Zeichen). Bewahren Sie den direkt danach angezeigten **Wiederherstellungsschlüssel** unbedingt sicher auf.
   - **Vorhandenen Tresor aus Google Drive importieren**: Über **„Vorhandenen Tresor importieren“** → **„Tresore in Google Drive suchen“** werden bestehende Cryptomator-Tresore direkt erkannt.
   - **Lokalen Cryptomator-Tresor verschieben**: Mit **„Einen Tresor auf diesem PC zu Google Drive verschieben“** laden Sie ihn verschlüsselt hoch (der lokale Originaltresor bleibt erhalten).
   - *Tipp*: Empfehlenswert ist **ein einziger Tresor mit Unterordnern wie auf einem Laufwerk D:** – so genügt ein Passwort.
4. **Entsperren und öffnen**
   Klicken Sie auf der Tresorkarte auf **„Entsperren“**, geben Sie Ihr Passwort ein und wählen Sie **„In CryptDrive öffnen“**.

---

## Programmoberfläche

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/de/explorer-dark.webp">
        <img src="../assets/screenshots/de/explorer.webp" alt="Eigener Explorer">
      </picture>
      <br><strong>Eigener Explorer</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/de/vaults-dark.webp">
        <img src="../assets/screenshots/de/vaults.webp" alt="Tresorliste und automatisches Entsperren">
      </picture>
      <br><strong>Tresorliste und automatisches Entsperren</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/de/transfer-dark.webp">
        <img src="../assets/screenshots/de/transfer.webp" alt="Übertragungsgeschwindigkeit und Fortschritt">
      </picture>
      <br><strong>Übertragungsgeschwindigkeit und Fortschritt</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/de/activity-dark.webp">
        <img src="../assets/screenshots/de/activity.webp" alt="Letzte Aktivitäten und Speicher im Infobereich">
      </picture>
      <br><strong>Letzte Aktivitäten und Speicher im Infobereich</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/de/vault-dark.webp">
        <img src="../assets/screenshots/de/vault.webp" alt="Tresoreinstellungen und Wiederherstellungsschlüssel">
      </picture>
      <br><strong>Tresoreinstellungen und Wiederherstellungsschlüssel</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/de/general-dark.webp">
        <img src="../assets/screenshots/de/general.webp" alt="Design und 12 Anzeigesprachen">
      </picture>
      <br><strong>Design und 12 Anzeigesprachen</strong>
    </td>
  </tr>
</table>

### Einstellungsfenster (linke Navigation)

- **Tresore**
  Registrierte Tresorkarten werden nach Google-Konto in einklappbaren Bereichen in Registrierungsreihenfolge gruppiert. Bei gleichzeitiger Anmeldung an mehreren Google-Konten lassen sich Tresore verschiedener Konten parallel entsperren und nutzen, ohne das Konto zu wechseln. Oben stehen **„Alle Tresore sperren“**, **„Vorhandenen Tresor importieren“** und **„Neuen Tresor erstellen“** bereit. Jede Karte fasst Status, lokalen Ordnerpfad, Aktionsschaltflächen (**„Entsperren“** / **„Sperren“**, **„In CryptDrive öffnen“**, **„Im Explorer öffnen“**, **„Einstellungen“**) sowie den Schalter **„Auf diesem PC automatisch entsperren“** zusammen.
- **Konto**
  Unterstützt die gleichzeitige Anmeldung an mehreren Google-Konten und zeigt E-Mail-Adresse, freien Speicher und Tresoranzahl an. Fügen Sie Konten über **„+ Google-Konto hinzufügen…“** hinzu (inkl. 12-Sprachen-OAuth-Hinweis in 3 Schritten), nutzen Sie das Menü **„⋯“** oben rechts jeder Karte für **„Abmelden…“** (sperrt zuerst nur entsperrte Tresore dieses Kontos) oder **„Konto entfernen…“** (entfernt registrierte Tresore, Auto-Entsperr-Schlüssel, Suchindizes und lokale Tresorordner dieses Kontos, während verschlüsselte Daten in Google Drive unberührt bleiben), melden Sie sich erneut an oder tauschen Sie die gemeinsame Google-API-JSON-Datei aus.
- **Allgemein**
  Bietet **„Erscheinungsbild (Design)“** (Hell / Dunkel / Automatisch mit Sofortwechsel), Anzeigesprache (12 Sprachen: 日本語, English, 简体中文, 繁體中文, 한국어, Español, Português (Brasil), Français, Deutsch, Bahasa Indonesia, ไทย, Tiếng Việt), Autostart bei Windows-Anmeldung, Klickverhalten des Infobereichssymbols, Bestätigungsdialog beim Löschen im CryptDrive-Explorer und Verknüpfung zur Windows-Anmeldeinformationsverwaltung.
- **Updates**
  Zeigt Version und Update-Status (die Microsoft-Store-Version wird automatisch über den Store aktualisiert).
- **Info**
  Version, Kompatibilität, Einrichtungsanleitung, CryptDrive-Lizenzbedingungen und Urheberrechtshinweise von Drittkomponenten direkt in der App.

### Infobereichssymbol & Panel „Letzte Aktivitäten“

- **Standardverhalten**: Links- oder Rechtsklick öffnet das vertikale Windows-11-Panel im OneDrive-Stil im Infobereich; Doppelklick links öffnet den CryptDrive-Explorer (anpassbar unter **„Allgemein“**).
- **Letzte Aktivitäten**: Zeigt laufende Übertragungen und aktuelle Vorgänge (Upload, Download, Auf PC speichern, Verschieben, Kopieren, Umbenennen, Löschen, Fehler) in absteigender Reihenfolge. Der Verlauf liegt nur im Arbeitsspeicher und wird beim Sperren des Tresors geleert. Unten wird der freie Speicher jedes verbundenen Google-Kontos angezeigt.

---

## Nutzung im Alltag

### CryptDrive-Explorer

Bedienen Sie Tresore wie im Windows-11-Explorer (Tabs, Adressleiste, Navigationsbereich, 7 Ansichten, `F2` Umbenennen, `Entf` Löschen, Rahmenauswahl [additiv bei aktivierten Elementkontrollkästchen], `Strg+N` neues Fenster, `Strg+F` Suche, `Strg+L` für den echten lokalen Pfad sowie Windows-11-Fluent-2-Kontrasthierarchie).

- **Uploads**: Drag & Drop, **„Dateien hinzufügen…“**, **„Ordner hinzufügen…“** oder `Strg+V` aus dem Windows-Explorer. Verschlüsselter Direktupload ohne lokale temporäre Kopien. Das Übertragungsfenster mit Geschwindigkeitsdiagramm und flüssigem 60-fps-Fortschrittsbalken erlaubt Pausieren, Fortsetzen und Abbrechen; Übertragungen laufen auch bei geschlossenem Explorer weiter. Währenddessen verhindern native Windows-APIs den automatischen Energiesparmodus, prüfen lokalen und Google-Drive-Speicherplatz vorab und warnen vor Herunterfahren/Neustart.
- **Verschieben & Kopieren im Tresor**: Ziehen, `Strg+X` → `Strg+V` oder `Strg+C` → `Strg+V`. Erfolgt direkt in der Cloud ohne Download oder erneuten Upload. Kopierte Elemente lassen sich auch in den Windows-Explorer einfügen.
- **Dateien öffnen**: Öffnen Sie Videos, Audio und Dokumente in Ihren Standard-Apps (reine Online-Dateien werden mit Fortschrittsanzeige geladen, Änderungen zurück in den Tresor synchronisiert).
- **Auf PC speichern…**: Entschlüsselt und exportiert ausgewählte Dateien oder Ordner in einen beliebigen lokalen Ordner (prüft vorab den freien Speicherplatz und benennt Duplikate als `Name (2)` statt zu überschreiben).
- **Löschen & geräteübergreifende Synchronisierung**: Löschvorgänge erfolgen nach Bestätigung nicht-optimistisch und verschieben Dateien (auch Ordnerinhalte mit Einzeldatei-Fortschritt) in den Google-Drive-Papierkorb (30 Tage lang wiederherstellbar, dort unter verschlüsseltem `.c9r`-Namen angezeigt). Änderungen anderer Geräte werden minütlich geprüft; gleichzeitige Bearbeitungen behalten beide Versionen ohne Überschreiben. Temporäre Dateien wie `desktop.ini`, `Thumbs.db`, `.DS_Store`, Office-Sperrdateien (`~$*` usw.), `*.tmp`, `*.crdownload` und `*.part` werden automatisch ausgeschlossen.

### Nativer Windows-Explorer (Empfohlene Aufteilung: Standardmodus vs. Virtuelles USB-Laufwerk)

Entsperrte Tresore lassen sich direkt im Windows-Explorer nutzen und verschwinden beim Sperren sofort. Da der Einbindungsmodus **pro Tresor frei wählbar** ist, empfiehlt sich folgende Aufteilung:

- **Standardmodus (Explorer-Integration · Standard) = „Alltags- und bearbeitete Dateien“**: Optimal für tägliche Dokumente (Word / Excel / PowerPoint), Notizen, PDF-Anmerkungen, laufende Projekte, Offline-Zugriff unterwegs und PCs, auf denen kein zusätzlicher Treiber (Dokan) installiert werden soll. Nur geöffnete Dateien werden lokal zwischengespeichert, sodass erneutes Öffnen und Speichern so schnell wie auf einer lokalen SSD laufen und Dateien über 16 MiB ohne Einschränkung überschrieben werden können (per Rechtsklick **„Immer auf diesem Gerät beibehalten“** oder **„Speicherplatz freigeben“** jederzeit umschaltbar).
- **Virtueller USB-Laufwerksmodus (`D:`–`Z:`, bei separat installiertem Dokan) = „Videos, selbst gescannte E-Books & Backup-Tresore“**: Optimal für Videotheken (Filme und Aufnahmen mit flüssigem Spulen), selbst gescannte/digitalisierte E-Books & Comics (große PDF / ZIP / CBZ direkt im Viewer öffnen), KI-Bild- und Fotoarchive sowie selten geänderte Backups. Nur die benötigten 32-KiB-Blöcke werden live im RAM entschlüsselt – selbst bei dutzenden GB bleibt der lokale SSD-Verbrauch für Dateiinhalte bei **0 Byte**, ohne manuelles „Speicherplatz freigeben“ und ohne entschlüsselte Cache-Reste nach dem Sperren.
- **Empfohlene Kombination & Tipp für Massen-Uploads**: Nutzen Sie zwei getrennte Tresore parallel – z. B. **„Alltag & Dokumente“ im Standardmodus** und **„Videos, gescannte E-Books & Backups“ im Virtuellen USB-Modus (`Z:`)**, um beide Stärken zu verbinden (Verschieben zwischen zwei Tresoren erfordert Ent- und Neuverschlüsselung wegen eigener Master-Keys; ordnen Sie zusammengehörige Daten daher besser in Ordnern innerhalb eines Tresors). Und **für große Massen-Uploads vieler Dateien ziehen Sie diese direkt per Drag-and-Drop (oder Einfügen) in den „CryptDrive-Explorer“ oben statt über `Z:` oder den integrierten Ordner**: vorhandene Zielordner werden parallel geprüft (bis zu 6 gleichzeitig), lokale SSD-Doppelschreibvorgänge entfallen, und weder Explorer-Symbollesungen noch Windows-Defender-Scans bremsen den Upload aus.

---

## Entsperren & Sicherheit

- **Passwortverwaltung & -stärke**: Ihr Passwort wird nirgends gespeichert und verlässt Ihren PC nie. Eine lokale Kopie von `masterkey.cryptomator` wird per Windows DPAPI zur schnellen Prüfung geschützt. Neue Tresore erfordern mind. 8 Zeichen; gegen Offline-Brute-Force empfehlen wir dringend eine **lange Passphrase aus mehreren Wörtern oder eine zufällige Zeichenfolge aus einem Passwortmanager**.
- **Auf diesem PC automatisch entsperren (beim Erstellen/Entsperren/Importieren standardmäßig aktiviert)**: Speichert den Entsperrschlüssel (nicht Ihr Passwort) DPAPI-geschützt in der Windows-Anmeldeinformationsverwaltung als `CryptDrive: <Tresorname>` (da **„Beim nächsten Mal auf diesem PC automatisch entsperren“** in den Dialogen zum Erstellen, Entsperren und Importieren standardmäßig angehakt ist, entfernen Sie das Häkchen oder schalten Sie den Schalter auf der Tresorkarte auf mobilen oder geteilten PCs aus; das erneute Aktivieren auf der Tresorkarte verlangt immer eine Passwortbestätigung).
- **Sperren**: Sperrt sofort mit 1 Klick, sofern keine Übertragung läuft und keine andere App eine Datei geöffnet hält (einschließlich Lese-Handles wie Videowiedergabe). Überschreibt die Schlüsselbytes im Arbeitsspeicher mit Nullen und verbirgt den Eintrag im Navigationsbereich sowie reine Cloud-Platzhalter (der lokale Ordner wird nur entfernt, wenn keine lokalen Dateien verbleiben). Auto-Entsperr-Schlüssel bleiben beim Sperren in der Anmeldeinformationsverwaltung erhalten (zum Entfernen deaktivieren Sie **„Auf diesem PC automatisch entsperren“** auf der Karte oder entfernen Tresor/Konto). Geöffnete oder fixierte Dateien bleiben nach dem Sperren entschlüsselt in `%USERPROFILE%\CryptDrive` – geben Sie sie per Rechtsklick **„Speicherplatz freigeben“** frei oder sperren Sie Windows beim Verlassen mit `Win+L`.
- **Bedrohungsmodell, Grenzen & 4-stufige überprüfbare Sicherheitsbasis (Details siehe [SECURITY.md](../../SECURITY.md))**: Da `masterkey.cryptomator` in Google Drive liegt, hängt die Vertraulichkeit von der Passwortstärke ab (keine Hardware-Key- oder Passkey-Verschlüsselung). Änderungsdaten, Dateigrößen, Objektanzahlen und Tresorordnername sind unverschlüsselt; Löschen, Zurücksetzen oder Austauschen von Chiffraten durch Angreifer mit Schreibzugriff auf Google Drive ist nicht erkennbar. Der OAuth-Scope umfasst Vollzugriff auf Drive (`drive`). Obwohl kein kostenpflichtiges manuelles Code- oder Krypto-Audit durch Dritte durchgeführt wurde, sichern 4 überprüfbare Ebenen Transparenz und Sicherheit: ① **Offizielle Microsoft-Store-Prüfung & ausschließlich Microsoft-signierte MSIX-Auslieferung** (keine eigenständigen `.exe`-Dateien außerhalb des Stores), ② **Vollständiger öffentlicher Quellcode auf GitHub & private Schwachstellenmeldung über [SECURITY.md](../../SECURITY.md)**, ③ **GitHub Secret Scanning (Push Protection) & kontinuierliche Dependabot-Schwachstellenüberwachung** und ④ **Keine Entwicklerserver** (direkte HTTPS-Kommunikation PC ⇄ offizielle Google-API sowie automatisierte RFC-3394-/RFC-5297-AES-SIV- und Cryptomator-VF8-Testvektor-Prüfungen).
- **Wiederherstellungsschlüssel (`XXXX-XXXX-…`)**: Ermöglicht das Entsperren und Zurücksetzen bei vergessenem Passwort. Jederzeit einsehbar unter **„Einstellungen“** → **„Wiederherstellungsschlüssel anzeigen…“** (mit Passwortabfrage); beim Kopieren wird er aus Windows-Zwischenablageverlauf und Cloud-Sync ausgeschlossen.
- **Passwortänderung & `.bkup`**: Schreibt nur die Schlüsseldatei neu und ist sofort fertig. Wie bei Cryptomator bleibt das vorherige Schlüssel-Backup (`masterkey.cryptomator.XXXXXXXX.bkup`) erhalten. Bei Verdacht auf Passwortkompromittierung erstellen Sie bitte einen neuen Tresor und übertragen die Daten.
- **Tresor entfernen oder löschen (2-stufige Bestätigung)**: **„Aus der Liste entfernen…“** löscht Eintrag, Auto-Entsperr-Schlüssel, Explorer-Anzeige und lokalen Tresorordner (inkl. Offline-Dateien) auf diesem PC, während der Tresor in Google Drive erhalten bleibt. **„Tresor löschen…“** (rote Schaltfläche) verlangt Passwortbestätigung sowie die Eingabe von `delete my data`, verschiebt den Tresor in den Google-Drive-Papierkorb und bereinigt lokale Daten.

---

## Migration und Parallelbetrieb mit Cryptomator

CryptDrive liest und schreibt Vault Format 8 (`SIV_GCM`) direkt ohne Konvertierung – es handelt sich **nicht um eine Einbahnstraße**. Sie können denselben Tresor unter Windows mit CryptDrive und auf macOS, Linux sowie Smartphones mit Cryptomator gemeinsam nutzen.

| Punkt | Cryptomator-Kompatibilitätsspezifikation |
| --- | --- |
| Dateinamen | AES-SIV-Verschlüsselung (`.c9r`); Namen > 220 Zeichen werden in `.c9s`-Ordner aufgeteilt |
| Dateiinhalte | AES-256-GCM (32-KiB-Blöcke) |
| Ordnerstruktur | `dir.c9r` samt Sicherung `dirid.c9r` |
| Hauptschlüsseldatei | `masterkey.cryptomator` (scrypt + RFC 3394 AES Key Wrap); Passwortänderungen in beiden Apps bleiben wechselseitig kompatibel |
| Schlüssel-Backups | `masterkey.cryptomator.XXXXXXXX.bkup` (erste 4 Bytes SHA-256); bestehende Backups bleiben erhalten |
| Wiederherstellungsschlüssel | **Abweichendes Anzeigeformat** (44 englische Wörter bei Cryptomator, alphanumerisch `XXXX-XXXX-…` bei CryptDrive). Da der zugrunde liegende Tresorschlüssel identisch ist, bleiben vorhandene 44-Wort-Schlüssel in Cryptomator gültig |

Kryptografische Primitive (scrypt, AES-SIV, RFC 3394 usw.) werden in automatisierten Tests gegen öffentliche RFC-Testvektoren geprüft. Details in [docs/architecture.md](../architecture.md).

---

## Google-Drive-Limits

Stand November 2026. Aktuelle Werte siehe [Google Drive API Usage Limits](https://developers.google.com/workspace/drive/api/guides/limits).

| Limit | Wert | Auswirkung in CryptDrive |
| --- | --- | --- |
| Upload-Kontingent | Bis zu 750 GB pro Tag und Konto | Große Migrationen verteilen sich auf mehrere Tage (Fortsetzen nach ca. 24 Stunden) |
| Speicherplatz | Google-Konto-Speicher (geteilt mit Gmail & Fotos) | Freier Speicher wird unter **„Konto“** und im Infobereich angezeigt |
| Maximale Dateigröße | Bis zu 5 TB pro Datei | Praktisch unbegrenzt |
| Nutzerlimit (nicht verifizierte App) | Maximal 100 Nutzer insgesamt | Ausreichend für Privatpersonen, Familien und kleine Teams |
| Anmeldedauer | 7 Tage bei Status „Test“ | Gemäß Anleitung auf **„In Produktion“** umstellen für dauerhafte Anmeldung |
| API-Kosten | Normalnutzung kostenlos | Keine Kosten ohne verknüpftes Rechnungskonto |

---

## Datenschutz, Deinstallation & Fehlerbehebung

### Datenschutz

In der aktuellen Google-Drive-Anbindung betreibt CryptDrive keine Entwicklerserver; Tresordaten fließen direkt per HTTPS zwischen Ihrem PC und der Google Drive API (getrennt davon sendet die App reine Leseanfragen `GET`/`HEAD` ohne Nutzerdaten an GitHub Pages für die Anmelde-Abschlussseite, Erreichbarkeitsprüfung der Anleitung, `ai-prompts.json` sowie den Online-Demo-Tresor vor dem Kauf. Kauf und Lizenzprüfung der Microsoft-Store-Version laufen ausschließlich über den Microsoft Store und die native Windows-API `Windows.Services.Store`, ganz ohne Entwicklerserver). OAuth-Token und Schlüsselkopien werden mit Windows DPAPI geschützt, lokale Suchindizes mit AES-256-GCM verschlüsselt, und es werden weder Telemetrie noch Analysedaten gesendet. *(Hinweis: Sollten künftige Updates weitere Dienste wie OneDrive ergänzen, können sich Authentifizierung oder Kommunikation ändern und werden in den Release Notes sowie der Datenschutzerklärung bekannt gegeben.)* Siehe [Datenschutzerklärung](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=de) ([docs/privacy.html](../privacy.html)).

### Deinstallation

Deinstallieren Sie die App unter Windows über **Einstellungen → Apps → Installierte Apps**. Ihre verschlüsselten Tresore auf Google Drive bleiben erhalten.

Bei der Microsoft-Store-Version bleiben nach der Deinstallation **Auto-Entsperr-Schlüssel in der Anmeldeinformationsverwaltung** sowie **entschlüsselte lokale Dateien unter `%USERPROFILE%\CryptDrive`** bestehen. Falls nicht mehr benötigt, deaktivieren Sie vorab auf jeder Tresorkarte **„Auf diesem PC automatisch entsperren“** (oder nutzen Sie **„⋯“ → „Konto entfernen…“** unter **„Konto“**, um Schlüssel und lokale Tresorordner des Kontos gebündelt zu löschen) oder entfernen Sie danach manuell `CryptDrive:`-Einträge in der Windows-Anmeldeinformationsverwaltung sowie `%USERPROFILE%\CryptDrive`.

### Fehlerbehebung

| Symptom | Häufige Ursache & Lösung |
| --- | --- |
| `redirect_uri_mismatch` | OAuth-Clienttyp ist nicht **„Desktopanwendung“** |
| `access_denied` / App gesperrt | Veröffentlichungsstatus steht noch auf „Test“ – unter Zielgruppe auf **„App veröffentlichen“** klicken |
| Anmeldung läuft nach ca. 7 Tagen ab | Veröffentlichungsstatus steht noch auf „Test“ |
| Google-Drive-Zugriff nicht erteilt | Das Google-Drive-Berechtigungsfeld wurde im Zustimmungsbildschirm abgewählt |
| Tägliches Upload-Limit erreicht | 750-GB/Tag-Limit von Google Drive – nach ca. 24 Stunden erneut versuchen |
| „Ordner/Datei wird verwendet“ beim Überschreiben auf dem Virtuellen USB-Laufwerk | Beim Überschreiben in einen im Datei-Explorer geöffneten Ordner (besonders mit großen `.exe`- / `.msi`-Installationsprogrammen) können sich Windows-Defender-Scan oder Symbolabruf vorübergehend überschneiden. Einige Sekunden (bei großen Dateien bis zu einigen Dutzend Sekunden) warten und **Wiederholen** klicken – oder den Zielordner vor dem Kopieren schließen |

In der Microsoft-Store-Version werden tägliche Protokolle unter `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs` abgelegt.

---

## Versionsverlauf

*Entstanden nach der Prototyp- und Neuaufbau-Phase v0.7–v0.18 (2026/10–11) ohne externe Abhängigkeiten mit reiner C#-Verschlüsselungs-Engine und nativer Windows-11-Integration.*

- **v1.1.7** (2026/12/21): Interne Zustandsverwaltung für den Standardmodus und den virtuellen USB-Laufwerksmodus vereinheitlicht und verschlankt sowie die Änderungserkennung bei paralleler Synchronisierung verbessert; Schutz zum Ausschluss externer symbolischer Links und Junctions im Standardmodus, priorisiertes Löschen temporärer Ansichtsdateien und Reaktionsfähigkeit beim Beenden der App sowie beim Herunterfahren von Windows sowie das Überschreiben des Schlüsselspeichers beim Beenden der Bridge verbessert.
- **v1.1.6** (2026/12/20): Verstärktes Überschreiben (Zeroing) von Arbeitsspeicher bei Streaming-Schreibvorgängen großer Dateien auf virtuellen USB-Laufwerken und bei der Verarbeitung verschlüsselter Dateinamen; verbesserte Wiederherstellung bei Teilfehlern beim Aufklappen von Ordnern im Standardmodus, kryptografische Header-Prüfung bei der Synchronisierung leerer Dateien sowie Schutzmaßnahmen beim Löschen langer Dateinamen (.c9s) und speziell benannter Ordner.
- **v1.1.5** (2026/12/20): Automatische Wiederholung und Sicherung als Konfliktkopie bei kurzen Verbindungsabbrüchen oder Bearbeitungskonflikten beim Speichern auf virtuellen USB-Laufwerken, schreibgeschütztes Einbinden schreibgeschützter geteilter Ordner sowie Schutz verschobener Dateien während Ordnerlöschungen; stabileres Vorauslesen bei der Videowiedergabe, schnellere Änderungsübernahme bei vielen Ordnern und bessere Drosselung von Fehler-Wiederholungen.
- **v1.1.4** (2026/12/19): In-App-Updateprüfung über den Microsoft Store und sicheres „Aktualisieren und neu starten“ (schützt laufende Übertragungen und geöffnete Dateien, erkennt externe Store-Updates und startet sauber neu); erweiterte Deinstallationshinweise in der Datenschutzerklärung.
- **v1.1.3** (2026/12/19): Verbesserte NFD-Dateinamenkompatibilität mit Cryptomator unter macOS / iOS, Behandlung von Zeitstempeln vor 1601 und automatische Wiederherstellung beschädigter lokaler Zustandsdateien.
- **v1.1.2** (2026/12/19): Startmenü-Verknüpfungen 1:1 vereinheitlicht: „CryptDrive“ öffnet Einstellungen, „CryptDrive Explorer“ öffnet den integrierten Explorer.
- **v1.1.1** (2026/12/19): Verbesserte Online-Lizenzwiederherstellung im Microsoft Store direkt nach Installation auf einem anderen PC und bei „Kauf wiederherstellen“.
- **v1.1.0** (2026/12/18): Virtueller USB-Laufwerksmodus (Dokan, D:–Z:) mit 0 Byte lokalem SSD-Verbrauch; Suchfeld-Löschbutton (×), automatische Erkennung gelöschter Cloud-Tresore, Fokus-Rückkehr nach Browser-Login und 16:9-Einstellungslayout.
- **v1.0.3** (2026/12/14): Erstveröffentlichung im Microsoft Store (12 Sprachen, sofort nutzbarer Demo-Tresor ohne Einrichtung, OAuth-Prüfung vor dem Kauf und kostenloser KI-Einrichtungs-Prompt).

---

## Entwickler & Lizenz

### Selbst kompilieren (.NET 10 SDK erforderlich)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Microsoft-Store-MSIX und Store-Grafiken erstellen
```

Für die Einrichtung mithilfe eines KI-Agenten siehe [AGENTS.md](../../AGENTS.md).

### Lizenz

Der Quellcode ist öffentlich einsehbar. Jedermann darf ihn prüfen und auditieren, und **Sie dürfen CryptDrive für den eigenen privaten oder geschäftlichen Gebrauch frei aus dem Quellcode selbst kompilieren** ([LICENSE.txt](../../LICENSE.txt)). Auch die Microsoft-Store-Version darf privat, geschäftlich und gewerblich genutzt werden.

Untersagt ist jedoch die Weitergabe, Veröffentlichung, gemeinsame Nutzung oder der Verkauf selbst kompilierter ausführbarer Dateien, Installationsprogramme, Pakete oder modifizierter Versionen an Dritte. Eigene Builds erhalten keine automatischen Updates; für sofortigen Einsatz mit automatischen Updates beziehen Sie CryptDrive bitte über den Microsoft Store.

CryptDrive wird **„wie besehen“ (AS IS)** ohne jegliche Gewährleistung bereitgestellt; dies gilt nicht für Schäden aufgrund von Vorsatz oder grober Fahrlässigkeit des Urheberrechtsinhabers sowie in Fällen, in denen ein Haftungsausschluss oder eine Haftungsbeschränkung nach dem japanischen Verbrauchervertragsgesetz oder anderen zwingenden gesetzlichen Verbraucherschutzvorschriften unzulässig ist. Soweit der Urheberrechtsinhaber nach dem japanischen Verbrauchervertragsgesetz oder anderen anwendbaren Gesetzen für leichte Fahrlässigkeit haftet, ist die Haftung auf den tatsächlich für die Softwarelizenz gezahlten Betrag begrenzt. Für unabhängige Datensicherungen wichtiger Dateien auf separaten Datenträgern sind Sie selbst verantwortlich (Details siehe [LICENSE.txt](../../LICENSE.txt) und [Datenschutzerklärung](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=de)).

Intern genutzte Drittkomponenten (.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions) unterliegen ihren jeweiligen MIT-Lizenzen ([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt); native Windows-Laufzeitbinärdateien im eigenständigen Paket unter den Microsoft-.NET-Library-/Windows-SDK-Weiterverbreitungslizenzen; die optionale `Dokan` Library v2 [`dokan2.dll` / `dokan2.sys`] für den virtuellen USB-Laufwerksmodus ist nicht enthalten und wird bei Bedarf separat vom Benutzer installiert). Die Verschlüsselungs-Engine, der Google-Drive-API-v3-Client und der CryptDrive-Explorer (`src/CryptDrive/Explorer`) wurden in C# auf Basis öffentlicher Spezifikationen, des .NET-10-WPF-Fluent-Themes (MIT) und öffentlicher Windows-APIs umgesetzt (siehe [docs/architecture.md](../architecture.md)).
