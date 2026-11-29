# Newton-Kollimation am Stern

[English](README.md) · **Deutsch**

Kollimiert ein Newton-Teleskop – **Haupt- und Fangspiegel** – anhand defokussierter Sterne im Live-Bild der Astrokamera und sagt, welche Schraube wie viele Grad gedreht werden muss. Es ist ein Plugin für [N.I.N.A.](https://nighttime-imaging.eu/), bedienbar auch vom Tablet über [Touch 'N' Stars](https://github.com/Touch-N-Stars/Touch-N-Stars).

<p align="center">
  <img src="docs/images/nina-panel-adjust-de.png" width="640" alt="Das Panel Newton-Kollimation in N.I.N.A.: Ein gelbes Band sagt, dass die Schrauben gedreht werden sollen, darunter das Sternfeld und für Haupt- und Fangspiegel die Kippung mit Grad und Drehrichtung für jede Schraube">
</p>

> **Stand: Testversion.** Physik, Messverfahren und Genauigkeit sind per Simulation untersucht. Das N.I.N.A.-Plugin lief in N.I.N.A. 3.2 unter Windows mit Simulatoren (Kamera, ASCOM-Fokussierer und -Montierung) und im Linux-Fork PINS, aber **noch nicht an einem echten Teleskop**. Genau dafür suchen wir Tester.

## Schnellstart: Plugin in N.I.N.A. installieren

Du brauchst N.I.N.A. 3.2 unter Windows. Programmieren musst du nichts. Die Menünamen stehen hier so, wie sie in der deutschen Oberfläche von N.I.N.A. heißen, die englischen in Klammern.

### Weg 1: über N.I.N.A., mit automatischen Updates (empfohlen)

1. In N.I.N.A. **Optionen → Allgemein** (Options → General) öffnen. Unten rechts bei **Plugin Repositories** auf **+** klicken.
2. Diese Adresse eintragen und mit **OK** bestätigen:

   ```text
   https://neutralenull.github.io/Newton-Star-Collimation-Aid/nina
   ```

   <img src="docs/images/nina-add-repository-de.png" width="640" alt="N.I.N.A.-Optionen, Allgemein: der Dialog zum Eintragen einer Plugin-Quelle mit der eingetragenen Adresse, darunter die Liste der Plugin-Quellen mit dem +-Knopf">

3. **Plugins → Verfügbar** (Available) öffnen, in der Liste **Newton-Kollimation** auswählen und oben rechts **Installieren** (Install) klicken.

   <img src="docs/images/nina-plugin-available.png" width="640" alt="N.I.N.A. Plugins, Verfügbar (hier in der englischen Oberfläche): Newton-Kollimation in der Liste ausgewählt, mit Version 0.1.0, der Download-Adresse des Releases und dem Install-Knopf">

4. N.I.N.A. neu starten.

Neue Testversionen erscheinen danach von selbst unter **Plugins → Verfügbar** ganz oben, mit einem **Update**-Knopf. Danach N.I.N.A. wieder neu starten.

### Weg 2: von Hand

1. Unter [Releases](https://github.com/NeutraleNull/Newton-Star-Collimation-Aid/releases) bei der neuesten Version die Datei `NewtonKollimation-….zip` herunterladen.
2. N.I.N.A. beenden.
3. Im Explorer in die Adresszeile `%LOCALAPPDATA%\NINA\Plugins\3.0.0` eingeben, dort den Ordner `Newton-Kollimation` anlegen und den Inhalt des ZIPs (4 Dateien) hineinkopieren.
4. N.I.N.A. starten. Für ein Update die neuen Dateien genauso darüberkopieren.

### Erste Messung

1. **Plugins → Installiert → Newton-Kollimation:** Brennweite, Öffnungsverhältnis und Pixelgröße prüfen, dazu Komakorrektor ja/nein und die Lage der Justierschrauben.

   <img src="docs/images/nina-options-de.png" width="640" alt="Optionsseite des Plugins unter Plugins, Installiert: Brennweite, Öffnungsverhältnis und Pixelgröße mit Quelle, Fangspiegel- und Tubusmaße, Komakorrektor, Lage und Steigung der Schrauben">

2. Tab **Aufnahmen** (Imaging): In der Symbolleiste oben blendet das **Ring-Symbol links neben „Info“** das Panel „Newton-Kollimation“ ein.
3. Ein sternreiches Feld anfahren, scharfstellen, **Start** drücken. Führt die Montierung nicht nach, fragt das Plugin, ob es die Nachführung einschalten soll.
4. Dem **Band** oben im Panel folgen:

   <img src="docs/images/nina-banner-states-de.png" width="640" alt="Die drei Farben des Bandes: grau „Nicht anfassen: Der Fokussierer misst beide Fokusseiten.“, amber „Schrauben nach der Liste drehen, dann loslassen.“, grün „Fertig: Haupt- und Fangspiegel sind in Toleranz.“">

   - **amber:** du bist dran, zum Beispiel Schrauben drehen oder ohne Fokussierer durch den Fokus auf die andere Seite drehen,
   - **grau:** nicht anfassen, es wird gemessen,
   - **grün:** fertig, beide Spiegel sind in Toleranz.

   Unter den Kipptellern steht für jede Schraube, in welche Richtung und wie weit sie gedreht werden soll.

Das Panel folgt der Sprache von N.I.N.A. (Deutsch oder Englisch). Was wir als Rückmeldung brauchen und wie du sie schickst, steht in **[nina/TESTEN.md](nina/TESTEN.md)**. Fehler und Ideen gern als [Issue](https://github.com/NeutraleNull/Newton-Star-Collimation-Aid/issues).

## Was gemessen wird

Aus vielen Donuts im ganzen Bildfeld (intra- und/oder extrafokal):

| Größe | Bedeutung | Stellschraube |
|---|---|---|
| **C** – komafreier Punkt | Lage der Hauptspiegelachse auf dem Sensor (mit Komakorrektor: konstante Koma im Feld) | Hauptspiegel A/B/C |
| **T** – Bildfeld-Tilt | Kippung der Bildebene gegen den Sensor (Donut-Größe ändert sich übers Feld) | Fangspiegel 1/2/3 (oder Kamera) |
| Restkoma, Wölbung | Kamera nicht im Arbeitsabstand des Komakorrektors | Abstandsringe |

Bei 8″ f/3,75 und 2″ Seeing liegen die Messfehler nach rund einer Minute bei ca. 0,02 mm (C) und 0,1 mrad (T) – deutlich unter den Abbildungstoleranzen (0,18 mm / 0,64 mrad).

- **Zwei Phasen:**
  - Erst fährt der Fokussierer automatisch intra- und extrafokal und vermisst beide Seiten.
  - Dann bleibt er beim Justieren auf einer Seite stehen. Die einseitige Messung nutzt die in Phase 1 kalibrierte Schattenreferenz.
- **Wackelschutz:**
  - Bilder, in denen das Teleskop wackelt (verschmierte Donuts, springendes Feld), werden verworfen. Gemessen wird erst wieder, wenn alles ruhig ist.
  - Ist das Feld danach versprungen, wurde ein Spiegel bewegt, und die Messung startet von selbst neu.
- **Mess-Assistent:** empfiehlt Fokusposition (weiter rein/raus, andere Fokusseite) und Belichtung, auf Deutsch und Englisch.

Methode, Physik und alle Simulationsergebnisse: **[docs/methode.md](docs/methode.md)**.

## Ausprobieren

- **Web-Demo** (Simulator + echte Auswertung im Browser): **https://neutralenull.github.io/Newton-Star-Collimation-Aid/** (Quelle: `demo/`). Sie simuliert einen dejustierten Newton und zeigt, was das Plugin messen und raten würde. Lokal im Repo-Hauptordner starten:

  ```bash
  python3 -m http.server 8000
  ```

  und `http://localhost:8000/demo/` öffnen.

  <img src="docs/images/demo-de.png" width="800" alt="Web-Demo: simuliertes Sternfeld mit komafreiem Punkt und Tilt-Pfeil, gemessener Achsversatz C und Bildfeld-Tilt T, Mess-Assistent und Ablauf">

  <img src="docs/images/demo-mirrors-de.png" width="800" alt="Web-Demo: Haupt- und Fangspiegel von hinten bzw. vorn gesehen, mit Pfeilen an den Schrauben und den Grad, um die jede gedreht werden soll">
- **N.I.N.A.-Plugin:** siehe [Schnellstart](#schnellstart-plugin-in-nina-installieren). Bedienung und Einstellungen im Detail: **[nina/README.de.md](nina/README.de.md)**.
- **Touch 'N' Stars:** Plugin-Seite zum Einbau in Touch 'N' Stars: **[nina/touch-n-stars/README.de.md](nina/touch-n-stars/README.de.md)**.

## Aufbau des Repos

| Ordner | Inhalt |
|---|---|
| `core/` | Referenzimplementierung in JavaScript (ES-Module, keine Abhängigkeiten, Node und Browser). **Messung:** Donut-Analyse, Feldmodelle, Solver, Messsitzung (`session.js`), Ablauf (`workflow.js`), Wackelschutz, Mess-Assistent. **Simulator:** Raytracer eines dejustierten Newtons inkl. Komakorrektor, physikalisches Seeing, Bilderzeugung |
| `demo/` | Web-Demo für GitHub Pages: Simulator + echte Messung im Browser (nutzt `core/`) |
| `experiments/` | Simulationsstudien hinter den Zahlen in `docs/methode.md`, Export der Testbilder für die C#-Tests |
| `nina/` | N.I.N.A.-Plugin (C#): Messkern (Port von `core/`), Plugin, Tests, Touch-'N'-Stars-Seite |
| `docs/` | Methode, Simulator und Ergebnisse, Screenshots |
| `.github/` | CI, automatische Releases, Pages-Deployment |

## Entwicklung

Voraussetzungen: Node 22, .NET 10 SDK (baut auch unter Linux). Testbilder erzeugen, gegen die der C#-Kern die JavaScript-Referenz nachrechnen muss:

```bash
node experiments/09_export_fixtures.mjs
```

Bauen und testen:

```bash
cd nina && dotnet build -c Release && dotnet test -c Release
```

Experimente schreiben nach `results/` (nicht versioniert), zum Beispiel:

```bash
node experiments/gallery.mjs
```

```bash
node experiments/two_phase.mjs trials=4
```

Welches Skript welche Tabelle erzeugt, steht am Ende von [docs/methode.md](docs/methode.md).

## Automatisierung (GitHub Actions)

| Workflow | Auslöser | Ergebnis |
|---|---|---|
| `ci.yml` | jeder Push / Pull Request | JS-Checks, Testbilder, Build, Tests; Plugin als Build-Artefakt zum Ausprobieren |
| `release.yml` | Tag `vX.Y.Z` pushen **oder** im Actions-Tab „Release“ mit Version starten | Build mit Versionsnummer, Tests, GitHub-Release mit Plugin-ZIP und `manifest.json`; Versionen 0.x als Pre-Release. Startet danach `pages.yml` |
| `pages.yml` | Änderungen an `demo/` oder `core/` auf `main`, jedes Release | Web-Demo und die N.I.N.A.-Plugin-Quelle `nina/plugins/manifests` (Manifest des neuesten Releases) auf GitHub Pages (einmalig: Settings → Pages → Source „GitHub Actions“) |

Release anstoßen:

```bash
git tag v0.1.0 && git push origin v0.1.0
```

## Offene Punkte

- Erprobung am echten Teleskop und Validierung mit echten intra-/extrafokalen FITS-Serien.
- Eintrag im offiziellen N.I.N.A.-Plugin-Verzeichnis ([isbeorn/nina.plugin.manifests](https://github.com/isbeorn/nina.plugin.manifests)), sobald die Testphase gut aussieht. Das `manifest.json` jedes Releases hat bereits das passende Format.

## Lizenz

[GNU General Public License v3.0](LICENSE).
