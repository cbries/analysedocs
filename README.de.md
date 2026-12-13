# AnalyseDocs

[English](README.md) | **Deutsch**

Ein lokales .NET-Werkzeug für PDFs und Word-Dokumente mit Weboberfläche und
Kommandozeile: Es lässt ein
bildfähiges Ollama-Modell Datum, Titel und Kategorie vorschlagen und erstellt
zunächst einen überprüfbaren JSON-Plan. Beim Ausführen werden die Dateien
standardmäßig **kopiert**; die Originale bleiben erhalten.
Fotos und Videos können chronologisch nach Tagen einsortiert und anschließend
in einer Mediengalerie nach Datum und Medientyp durchsucht werden.

![AnalyseDocs-Übersicht nach der Analyse von drei Beispieldokumenten](docs/screenshot.png)

## Schnellstart mit Docker unter Linux

`./scripts/install.sh` legt bei Bedarf eine lokale Konfiguration und die
Standardordner an und startet die Anwendung. Ollama muss separat auf dem Host
laufen. Weitere Optionen und manuelle Einrichtung siehe [Docker unter Linux](#docker-unter-linux).

## Voraussetzungen

- .NET SDK 10
- Für die Weboberfläche einmalig Node.js ab 22.13 oder ab 24 und npm zum Erstellen der lokalen
  Tailwind-, Font-Awesome- und PDF.js-Dateien
- Poppler-Werkzeuge `pdfinfo`, `pdftotext` und `pdftoppm` im `PATH`
- Für Word-Dateien (`.doc`, `.docx`): LibreOffice Writer (`libreoffice` im
  `PATH`). Das Docker-Image enthält LibreOffice Writer.
- Für die Mediengalerie: FFmpeg (`ffmpeg` im `PATH`) für kleine Bild-/Video-
  Vorschaubilder und bei Bedarf browserkompatible Wiedergabe. Im Docker-Image enthalten.
- Empfohlen: Tesseract OCR mit deutschem Sprachpaket (`deu`). Ohne Tesseract
  arbeitet das Modell nur mit den Seitenbildern und eventuell eingebettetem
  PDF-Text; Datumsangaben sind dann besonders unsicher.
- Lokal laufendes Ollama auf `127.0.0.1:11434` mit einem bildfähigen Modell,
  standardmäßig `gemma4:e4b` (gegebenenfalls vorher mit `ollama pull gemma4:e4b`
  installieren). Ein reines Textmodell reicht für gescannte Seiten nicht aus.

Unter Fedora können die OCR-Werkzeuge beispielsweise mit
`sudo dnf install tesseract tesseract-langpack-deu` installiert werden.

Die Dokumente und Seitenbilder werden zur KI-Analyse ausschließlich an diesen lokalen
Ollama-Endpunkt gesendet; Proxy und HTTP-Weiterleitungen sind deaktiviert.
Das Herunterladen eines Modells selbst benötigt eine Internetverbindung.
Der Plan und die Konsolenausgabe können vertrauliche Informationen enthalten.

## Ollama starten

Wenn Ollama als Systemdienst installiert ist, den Status prüfen und den
Dienst bei Bedarf starten:

```bash
systemctl status ollama
sudo systemctl start ollama
```

Alternativ, wenn kein Ollama-Dienst läuft, den Server in einem eigenen
Terminal starten und dieses geöffnet lassen:

```bash
ollama serve
```

In einem zweiten Terminal das benötigte Modell einmalig herunterladen und
prüfen, ob es verfügbar ist:

```bash
ollama pull gemma4:e4b
ollama list
```

Anschließend kann die WebApp oder die Kommandozeile verwendet werden. Läuft
Ollama bereits, ist kein weiterer Start erforderlich.

## Docker unter Linux

Docker Engine mit Compose und ein lokal laufendes Ollama wie oben beschrieben
werden benötigt. Das Image enthält die WebApp, ihre lokalen UI-Dateien,
Poppler und Tesseract mit Deutsch und Englisch; .NET und Node.js sind auf dem
Host nicht erforderlich. Das Ollama-Modell wird nicht in das Image eingebaut.
Der Image-Build lädt Basis-Images und Build-Abhängigkeiten aus dem Internet;
Dokumente und App-Daten gehören nicht zum Build-Kontext.

Im Projektordner eine eigene Konfiguration anlegen:

```bash
cp .env.example .env
mkdir -p "$HOME/AnalyseDocs/Eingang/Dokumente" \
  "$HOME/AnalyseDocs/Eingang/Fotos_und_Videos" \
  "$HOME/AnalyseDocs/Archiv/Dokumente" \
  "$HOME/AnalyseDocs/Archiv/Fotos_und_Videos" \
  "$HOME/.local/share/AnalyseDocs"
id -u
id -g
```

Die Beispielkonfiguration verwendet `$HOME/AnalyseDocs` als Arbeitsbereich.
Dokumente starten mit `Eingang/Dokumente` und `Archiv/Dokumente`, Medien mit
`Eingang/Fotos_und_Videos` und `Archiv/Fotos_und_Videos`. Der gesamte
Arbeitsbereich wird eingebunden: Weitere Unterordner können frei ausgewählt
werden, das übrige Home-Verzeichnis bleibt außerhalb des Containers.
Die Weboberfläche zeigt den eingebundenen Docker-Arbeitsbereich als Hinweis
an, auch im Bereich Fotos und Videos; in der Mediengalerie steht er im
Archiv-Dialog.
`WORKSPACE_DIR` und die vier Eingabe-/Ausgabevorgaben können in `.env`
angepasst werden; alle lokalen Pfade müssen absolute, vorhandene Verzeichnisse
sein. `${HOME}` wird von Compose zum Home-Pfad des aufrufenden Benutzers
aufgelöst, daher Docker nicht mit einem anderen Benutzer oder `sudo` starten.
Für SMB-Adressen in
`INPUT_DIR` oder `OUTPUT_DIR` gilt die zusätzliche Einrichtung im Abschnitt
„SMB mit Docker“. `ANALYSEDOCS_UID` und
`ANALYSEDOCS_GID` auf die ausgegebenen Werte setzen; optional `WEB_PORT`
ändern. Der Benutzer muss Arbeitsbereich und Datenverzeichnis lesen und
schreiben können. Die separaten `INPUT_MOUNT_DIR`-/`OUTPUT_MOUNT_DIR`-Mounts
können zusätzliche lokale Bereiche außerhalb des Arbeitsbereichs freigeben.
Die Eingabe ist bewusst schreibbar eingebunden, damit auch **Verschieben**
funktioniert. Für ausschließliches Kopieren kann der Eingabe-Mount in
`compose.yaml` mit `read_only: true` versehen werden; Verschieben schlägt
dann fehl.

Als Datenverzeichnis kann das bestehende `~/.local/share/AnalyseDocs` verwendet
werden; in `.env` muss der ausgeschriebene absolute Pfad stehen, nicht `~`.
Kategorien, Regeln, Pläne und Planverweise liegen dann auf dem Host und bleiben
nach einem Container-Neustart erhalten. Neu geschriebene Dateien sind unter
Unix nur für den ausführenden Benutzer zugänglich. Die Bind-Mounts verwenden
im Container dieselben absoluten Pfade wie auf dem Host: Bereits gespeicherte
Pläne bleiben nutzbar, sofern alle darin referenzierten Quell-, Archiv- und
individuellen Planpfade tatsächlich eingebunden sind. Andere Pfade müssen bei
Bedarf zusätzlich eingebunden werden. Die Ordnerauswahl sieht nur Pfade, die
im Container vorhanden oder eingebunden sind.

```bash
./start.sh
```

Das Skript baut das Image bei Bedarf neu und zeigt die Ausgabe im Vordergrund.
Mit `Strg+C` wird der Container gestoppt. Für den Hintergrundstart stattdessen:

```bash
./start.sh -d
docker compose logs -f
```

Die Oberfläche ist anschließend unter <http://127.0.0.1:5185> beziehungsweise
dem gewählten Port erreichbar. Zum Entfernen des Containers: `docker compose down`. Die
eingebundenen Dateien bleiben dabei erhalten. `Paths__Input`, `Paths__Output`
und `ANALYSEDOCS_DATA_DIR` werden in `compose.yaml` aus `.env` gesetzt; weitere
.NET-Konfiguration kann dort unter `environment` ergänzt werden.

Die Compose-Konfiguration verwendet unter Linux bewusst **Host-Netzwerk**:
Die WebApp bindet standardmäßig ausschließlich an `127.0.0.1`, und das im
Host-Netzwerk nur auf `127.0.0.1:11434` laufende Ollama bleibt erreichbar,
ohne es für andere Rechner freizugeben. Es gibt standardmäßig keine
Port-Freigabe nach außen
und keine Anmeldung; andere lokale Benutzer und Programme können die WebApp
dennoch bedienen. Das Host-Netzwerk bietet keine Netzwerk-Isolation gegenüber
dem Host. Docker Desktop und andere Betriebssysteme benötigen gegebenenfalls
eine andere Netzwerkkonfiguration; diese Compose-Anleitung richtet sich an
Linux mit Docker Engine.

#### Zugriff aus dem Netzwerk

Die WebApp beantwortet Anfragen nur von Loopback-Adressen mit Host-Header
`127.0.0.1`, `localhost` oder `[::1]`; alles andere erhält `403`. Das
schützt vor DNS-Rebinding und verhindert, dass ein versehentlich offener Port
die Anwendung ohne Anmeldung freigibt. Soll die Oberfläche z. B. von einem
Server im Heimnetz direkt per HTTP bedient werden, müssen in `.env` drei Werte
gesetzt werden:

```dotenv
WEB_BIND=0.0.0.0
ALLOWED_NETWORKS=192.168.1.0/24
ALLOWED_HOSTS=192.168.1.20,meinserver,meinserver.fritz.box
```

`WEB_BIND` bestimmt die Bind-Adresse von Kestrel, `ALLOWED_NETWORKS` die
erlaubten Absendernetze (CIDR oder einzelne Adressen, durch Komma getrennt)
und `ALLOWED_HOSTS` die Host-Namen bzw. Adressen, unter denen die Oberfläche
im Browser aufgerufen wird. Anfragen mit anderem Host-Header werden weiterhin
abgelehnt; `ALLOWED_NETWORKS` ohne `ALLOWED_HOSTS` verhindert den Start.
Ohne Docker entsprechen die Werte `Kestrel__Endpoints__Local__Url`,
`Access__AllowedNetworks` und `Access__AllowedHosts`. Die Firewall des Hosts
muss den Port zusätzlich freigeben. **Es gibt weiterhin keine Anmeldung:**
Jedes Gerät im freigegebenen Netz kann Dokumente und Medien einsortieren,
verschieben oder aussortieren. Nur in einem vertrauenswürdigen Netz
verwenden; für Zugriff von außerhalb einen Reverse-Proxy mit Anmeldung oder
einen SSH-Tunnel (`ssh -L 5185:127.0.0.1:5185 benutzer@server`) nutzen.

Bei IPv6 muss auch das verwendete IPv6-Heimnetz in `ALLOWED_NETWORKS` stehen,
wenn Geräte über ihre globalen IPv6-Adressen verbinden. Ein vom Internetanbieter
vergebenes Präfix kann sich ändern; dann muss die Freigabe angepasst werden.
Alternativ kann der Aufruf über die freigegebene IPv4-Adresse erfolgen. Die
Freigabe gilt für die gesamte WebApp, nicht nur für die Galerie.

Bei SELinux können Bind-Mounts trotz passender Unix-Rechte verweigert werden.
Eine Möglichkeit ohne Änderungen an den Labels der Host-Dateien ist die
mitgelieferte optionale Compose-Ergänzung:

```bash
docker compose -f compose.yaml -f compose.selinux.yaml up --build -d
docker compose -f compose.yaml -f compose.selinux.yaml logs -f
docker compose -f compose.yaml -f compose.selinux.yaml down
```

Diese Option **deaktiviert die SELinux-Isolation für diesen Container**;
andere Docker-Schutzmechanismen bleiben bestehen. Alternativ können die
Bind-Mounts passend zur lokalen SELinux-Konfiguration freigegeben werden.
Automatisches Umlabeln ist bewusst nicht aktiviert, damit bestehende
Dokumentverzeichnisse nicht verändert werden.
Bei Rootless Docker beziehungsweise User-Namespace-Remapping können abweichende
UID-Zuordnungen zusätzliche Anpassungen der Verzeichnisrechte erfordern.

## Weboberfläche

### Fotos und Videos nach Tagen sortieren

Im Navigationsbereich **Fotos und Videos** können ein oder mehrere
Medienordner einschließlich Unterordnern und ein vorhandener Zielordner
ausgewählt werden. Die Vorschau zeigt für jedes Medium den Zieltagesordner
(`YYYY-MM-DD`), die verwendete Datumsquelle und gegebenenfalls Hinweise.
Die Schritte sind als Tabs **Auswahl und Bestand**, **Vorschau prüfen** und
**Einsortieren** getrennt. Vor der Ausführungsbestätigung werden Fotos, Videos
und andere (nicht unterstützte) Dateien gezählt; überlappende Eingaben werden
nicht doppelt gezählt. Die Bestätigung zeigt Anzahl und Datenmenge der
vorbereiteten Dateien. Beim Suchen ist der Fortschritt unbestimmt, danach
werden geprüfte bzw. verarbeitete Dateien, Prozent und aktuelle Quelle angezeigt.
Der Fortschrittsblock erscheint im Tab **Vorschau prüfen** und beim Einsortieren,
nicht bei der Ordnerauswahl. Die Bestandsermittlung wechselt in den Vorschau-Tab.
Vorschau und Protokoll zeigen jeweils höchstens 25 Dateien pro Seite in einem
scrollbaren Bereich. Suche nach Name, Datum oder Pfad und Filter für Hinweise
und Fehler helfen bei großen Beständen; im Protokoll lassen sich außerdem
übersprungene und erfolgreiche Dateien filtern. Vollständige Pfade und
Datumsquellen stehen in aufklappbaren Dateidetails. Die Seitenansicht begrenzt
nur die Anzeige: Einsortiert werden weiterhin alle vorbereiteten Dateien.
Der Kopierfortschritt zählt abgeschlossene Dateien einschließlich Fehlern und
übersprungenen Duplikaten, nicht bereits übertragene Bytes eines großen Videos.
Die Vorschau läuft im Hintergrund und zeigt Such- und Prüffortschritt an; bei
vielen Fotos oder über SMB kann das Lesen und Prüfen länger dauern. Nach einem
Neuladen lässt sich der Fortschritt in der laufenden WebApp weiter verfolgen.
Die Vorschau lässt sich abbrechen; bereits laufende Dateizugriffe müssen dazu
zunächst beendet werden. Für die Vorschau werden Metadaten und Dateieigenschaften
gelesen, aber keine vollständigen Prüfsummen berechnet. Eine Änderung nach der
Vorschau wird anhand von Dateigröße und Änderungszeit erkannt; Änderungen, die
beides unverändert lassen, sind dadurch nicht zuverlässig erkennbar. Beim
Kopieren oder Verschieben werden zur Integritätsprüfung vollständige
Prüfsummen berechnet; das kann bei Netzwerkfreigaben zusätzlichen Verkehr
verursachen.
Bei einem Ein-/Ausgabe- oder Berechtigungsfehler während der Verarbeitung einer `smb://`-Adresse
wird die Mediensortierung angehalten, statt weitere Zugriffe zu versuchen.
Bereits kopierte Dateien und das Protokoll vor einem erneuten Versuch prüfen.
Bei Fotos wird zuerst das EXIF-Aufnahmedatum, danach das EXIF-Digitalisierungsdatum
verwendet. Bei Videos werden unterstützte eingebettete QuickTime-Aufnahmedaten
bevorzugt. WhatsApp-Datumsangaben im Namen wie `VID-20260808-WA0001.mp4`
haben Vorrang vor dem Container-Erstellungsdatum. Das Containerdatum wird
gekennzeichnet, weil es vom Aufnahmezeitpunkt abweichen kann. Fehlt ein
verwendbares Datum, kann ein Datum am Anfang des Ordnernamens wie
`2026-08-08 WhatsApp` verwendet werden; die Vorschau warnt, dass dies das
Sicherungs- statt des Aufnahmedatums sein kann. Zuletzt folgen Dateiänderungs-
und Dateierstellungsdatum. Zukünftige Angaben werden nicht verwendet.
Ersatzdaten bitte prüfen.

Unterstützt werden JPEG, PNG, TIFF, WebP, GIF, BMP, HEIC/HEIF, AVIF,
gängige RAW-Endungen sowie MP4, MOV, M4V, 3GP/3G2, MKV, WebM, AVI, WMV,
MPEG, MTS/M2TS und OGV. Welche Metadaten gelesen werden können, hängt vom
Format und den eingebetteten Tags ab; nicht lesbare Metadaten werden in der
Vorschau mit einem Ersatzdatum und Hinweis gekennzeichnet. Die Vorschau bleibt
nur bis zum Neustart der WebApp erhalten und verändert keine Quelldateien.

Erst nach Bestätigung werden die Medien kopiert oder verschoben. Kopieren ist
vorausgewählt. Beim Verschieben wird die Kopie anhand der Prüfsumme geprüft,
bevor die Quelle entfernt wird. Namenskonflikte werden bei der Ausführung
anhand von SHA-256 geprüft: Identische Inhalte werden nicht erneut abgelegt;
ihre Quellen bleiben auch beim Verschieben erhalten. Unterschiedliche Inhalte
erhalten `_2`, `_3` usw.; auch diese Kandidaten werden auf identische Inhalte
geprüft. Die Vorschau zeigt zunächst den unnummerierten Wunschpfad, das
Protokoll den tatsächlich verwendeten Zielnamen. Nichts wird überschrieben.
Fehler werden pro Datei protokolliert und
unterbrechen die übrigen Dateien nicht. Quelle und Ziel dürfen sich nicht
überschneiden. Bei einem Abbruch oder Fehler können bereits Dateien
geschrieben worden sein; Protokoll und Zielordner vor einem erneuten Lauf
prüfen.

### Mediengalerie

Unter **Medien einsortieren → Mediengalerie** lässt sich das sortierte Archiv
ansehen. Vorgabe ist der konfigurierte Medienzielordner, normalerweise
`$HOME/AnalyseDocs/Archiv/Fotos_und_Videos`. Beim Öffnen wird dieser Ordner
eingelesen; über **Archiv** lässt sich der Ordner ändern oder mit
**Archiv laden** erneut einlesen. Änderungen im Dialog können abgebrochen werden.
Der gewählte Ordner gilt für die laufende Seite. Beim ersten Einlesen werden
Dateinamen und Dateieigenschaften des gesamten Archivs erfasst; besonders bei
Netzwerkfreigaben kann dies dauern. Bereits eingelesene Daten werden beim
erneuten Öffnen wiederverwendet, solange die WebApp läuft. Nach Änderungen am Archiv liest **Galerie aktualisieren** den Bestand erneut ein
und behält die aktiven Filter bei. Alternativ funktioniert **Archiv laden**.

![Mediengalerie mit chronologisch angeordneten Beispielbildern und einem Video](docs/gallery-screenshot.png)

Der Screenshot zeigt synthetische Beispielbilder und ein Beispielvideo.

Die Galerie zeigt 24 Medien pro Seite mit kleinen, nach Bedarf geladenen
Vorschaubildern. Diese werden erst bei Bedarf aus den jeweiligen Originalen
erzeugt, nicht für das gesamte Archiv vorab. Dabei muss das Original für die
Erzeugung möglicherweise über das Netzwerk gelesen werden; der Browser erhält
nur das Vorschaubild. Über die Seitenzahl und **Los** kann direkt zu einer
Seite gewechselt werden. Jahr, Monat, Von-/Bis-Datum und Fotos/Videos lassen sich
kombinieren; die Sortierung ist wahlweise neueste oder älteste zuerst.
**Filter und Sortierung** lässt sich auf- und zuklappen; die aktiven
Einstellungen bleiben auch zugeklappt sichtbar.
Das Datum kommt aus dem Tagesordner `YYYY-MM-DD`, nicht aus dem Änderungsdatum.
Medien ohne Tagesordnerdatum stehen zuletzt und sind bei Datumsfiltern ausgeschlossen.
Ein Klick öffnet die große Ansicht; Pfeiltasten bzw. Vor-/Zurück-Buttons
wechseln auch über Seitengrenzen hinweg. Videos laufen im eingebauten
Browserplayer mit Wiedergabesteuerung und HTTP-Range-Unterstützung.
In der großen Ansicht schaltet **Vollbild** die Medienansicht bildschirmfüllend;
mit **Vollbild beenden** oder Escape geht es zurück.
Auf schmalen Smartphone-Ansichten öffnet sich automatisch nur die Galerie.
In der Medienansicht wechseln Wischgesten nach links oder rechts zwischen
Fotos; Videos behalten ihre gewohnten Bedienelemente. Der direkte Link
`/?ansicht=galerie` öffnet den Galeriemodus auch auf größeren Bildschirmen.
Dokumentenanalyse und Einsortieren neuer Medien bleiben in der normalen
Desktop-Ansicht verfügbar.

Unterstützt der Browser den Video-Codec nicht, erstellt **Kompatible Version
vorbereiten** lokal eine H.264/AAC-MP4-Kopie. Das kann bei großen Videos länger
dauern; Schließen der Ansicht bricht eine laufende Vorbereitung ab. Nicht
browserfähige Bildformate werden ebenfalls nach Möglichkeit für die Ansicht
konvertiert. Welche HEIC-/RAW-Formate funktionieren, hängt von FFmpeg ab;
fehlende Decoder werden angezeigt, das Original bleibt herunterladbar.
Defekte oder nicht lesbare Medien erhalten einen sichtbaren Fehlerhinweis.

In der großen Fotoansicht verschiebt **Foto aussortieren** das Foto mit einem
Klick, ohne weitere Bestätigung, nach `0000-00-00` im gerade geladenen
Medienarchiv. Es wird nichts gelöscht oder überschrieben; vorhandene Namen
erhalten `_2`, `_3` usw. Bei SMB wird die Kopie vor dem Entfernen der Quelle
per SHA-256 geprüft. Dafür benötigt der Quellordner Schreib- und Löschrechte.
Schlägt das Entfernen fehl, bleiben Quelle und geprüfte Kopie erhalten; ein
lokal gespeicherter Sortierindex blendet das Original trotzdem aus. Die
Galerie weist darauf hin. Wenn sich Dateigröße oder Änderungszeit von Quelle
oder Kopie ändern oder die Kopie entfernt wird, erscheint das Original nach
erneutem Laden wieder. Der Index liegt im Datenverzeichnis der Anwendung und
gilt nur für diese Installation.
Danach wird das nächste Medium angezeigt, soweit vorhanden.
Der Aussortierordner ist aus der normalen Galerie ausgeschlossen, auch nach
erneutem Laden. Die Dateien bleiben dort erhalten und können bei Bedarf
manuell zurückverschoben werden. Für Videos wird dieser Button nicht angeboten.

Abgesehen von dieser ausdrücklich ausgelösten Aktion verändert die Galerie
keine Archivdateien. Vorschaubilder und optionale
Wiedergabekopien liegen im lokalen Datenverzeichnis unter `gallery-cache`,
niemals im Archiv. Die Cachegröße hängt von den angesehenen Medien und
insbesondere den vorbereiteten Videos ab. Änderungen am Archiv erfordern
erneutes Laden; offene Galerie-IDs gelten nur bis zum Neuladen bzw. App-Neustart.
Für die Galerie wird kein LLM benötigt und es werden keine Medien an externe
Dienste gesendet.

### Optionaler GPU-Monitor

Im Tab **Analyse** kann unter **GPU-Monitor** ein separates `nvitop`-Terminal
eingeblendet werden. Installiere auf dem Linux-Host `nvitop` und `ttyd` ab
Version 1.7 (unter Fedora beispielsweise `sudo dnf install ttyd`) und starte
in einem Terminal:

```bash
ttyd -i lo -p 7681 -O nvitop --readonly
```

Die WebApp startet oder installiert diesen Dienst nicht selbst. Er muss auf
dem Rechner laufen, dessen NVIDIA-GPU und Ollama überwacht werden sollen,
auch wenn AnalyseDocs in Docker läuft. Die Ansicht verbindet sich beim
Aufklappen mit `http://127.0.0.1:7681/`; nach dem Start von ttyd gegebenenfalls
**Neu verbinden** wählen. Beim Zuklappen wird die Verbindung beendet. Ist
ttyd nicht gestartet, bleibt die normale Dokumentverarbeitung nutzbar.

ttyd ab 1.7 ist ohne `-W` schreibgeschützt; zusätzlich deaktiviert
`nvitop --readonly` verändernde Funktionen. `-i lo` beschränkt den Dienst auf
die lokale Loopback-Schnittstelle, `-O` prüft den WebSocket-Origin. Die
Anzeige kann Prozessnamen und andere Systeminformationen enthalten. Andere
lokale Benutzer und Programme können auf den Dienst zugreifen; localhost ist
keine Anmeldung. Nicht auf einer öffentlichen Netzwerkschnittstelle oder
mit einer Shell als ttyd-Befehl starten. Zum Beenden im Terminal `Strg+C`
drücken.

### Start ohne Docker

Im Projektordner einmalig die lokalen UI-Abhängigkeiten installieren und
erstellen:

```bash
npm ci --prefix Web
npm --prefix Web run build
```

Danach Ollama starten und die WebApp selbst starten:

```bash
dotnet run --project Web/AnalyseDocs.Web.csproj --no-launch-profile
```

Die Oberfläche ist unter <http://127.0.0.1:5185> erreichbar. Sie bindet nur an
Loopback und verwendet keine externen CDNs. Es gibt keine Benutzeranmeldung:
Andere lokale Benutzer oder Programme mit Zugriff auf diese Adresse können
die Anwendung ebenfalls bedienen. Die WebApp deshalb nicht auf einem
gemeinsam genutzten Rechner ohne entsprechende Zugriffskontrolle betreiben.
Zugriff aus dem Heimnetz lässt sich optional freischalten, siehe „Zugriff aus
dem Netzwerk“ im Docker-Abschnitt.

Für vorbelegte Ordner kann die lokale, nicht von Git erfasste Datei
`Web/appsettings.Local.json` erstellt werden:

```json
{
  "Paths": {
    "Input": "/home/meinname/Dokumente/Eingang",
    "Output": "/home/meinname/Dokumente/Archiv"
  }
}
```

Absolute Pfade verwenden; `~` wird nicht erweitert. Unter Linux können für
`Input` und `Output` auch SMB-Adressen verwendet werden (siehe unten). Alternativ können die
Umgebungsvariablen `Paths__Input` und `Paths__Output` gesetzt werden. Sie
haben Vorrang vor der lokalen Datei. Die Felder bleiben in der Oberfläche
änderbar; beim Öffnen eines Plans werden dessen Pfade angezeigt.

Im Reiter **01 Analyse** Eingabe- und Archivordner eingeben oder über die
Ordnersymbole auswählen und vor dem Start die Dokumente zählen. Über
**Eingabeordner hinzufügen** lassen sich mehrere Ordner gemeinsam scannen;
Unterordner und mehrfach gewählte oder überlappende Ordner werden dabei nicht
doppelt verarbeitet. Alle Eingabeordner werden im Plan gespeichert und beim
Fortsetzen und Ausführen wieder berücksichtigt. Die Kommandozeile zur
Planerstellung nimmt weiterhin einen Eingabeordner an; sie kann auch einen
Mehrordner-Plan ausführen.
Der Dialog zeigt vorhandene lokale Ordner und unter Linux auch SMB-Ordner;
noch nicht vorhandene Archivpfade können weiterhin direkt eingegeben werden.
Während der Analyse zeigen Fortschrittsanzeige, aktueller Eingabedateiname
und grobe Zeitschätzung den Stand. Nach einem Abbruch bleibt die zuletzt
versuchte Datei sichtbar, solange die WebApp läuft. Nach jedem erfolgreichen Dokument wird der Plan atomar auf Platte
gespeichert. **Abbrechen** stoppt die aktuelle Verarbeitung; bereits
gespeicherte Einträge bleiben erhalten. Ein abgebrochener oder geladener Plan
kann fortgesetzt werden; fehlgeschlagene Dateien werden dabei erneut versucht.
Bei der Fortsetzung werden bereits im Plan enthaltene Dokumente anhand ihrer
Prüfsumme überprüft; geänderte Dateien werden erneut analysiert und ihr
Planeintrag ersetzt. Im
Reiter **02 Dokumente prüfen** lässt sich der Plan unabhängig vom
Analysefortschritt ansehen und bearbeiten. Die Vorschau wird lokal mit
PDF.js dargestellt; über die Pfeile kann zwischen den Seiten gewechselt werden.
Word-Dokumente werden für Analyse und Vorschau durch LibreOffice mit einem
isolierten temporären Profil in PDF umgewandelt; Makros und automatische
Linkaktualisierung sind darin deaktiviert. Die temporären Dateien werden
anschließend gelöscht. Das archivierte Original bleibt `.doc` bzw. `.docx`.
Die Darstellung kann gegenüber Microsoft Word abweichen; verknüpfte Inhalte
werden nicht aktualisiert. Passwortgeschützte oder beschädigte Dokumente
werden mit einem Fehler gemeldet.
Bei einem Ladefehler oder einer Zeitüberschreitung lässt sich die Vorschau
erneut laden; **Vorschau öffnen** bleibt als Alternative verfügbar.
Bei breitem Fenster stehen Vorschau und Bearbeitung nebeneinander; in
schmaleren Fenstern werden sie untereinander angeordnet.
Nach dem Speichern wird das nächste Dokument der aktuellen gefilterten Liste
ausgewählt; am Listenende bleibt das aktuelle Dokument geöffnet. Mit den
Pfeilen neben **Änderung speichern** in der dauerhaft sichtbaren Leiste am unteren
Rand kann zwischen den sichtbaren Dokumenten gewechselt werden. Ungespeicherte Änderungen müssen beim manuellen Wechsel
bestätigt werden.
Jedes Dokument kann ausdrücklich als geprüft markiert werden; der Status wird
mit **Änderung speichern** im Plan gespeichert und lässt sich wieder auf offen
setzen. Die Filter **Offen** und **Fertig** zeigen diesen Prüfstatus; ältere
Pläne beginnen mit offenen Dokumenten. Der Filter **Hinweise** zeigt unabhängig
davon Hinweise wie Ersatzdaten oder ungeklärte Steuerhinweise; ein geprüftes
Dokument kann weiterhin einen Hinweis tragen. Werden fehlende
Daten nachträglich ergänzt oder Quelldateien erneut analysiert, sind betroffene
Dokumente wieder offen. Der Prüfstatus verhindert die Ausführung nicht.
Existiert ein unverändertes Archiv- oder Steuerziel bereits, können Änderungen
am Planeintrag trotzdem gespeichert werden. Das Dokument wird bei der Ausführung
übersprungen, solange das Ziel besteht; vorhandene Dateien werden nicht überschrieben.
Ein neu gewähltes, bereits vorhandenes Ziel wird beim Speichern weiterhin abgelehnt.

Über **Kategorien** in der Kopfleiste oder das Plus neben der Kategorie können
Kategorien angelegt, umbenannt und entfernt werden. Die vollständige Liste
steht lokal in `categories.json` im Datenverzeichnis (standardmäßig
`~/.local/share/AnalyseDocs`, konfigurierbar über `ANALYSEDOCS_DATA_DIR`);
CLI und Weboberfläche verwenden dieselbe Liste. `Sonstiges` bleibt als
Rückfall erhalten. Änderungen an der Liste ändern bestehende Pläne, archivierte
Dateien und Regeln nicht. Regeln mit einer entfernten Zielkategorie werden bei
neuen Analysen nicht angewendet. Alte Plankategorien bleiben weiterhin gültig.
Während einer Analyse wird ein fester Stand der Kategorien verwendet.
Die Auswahl kann zwischen Themenbereich und Kategorie oder einer direkt
sichtbaren, nach Themenbereichen gruppierten Gesamtliste umgeschaltet werden.
Standardmäßig wird die Gesamtliste **Alle Kategorien** angezeigt.
Die Kategorien sind alphabetisch sortiert; eigene Kategorien erscheinen unter
„Weitere Kategorien“. Die
Standardliste enthält unter anderem Rente, Vorsorge, Bildung, Wohnen und
Mobilität. Bestehende eigene Listen erhalten die neuen Standardkategorien
einmalig zusätzlich; anschließend können sie wieder entfernt werden.

Findet die KI keine passende Kategorie, kann sie eine neue vorschlagen. Der
Vorschlag wird im Plan angezeigt und erst durch **Übernehmen** in die
Kategorienliste aufgenommen und ausgewählt. Anschließend muss die Änderung
am Dokument gespeichert werden. Die CLI zeigt solche Vorschläge ebenfalls an,
legt sie aber nicht automatisch an.

Bei der Analyse gibt die KI zusätzlich einen Hinweis, ob ein Dokument für eine
deutsche Steuererklärung möglicherweise relevant ist. Im Filter
**Steuererklärung** lassen sich solche Hinweise prüfen und bestätigen oder
ablehnen; auch andere Dokumente können manuell ausgewählt werden. Das
vorgeschlagene Steuerjahr stammt aus dem Dokumentdatum und kann abweichen,
insbesondere bei Ersatzdaten oder abweichenden Steuerjahren. Es muss vor
dem Speichern geprüft und kann geändert werden. Die Einschätzung ist keine
Steuerberatung.

Nur nach ausdrücklicher Bestätigung wird beim Ausführen zusätzlich zur
normalen Archivierung eine Kopie unter `Steuererklärung/Jahr/` mit demselben
Dateinamen erstellt. Auch beim Verschieben entsteht dort eine Kopie, bevor
das Original an sein reguläres Ziel verschoben wird. Unbestätigte oder
abgelehnte Hinweise erzeugen keine Steuerkopie. Vorhandene Steuerziele werden
nicht überschrieben; in der WebApp wird das betroffene Dokument übersprungen.
Doppelte Ziele innerhalb des Plans verhindern weiterhin die gesamte Ausführung.
Alte Pläne erhalten keine nachträgliche KI-Einschätzung,
Dokumente darin können aber manuell bestätigt werden.

### Samba-Freigaben

Bei lokalem Start unter Linux kann eine Adresse wie
`smb://server/freigabe/` direkt als **Eingabe- oder Archivordner** eingegeben
werden. Über das Ordnersymbol lässt sich die Adresse öffnen und ein
Unterordner auswählen. Die WebApp verwendet die GVFS-Verbindung der
Desktop-Sitzung; benötigt werden `gio`, das GVFS-SMB-Backend und der
GVFS-FUSE-Zugang. Starte die App als derselbe Benutzer in derselben
Desktop-Sitzung wie den Dateimanager.

Ist die Freigabe bereits im Dateimanager geöffnet, wird diese Verbindung
verwendet. Andernfalls versucht die App eine Verbindung über `gio`, etwa mit
bereits im Desktop-Schlüsselbund gespeicherten Zugangsdaten. Falls eine
Anmeldung erforderlich ist oder das Netzwerk nicht verfügbar ist, die
Freigabe im Dateimanager öffnen und erneut versuchen. Die App fragt keine
Passwörter ab; Zugangsdaten dürfen nicht in der SMB-Adresse stehen. Pläne
speichern die SMB-Adressen und funktionieren nach erneuter Verbindung weiter.
Damit die Adresse auch beim Start einer neuen Analyse vorausgefüllt ist, kann
sie einmal als `Paths:Input` in `Web/appsettings.Local.json` oder über die
Umgebungsvariable `Paths__Input` hinterlegt werden. Wähle möglichst den
Scan-Unterordner: Alle dessen Unterordner werden rekursiv durchsucht.
Zum Lesen der Quelle genügen Leserechte. Das Archivziel benötigt Schreibrechte;
Verschieben benötigt zusätzlich Schreibrechte auf der Quellfreigabe.
Beim Verschieben über SMB wird die Kopie vor dem Entfernen der Quelle anhand
der Prüfsumme geprüft.

### SMB mit Docker

Unter Linux kann der Container optional die GVFS-Sitzung des angemeldeten
Desktop-Benutzers verwenden. Docker Engine muss auf demselben Host laufen;
`ANALYSEDOCS_UID` und `ANALYSEDOCS_GID` müssen zu diesem Benutzer gehören.
Die Freigabe zunächst im Dateimanager öffnen. Die Sitzung samt GVFS-FUSE
muss laufen und während der Nutzung verfügbar bleiben.

Wird in `.env` beispielsweise `OUTPUT_DIR=smb://server/freigabe/archiv`
gesetzt, zusätzlich folgende Zeile eintragen:

```dotenv
OUTPUT_MOUNT_DIR=${DATA_DIR}
```

Entsprechend für ein SMB-`INPUT_DIR` auch `INPUT_MOUNT_DIR=${DATA_DIR}`
setzen. Der jeweilige Mount muss ein **existierender absoluter Host-Pfad**
sein; `DATA_DIR` ist dafür ausreichend. Die SMB-Adresse bleibt die
Anwendungsvorgabe und wird nicht als Docker-Bind-Mount verwendet. Lokale
Eingabe- und Ausgabepfade benötigen diese Einstellungen nicht. Für lokale
Pfade, die zusätzlich im Plan verwendet werden, weiterhin passende
Bind-Mounts vorsehen.

Damit `./start.sh` die optionale SMB-Ergänzung verwendet, in `.env` setzen:

```dotenv
COMPOSE_FILE=compose.yaml:compose.smb.yaml
```

Wird auch die unten beschriebene SELinux-Ergänzung benötigt, stattdessen:

```dotenv
COMPOSE_FILE=compose.yaml:compose.smb.yaml:compose.selinux.yaml
```

Danach kann wie gewohnt `./start.sh` beziehungsweise `./start.sh -d`
verwendet werden. Auch `docker compose logs -f` und `docker compose down`
verwenden dann diese Auswahl. Alternativ sind die Compose-Dateien weiterhin
explizit angebbar:

```bash
docker compose -f compose.yaml -f compose.smb.yaml up --build -d
docker compose -f compose.yaml -f compose.smb.yaml logs -f
```

Bei SELinux kann zusätzlich `-f compose.selinux.yaml` nötig sein; diese
Ergänzung deaktiviert die SELinux-Isolation des Containers. Zum Beenden
dieselben `-f`-Optionen mit `down` verwenden. Soll eine SMB-Adresse erst in
der Oberfläche ausgewählt werden, ist ebenfalls `compose.smb.yaml` nötig,
auch wenn die Vorgaben in `.env` lokal sind.

**Sicherheit:** Die SMB-Ergänzung bindet `/run/user/<UID>` schreibbar ein,
einschließlich der Desktop-D-Bus-Sitzung und anderer Sitzungssockets. Der
Container erhält damit weitreichenden Zugriff auf die laufende Benutzersitzung
und ihre Freigaben; nur auf einem vertrauenswürdigen Einzelbenutzer-System
verwenden. Der Container speichert keine SMB-Zugangsdaten; diese werden von
der Desktop-Sitzung verwaltet. Der Zugriff endet mit der Desktop-Sitzung.
Rootless Docker, User-Namespace-Remapping oder andere Desktop-Konfigurationen
können zusätzliche Einschränkungen verursachen. Die Ergänzung reicht den
Mount mit `propagation: rslave` durch, damit ein nach dem Containerstart neu
gestartetes GVFS (etwa nach `gio mount` in einer frischen Sitzung) ohne
Neustart des Containers sichtbar wird; dafür muss `/run/user/<UID>` auf dem
Host als `shared` eingehängt sein (Standard bei systemd).

#### Server ohne Desktop-Sitzung

GVFS benötigt keine grafische Oberfläche, nur die systemd-Benutzersitzung
(`gvfs-smb`, `gvfs-fuse`, D-Bus-Sitzungsbus) und `loginctl enable-linger`,
damit die Sitzung ohne Anmeldung weiterläuft. Ohne Schlüsselbund kann `gio
mount` die Zugangsdaten per Standardeingabe erhalten; gefragt wird in der
Reihenfolge Benutzer, Domäne, Passwort:

```bash
printf '%s\n%s\n%s\n' "$user" "$domain" "$password" | gio mount smb://server/freigabe
```

Die Zugangsdaten gehören in eine nur für den Benutzer lesbare Datei
außerhalb des Repos und des eingebundenen Arbeitsbereichs, nicht in `.env`
oder in die SMB-Adresse. Ein User-systemd-Dienst kann so beim Booten zuerst
die Freigaben verbinden und anschließend `docker compose up -d` starten; der
Container muss nach dem GVFS-Start laufen oder die `rslave`-Propagation
verwenden. Bricht die Verbindung ab, den Mount-Dienst neu starten; die App
selbst fragt keine Passwörter ab.

Rechnerspezifische Compose-Ergänzungen können über `COMPOSE_FILE` auch mit
absolutem Pfad außerhalb des Repos liegen, etwa
`COMPOSE_FILE=compose.yaml:compose.smb.yaml:/home/<user>/.config/analysedocs/compose.local.yaml`.

Alternativ lässt sich eine auf dem Host über CIFS eingehängte Freigabe als
normaler lokaler Pfad einbinden. Für weitere lokale Eingabeordner kann eine
eigene Compose-Ergänzung verwendet werden, beispielsweise:

```yaml
services:
  analysedocs:
    volumes:
      - type: bind
        source: /mnt/analysedocs-smb
        target: /mnt/analysedocs-smb
        read_only: true
        bind:
          create_host_path: false
```

Die Ergänzung beim Compose-Aufruf mit `-f` zusätzlich zu den bisher
verwendeten Compose-Dateien angeben und den Container neu erstellen. Die
Freigabe muss verfügbar und für den Containerbenutzer lesbar sein; eine
schreibgeschützte Einbindung erlaubt kein Verschieben. Ein späterer Ausfall
der Netzwerkverbindung wird als Dateifehler angezeigt.

Wenn kein Dokumentdatum erkannt wird, verwendet die Analyse ersatzweise zuerst
das Änderungsdatum der Datei. Ist es nicht verfügbar oder liegt es in der
Zukunft, wird ein Datum am Anfang des ursprünglichen Dateinamens (`YYYYMMDD`
oder `YYYY-MM-DD`) geprüft; zuletzt das Dateisystem-Erstellungsdatum.
Zukünftige oder nicht verfügbare Ersatzdaten werden nicht verwendet. Diese
Daten können beispielsweise den Scan oder
eine spätere Kopie betreffen und bleiben deshalb als **Ersatzdatum** zur
Prüfung markiert. Dateisysteme und Betriebssysteme stellen das tatsächliche
Erstellungsdatum nicht immer zuverlässig bereit. Für bereits gespeicherte Pläne
kann **Fehlende Daten ergänzen** diese Prüfung ohne erneute KI-Analyse
nachholen; geändert wird nur der Plan, nicht die Quelldatei.
Zukünftige Dokumentdaten werden zur Prüfung markiert, da sie beispielsweise
bei Terminen tatsächlich vorkommen können. Zukünftige Geburts- und Kaufdaten
werden verworfen. Auch OCR kann Datumsangaben falsch erkennen; ein Treffer im
OCR-Text ist daher keine Garantie für ihre Richtigkeit.

Bei neuen Analysen werden Dateien mit **demselben Dateinamen und derselben
SHA-256-Prüfsumme** übersprungen, wenn sie bereits erfolgreich in einem
gespeicherten Plan analysiert wurden. Der Ordner ist dabei nicht maßgeblich.
Geänderter Inhalt oder ein anderer Dateiname führt zu einer neuen Analyse.
Die Fortschrittsanzeige zählt auch übersprungene Dateien; deren Liste verweist
auf den jeweiligen ursprünglichen Plan und wird im neuen Plan gespeichert.
Über **Analyseprotokoll** in Analyse oder Dokumentprüfung sind alle Vorschläge,
übersprungenen, fehlgeschlagenen, durch ein Limit ausgelassenen und noch offenen Dateien mit ihren Pfaden
einsehbar. Bei neuen Web-Plänen werden auch die Dateiliste und Einzelfehler
gespeichert, sodass sie nach erneutem Laden sichtbar bleiben. Bei älteren
Plänen sind nur die damals gespeicherten Ergebnisse bekannt.
Übersprungene Dateien stehen **nicht** im neuen Ausführungsplan und werden
deshalb nicht erneut kopiert oder verschoben. Für die spätere Archivierung
muss der ursprüngliche Plan erhalten bleiben und geprüft werden.

Automatisch gespeicherte Web-Pläne werden auch rückwirkend berücksichtigt.
Andere Pläne werden ab ihrer Erstellung mit dieser Version beziehungsweise
beim Öffnen in der WebApp registriert. Die lokalen Planverweise liegen unter
`~/.local/share/AnalyseDocs/plan-references/` beziehungsweise im mit
`ANALYSEDOCS_DATA_DIR` konfigurierten Datenordner. Fehlt ein ursprünglicher
Plan, wird er nicht zum Überspringen verwendet. Über **Erweiterte
Einstellungen** kann eine vollständige Neuanalyse ausdrücklich aktiviert
werden; in der Kommandozeile entspricht dies `--reanalyze`. Die Option gilt
für neue Analysen; beim Fortsetzen bleiben unveränderte Einträge des aktuellen
Plans erhalten.

Der Plan wird standardmäßig unter `~/.local/share/AnalyseDocs/plans/` gespeichert
und kann im Tab **Analyse** unter **Plan öffnen** wieder geladen werden. Alternativ
lässt sich vor dem Start ein eigener, noch nicht existierender Planpfad angeben.
Ein Klick auf einen automatisch gespeicherten Plan übernimmt seinen Pfad;
ein Doppelklick lädt ihn direkt. Der aktuell geladene Plan wird unabhängig
vom Eingabefeld angezeigt und in der Liste markiert. Dort können diese Pläne nach
Bestätigung gelöscht werden. Dabei werden nur der Plan und sein Planverweis
entfernt, niemals die PDF- oder Archivdateien. Ein Dokument gilt weiterhin als
bereits analysiert, wenn es auch in einem anderen vorhandenen Plan steht.
Selbst gewählte Planpfade können über den Dateimanager gelöscht werden.
Im Plan
können Kategorie und Dateiname angepasst werden; bei Bedarf lassen sich
Änderungen ausdrücklich als lokale Regel merken. Eine Regel greift nur bei
identischem KI-Titel und gleicher Ausgangskategorie und übernimmt Kategorie und
Titel, nicht das Datum. Sie ist keine Modell-Nachtrainierung und kann über
**Regeln** angesehen und entfernt werden. Die Regeln liegen in
`~/.local/share/AnalyseDocs/rules.json`; Pläne und Regeln können vertrauliche
Informationen enthalten. Unter Unix werden neu geschriebene Dateien auf den
aktuellen Benutzer beschränkt. `ANALYSEDOCS_DATA_DIR` ändert den Speicherort.

Im Reiter **03 Finalisieren** zeigt die WebApp Ziel, Umfang, Prüfstatus und
Steuerkopien sowie den Fortschritt der Archivierung. Der Archivordner kann
nach der Analyse geändert werden; das bestätigte Ziel wird bei der Ausführung
im Plan gespeichert und verwendet. Dabei findet keine erneute Analyse statt.
Nach Prüfung führt **Plan ausführen** den gespeicherten Plan aus. Kopieren ist
die Voreinstellung; Verschieben muss ausdrücklich gewählt und bestätigt
werden. Auch bei teilweisen Plänen werden nur die darin enthaltenen Dokumente
ausgeführt. In der WebApp werden vorhandene Ziel- oder Steuerdateien
übersprungen, ohne sie zu überschreiben; auch einzelne Dateifehler werden im
Ausführungsprotokoll aufgeführt und die übrigen Dokumente weiter bearbeitet.
Bei Fehlern während der Verarbeitung können bereits Teilkopien entstanden sein;
Quelle und Ziele vor einem erneuten Lauf prüfen. Ein teilweise ausgeführter
Plan kann erneut ausgeführt werden. Das Protokoll bleibt während der laufenden
WebApp verfügbar und wird beim nächsten Lauf ersetzt. Die CLI bricht bei
Zielkonflikten weiterhin vor der Verarbeitung ab. Der Vorgang ist nicht
transaktional.

## Vorschau

```bash
dotnet run -- --input /pfad/zum/eingang --output /pfad/zum/archiv \
  --plan /pfad/zum/plan.json --limit 3
```

PDFs und Word-Dateien (`.doc`, `.docx`) im Eingabeordner und seinen
Unterordnern werden verarbeitet; temporäre Word-Sperrdateien (`~$…`) und der
Archivordner werden dabei ausgeschlossen. Der relative Eingabeordner wird der
lokalen KI als unverbindlicher Hinweis auf eine vorhandene Einordnung
mitgegeben. Er wird nicht automatisch als Zielordner übernommen: Das Ziel ist
weiterhin `Archiv/Kategorie/Dateiname`. Der Plan zeigt den ursprünglichen
Quellpfad und die vorgeschlagene Kategorie zur Kontrolle. Schlägt die KI
„Sonstiges“ vor, wird ersatzweise eine passende bestehende Kategorie aus dem
Eingabepfad übernommen. Bei mehreren passenden Ordnern gilt der dem Dokument
nächstgelegene. Andere Ordnernamen werden nicht automatisch einer Kategorie
zugeordnet, und eine spezifische KI-Kategorie wird nicht überschrieben.
`--limit` begrenzt die Anzahl für
einen ersten Test und kann für alle Dateien weggelassen werden. Mit `--model`
ist ein anderes lokal installiertes Vision-Modell wählbar. Standardmäßig werden
die ersten drei Seiten eines Dokuments analysiert; `--max-pages 5` ändert
dieses Limit. Nicht analysierte Seiten werden im Plan und in der Ausgabe
angezeigt. Bei Fehlern wird die betroffene Datei ausgelassen und das Programm
meldet einen Fehler-Exitcode; erfolgreiche Ergebnisse stehen trotzdem im Plan.

Das Tool verwendet bei Rechnungen bevorzugt das Rechnungsdatum, andernfalls
das Bestelldatum, dann das Lieferdatum und zuletzt das Versanddatum; bei Quittungen soll es das
Kaufdatum verwenden. Ohne erkennbares Datum beginnt der Dateiname mit
`Ohne-Datum`; das Scan- oder Dateidatum wird nicht als Ersatz verwendet.
Ein vorgeschlagenes Datum, das im verfügbaren OCR- oder PDF-Text nicht
vorkommt, wird verworfen. Das beweist aber nicht, dass ein gefundenes Datum
auch die richtige Bedeutung hat; OCR kann ebenfalls Fehler machen. Ohne
verfügbaren Text ist diese Plausibilitätsprüfung nicht möglich.
Numerische Datumsangaben mit zweistelliger Jahreszahl werden als Tag/Monat/Jahr
gelesen: `00` bis `49` bedeuten 2000 bis 2049, `50` bis `99` bedeuten 1950
bis 1999. Diese Jahrhundertannahme und das Datum bitte besonders bei älteren
Dokumenten prüfen. Ungültige Modell-Datumsangaben werden mit einer Warnung
verworfen, statt das Dokument auszulassen.
Bei Rechnungen sowie bei Dokumenten anderer Kategorien mit „Rechnung“
im Titel werden diese Daten nur übernommen, wenn sie im Text ausdrücklich
entsprechend bezeichnet und eindeutig lesbar sind. Ist ein höher priorisiertes
Datum mehrdeutig oder unlesbar, bleibt das Datum offen. Die Begründung im Plan
nennt die verwendete Datumsart. Anders beschriftete oder schlecht erkannte
Datumsangaben können fehlen; Fälligkeitsdaten werden nicht als
Ersatz verwendet.
Wenn die OCR auf jeder Seite genügend Text erkennt, analysiert das Modell
den Text statt der Bilder; andernfalls werden auch die Seitenbilder verwendet.
Für die Modellanalyse werden weit auseinanderliegende OCR-Wörter getrennt und
schwach erkannte Wörter als `[unsicher]` markiert. Der ursprüngliche OCR-Text
bleibt für die Datumsprüfung erhalten. Auch so sind fehlerhafte Titel möglich.
Bei unvollständigen oder ungültigen Modellantworten wird die Anfrage bis zu
zweimal wiederholt. Schlägt auch der letzte Versuch fehl, wird die Datei mit
einer Fehlermeldung ausgelassen und kann später erneut analysiert werden.
Die Modellanfrage beginnt mit einem Kontextfenster von 8192 Token. Meldet
Ollama ein Längenlimit oder bleibt zu wenig Platz für die Antwort, wird das
Fenster bei der Wiederholung bis auf 32768 Token vergrößert. Größere Fenster
benötigen mehr Arbeitsspeicher; reicht auch das nicht, kann die Zahl der
analysierten Seiten verringert werden.
Kategorien sind Rechnungen, Quittungen, Kinder, Bank, Versicherungen, Gesundheit,
Behörden, Verträge, Arbeit und Gehalt, Finanzen und Steuern, Post und
Zugangsdaten sowie Sonstiges. Das Modell soll unklare Fälle unter Sonstiges
einordnen. Gleichnamige Vorschläge erhalten eine Nummer.

**KI-Ergebnisse sind nicht zuverlässig.** Daten, Namen, Kategorie und
Begründung im Plan kontrollieren, insbesondere bei mehrseitigen Dokumenten.
Vor der Ausführung können `Category` und `FileName` im JSON geändert werden;
die Kategorie muss einem der obigen Namen entsprechen. Der Plan wird nicht
überschrieben und enthält absolute Pfade und Prüfsummen.

## Ausführen

```bash
dotnet run -- --apply /pfad/zum/plan.json
```

Erst nach Prüfung aller Quelldateien und Zielnamen werden die Dateien kopiert.
Vorhandene Dateien werden nicht überschrieben; veränderte Quelldateien und
symbolische Links im relevanten Pfad werden abgelehnt. Bei einem Fehler
während des Kopierens können bereits einzelne Dateien kopiert worden sein.
Ein erneuter Lauf erkennt diese Dateien als Konflikte; deshalb erst das
Ergebnis überprüfen und gegebenenfalls einen neuen Plan erstellen.

Wer die Originale stattdessen **verschieben** möchte, kann ausdrücklich
`--move` ergänzen. Auch dabei ist der Vorgang nicht transaktional; bei einem
Fehler können bereits Dateien verschoben sein. Vorher eine Sicherung anlegen.

## Tests

```bash
dotnet run --project tests/AnalyseDocs.Tests.csproj
dotnet run --project tests/WebTests/AnalyseDocs.Web.Tests.csproj
```
