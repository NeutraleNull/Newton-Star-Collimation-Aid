# N.I.N.A.-Plugin „Newton-Kollimation“

[English](README.md) · **Deutsch**

Kollimiert einen Newton (Haupt- und Fangspiegel) anhand defokussierter Sterne im Live-Bild der Astrokamera und zeigt die nötigen Schraubendrehungen in Grad – live, während du drehst. Für **N.I.N.A. 3.2** (stabil, .NET 8).

> **Stand: Testversion.** Der Messkern ist gegen die JavaScript-Referenz getestet. Das Plugin lief in N.I.N.A. 3.2 unter Windows mit Simulatoren (Kamera, ASCOM-Fokussierer und -Montierung), aber noch nicht an einem echten Teleskop.

## Installation

**Mit automatischen Updates:** in N.I.N.A. unter **Options → General → Plugin Repositories → +** die Adresse `https://neutralenull.github.io/Newton-Star-Collimation-Aid/nina` eintragen, dann **Plugins → Available → Newton-Kollimation → Install** und N.I.N.A. neu starten. Die Quelle liefert das Manifest des neuesten Releases (`pages.yml`). N.I.N.A. zeigt neue Versionen dort mit einem Update-Knopf an.

**Von Hand:**
1. ZIP `NewtonKollimation-X.Y.Z.zip` aus den [Releases](https://github.com/NeutraleNull/Newton-Star-Collimation-Aid/releases) laden.
2. Inhalt nach `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Newton-Kollimation\` entpacken.
3. N.I.N.A. neu starten. Das Dock-Panel **Newton-Kollimation** blendet im Bildaufnahme-Reiter das Ring-Symbol links neben „Info“ ein.

Jeder Build der CI steht zusätzlich als Artefakt bereit (Actions → CI → „Newton-Kollimation-ci-…“).

Testanleitung für Beta-Tester (was prüfen, was zurückschicken): [TESTEN.md](TESTEN.md).

## Einrichten (Plugins → Newton-Kollimation)

- **Optik kommt aus N.I.N.A.:** Brennweite und Öffnungsverhältnis aus dem Profil (Teleskop), Pixelgröße aus dem Kameratreiber. Jeder Wert ist überschreibbar (0 = N.I.N.A.-Wert). Enthält das Profil die System-Brennweite mit Reducer/Korrektor, rechnet der **Korrektor-Faktor** (z. B. 0,95 oder 1,15) auf den Spiegel zurück. Ein paar Prozent Genauigkeit reichen: Fehler verändern nur die Größe der Korrektur, nicht den Zielpunkt. Das Panel zeigt die verwendeten Werte samt Quelle und warnt, wenn Standardwerte einspringen.
- **Geometrie:** Fangspiegel-Kleinachse, Abstand Fangspiegel–Fokus (entlang Auszug), Tubus- und Auszugradius, Komakorrektor ja/nein, Kameradrehung.
- **Schrauben:** Radius, Gewindesteigung, Lage von Schraube A (Hauptspiegel) bzw. 1 (Fangspiegel) in Grad ab Okularauszug, Drehsinn. Die Lage ist **nicht genormt**: Hauptspiegel von hinten gesehen, + = im Uhrzeigersinn; Fangspiegel von vorn gesehen, + = gegen den Uhrzeigersinn; 0° = Richtung Okularauszug. So einstellen, dass die Beschriftung im Panel zum eigenen Teleskop passt. Die Spiegelbilder im Panel zeigen den Auszug als ▼-Marke „Auszug“ auf dem gestrichelten Ring.
- **Fokussierer:** Richtung („steigende Schritte = rausfahren“).
- **Binning für die Messung:** 1×1 bis 4×4 (Standard 2×2, die Einstellung, mit der die Messung in der Simulation geprüft wurde). 1×1 braucht viermal so viel Speicher und Rechenzeit; 3×3 und 4×4 brauchen mehr Defokus, den der Mess-Assistent vorschlägt. Bietet die Kamera das gewählte Binning nicht an, nimmt das Plugin das nächstkleinere und sagt das. Die Optik-Zeile im Panel zeigt das verwendete Binning.
  - **Farbkameras** liest das Plugin immer mit 1×1 aus und mittelt selbst je 2×2 Pixel (bei den Einstellungen 3×3 und 4×4 je 4×4). Jeder solche Block enthält Rot, Grün und Blau im gleichen Verhältnis, das Farbmuster der Bayer-Matrix verschwindet. Das Binning der Kamera kann dieses Muster erhalten (ZWO tut das, solange „Mono-Bin“ aus ist), und die Auswertung hielte es für Rauschen und Sterne. Das Auslesen mit 1×1 verlängert jeden Download.
- **HTTP-Schnittstelle** an/aus und Port (Standard 1890); Änderungen wirken sofort.
- **Sprache:** Panel, Optionsseite, Statuszeilen und Tipps folgen der Sprache von N.I.N.A. (Optionen → Allgemein → Sprache): Deutsch, wenn sie deutsch ist, sonst Englisch; Zahlen mit Komma bzw. Punkt.

## Bedienung

1. Sternreiches Feld anfahren (Milchstraße, offener Haufen), scharfstellen.
2. Ablauf wählen und **Start** im Dock-Panel. Jeder Start beginnt eine neue Messung; die kalibrierte Schattenreferenz bleibt erhalten. Ist eine Montierung verbunden, die nicht nachführt, fragt das Plugin, ob es die Nachführung einschalten soll (Ja: einschalten und starten, Nein: nicht starten). Über die HTTP-Schnittstelle gestartet, wird stattdessen abgelehnt.
   - **Automatisch (Vermessen → Justieren)**, Standard, braucht einen verbundenen Fokussierer. Die aktuelle Position gilt als Fokus-Null.
     - *Herantasten:*
       - Der Fokussierer fährt zuerst die halbe Autofokus-Schrittweite aus dem N.I.N.A.-Profil vom Fokus weg und verdoppelt, bis Donuts messbar sind.
       - Aus der gemessenen Donut-Größe lernt das Plugin, wie viel Defokus ein Schritt bewirkt. Die Schrittweite aus dem Treiber dient nur als erste Schätzung.
       - Sind die Donuts zu klein oder zu groß, übernimmt der Ablauf in Phase 1 selbst den Defokus-Vorschlag des Assistenten.
     - *Phase 1 – Vermessen:* Der Fokussierer pendelt zwischen +Defokus und −Defokus (die Seite mit weniger brauchbaren Bildern zuerst). Die Phase endet, sobald beide Seiten mindestens 4 Bilder haben und C und T auf ein Viertel ihrer Toleranz bekannt sind, spätestens wenn das Messfenster voll ist (10 Bilder je Seite). Nach 48 Bildern ohne Messung von beiden Seiten stoppt der Lauf, der Fokussierer fährt in den Fokus zurück, und das Band nennt den Grund. Die Fortschrittsanzeige schätzt die nötige Bildzahl aus den aktuellen Fehlern. Dabei wird die **Schattenreferenz kalibriert** (Hinweis im Panel).
     - *Phase 2 – Justieren:* Der Fokussierer bleibt auf der Startseite (extrafokal). Jede Schraubendrehung zeigt schnell ein neues Ergebnis: einseitig gemessen, mit kalibrierter Schattenreferenz. Ist das Teleskop 3 Bilder lang ruhig, wird die andere Fokusseite nachgemessen („Teleskop ruhig: andere Fokusseite wird nachgemessen“), weil der Bildfeld-Tilt einseitig nur grob bestimmbar ist. Sind beide Seiten vollständig, ruht der Fokussierer; alle 30 Bilder misst er die andere Seite in einem Zug neu. Beim nächsten Wackeln kehrt der Fokussierer sofort zurück.
     - **„Neu vermessen“** startet Phase 1 neu (gleicher Abstand, gleiche Seite); ein neuer Defokus (Feld oder Assistent) ebenso.
   - **Manuell (ich fahre selbst):** Du fährst den Fokussierer; das Plugin liest die Position relativ zur Fokus-Null. „Andere Fokusseite“ spiegelt die Position durch den Fokus.
   - **Ohne Fokussierer:** Du defokussierst von Hand. Nach 3 Bildern sagt das Band, dass du durch den Fokus auf die andere Seite drehen sollst. Das Plugin erkennt den Wechsel selbst am Bild (Parallaxe des Fangspiegelschattens, siehe `docs/methode.md`), einen Knopf braucht es nicht. Ohne Komakorrektor ist die Erkennung unsicherer: Dort gibt es den Knopf „Andere Fokusseite“ weiterhin.
   - **Vertauschte Seiten:** Hast du zuerst nach innen statt nach außen defokussiert, oder fährt der Fokussierer bei steigenden Schritten nach innen, erkennt das die beidseitige Messung, rechnet richtig weiter und meldet es (beim Fokussierer: Option „steigende Schritte = rausfahren“ prüfen).
3. Schrauben nach Anzeige drehen. Die **Wackelsperre** passt auf:
   - Bilder, in denen das Teleskop wackelt (Sternfeld versetzt oder Ränder in einer gemeinsamen Richtung verschmiert), werden verworfen: „Teleskop wackelt – Bild verworfen (…)“, danach „warte auf Ruhe (n/2)“, dann „Teleskop ruhig“.
   - Steht das Sternfeld nach der Beruhigung mehr als 6″ woanders als vorher (eine Schraube wurde gedreht), beginnt das Messfenster automatisch neu: „Bewegung erkannt – Messung neu gestartet“. Du musst nichts bestätigen, einfach drehen und warten.
   - Ein langsam wanderndes Feld (ungeführte Montierung, ungenaue Polausrichtung, periodischer Fehler eines Harmonic-Getriebes) verfolgt sie bis etwa 0,75″ pro Sekunde, bei 3,5 wie bei 8 s je Bild; nur plötzliche Sprünge gelten als Drehung. Einem schnellen periodischen Fehler (Periode unter etwa 4 min) folgt sie bei langem Bildtakt schlechter. Das Tempo der Drift darf sich dabei nur langsam ändern, wie bei einer Montierung.
   - Grenze: Eine sehr langsam gedrehte Schraube (einige Grad über eine Minute) sieht wie Drift aus. Schrauben deshalb zügig drehen; nach sehr langsamem Drehen, vor allem am Hauptspiegel, **„Ich habe gedreht“** drücken. Der Knopf startet ein neues Messfenster; die gelernte Drift der Montierung bleibt und wird an den nächsten Bildern überprüft, so kostet eine driftende Montierung keine Bilder.
4. Der **Mess-Assistent** sagt, ob weiter rein oder raus gefahren, länger oder kürzer belichtet oder (manuell) die Fokusseite gewechselt werden soll; „Übernehmen“ setzt den Vorschlag.

**Das Panel** zeigt beim Justieren nur das Nötige:
- **Oben:** die vier Schritte (Vorbereiten, Vermessen, Justieren, Bestätigen) und darunter **ein Band**, das sagt, was jetzt zu tun ist:
  - **amber:** du bist dran (Start, auf die andere Fokusseite drehen, Schrauben drehen),
  - **grau:** nicht anfassen, das Plugin misst (mit Fortschritt),
  - **grün:** fertig, beide Spiegel in Toleranz.
- Darunter klein: Bildnummer, was gerade passiert (belichten, Fokussierer fährt, auswerten) und der Zustand der Wackelsperre.
- **Haupt- und Fangspiegel nebeneinander:** jeweils „✓ In Toleranz“ oder die Abweichung mit Vielfachem der Toleranz (z. B. „0,62 mm · 1,4× Toleranz“), dazu Kippteller (Auszugs-Marke) und Schraubenliste (Grad, Richtung, Unsicherheit).
- **Assistent:** nur die Tipps mit Handlungsbedarf.
- **„Details“** (eingeklappt): Vorschau mit Donut-Fits, Achsversatz C und Bildfeld-Tilt T mit Toleranz, Restkoma des Korrektors, Bildfeldwölbung, Messmodus, Optikwerte und alle Tipps.

## HTTP-Schnittstelle (Touch 'N' Stars, Tablet, Browser)

Eigener kleiner Server auf Port **1890** (ohne Abhängigkeiten und URL-Reservierung, mit CORS, abschaltbar). Beim ersten Start fragt die Windows-Firewall eventuell nach einer Freigabe.

| Methode | Pfad | Zweck |
|---|---|---|
| GET | `/api/collimation/info` | Name, Plugin- und API-Version (`apiVersion` 2) |
| GET | `/api/collimation/status?lang=de\|en` | letztes Messergebnis (JSON); Texte in `lang`, ohne Angabe in der Plugin-Sprache |
| GET | `/api/collimation/events?lang=de\|en` | Server-Sent Events, je Bild sowie bei Start/Stopp ein `result` (gleicher Inhalt wie `status`) |
| GET | `/api/collimation/preview.png` | Vorschau mit Donut-Fits |
| GET / POST | `/api/collimation/settings` | `defocusMM`, `exposureSeconds`, `workflow` (0 automatisch, 1 manuell; alter Name `focusPlan` wird weiter angenommen und gemeldet), `binning`, `manualDefocusMM`, `focalLengthOverride`, `fRatioOverride`, `pixelSizeOverride` (0 = N.I.N.A.), `correctorFactor` |
| POST | `/api/collimation/start`, `stop`, `reset`, `flip` | Messung steuern; `reset` = „Ich habe gedreht“: verwirft das Messfenster, behält die gelernte Drift (sonst erkennt die Wackelsperre Drehungen selbst); `flip` nur im manuellen Ablauf wirksam |
| POST | `/api/collimation/remeasure` | „Neu vermessen“: Phase 1 des automatischen Ablaufs neu starten |
| POST | `/api/collimation/tip/{index}` | Vorschlag des Assistenten übernehmen |

Wichtige Felder in `status`:

| Feld | Inhalt |
|---|---|
| `comaFreePointMM {u,v,eu,ev,length}`, `toleranceMM` | Achsversatz C (Hauptspiegel) und Toleranz |
| `focalPlaneTiltMrad {u,v,eu,ev,length}`, `toleranceMrad` | Bildfeld-Tilt T (Fangspiegel) |
| `measMode`, `calibrationUsed` | `both` / `two` / `single`; ob die einseitige Messung die kalibrierte Schattenreferenz benutzt hat |
| `corrector {residualComa, residualComaErr, cornerDefocusUm}` | Restkoma des Korrektors, Bildfeldwölbung |
| `optics {focalLengthMM, fRatio, apertureMM, pixelSizeUm, …Source, usesDefaults}` | verwendete Optikwerte und Quelle |
| `stats {donuts, blobs, saturated, medianRadiusPx, ringSNR, edgeWidthPx, edgeSmearPx}` | Bildstatistik (Randbreite und gemeinsame Verschmierung für die Wackelsperre) |
| `stability {state, settled, needed, shiftArcsec, reason, reset, accepted, recentReset}` | `state` = `stable`/`disturbed`/`settling`; `reason` = `shift`/`smear`/`null`; `reset` = in diesem Bild neu gestartet, `recentReset` = in den letzten Bildern |
| `workflow {mode, phase, progress {done,total}, refining, calibrated, calErr, distanceMM, home, failure}` | `mode` = `auto`/`manual`; `phase` = `measure`/`adjust`/`null`; `progress` nur in Phase 1; `failure` = `donuts`/`shake`, wenn Phase 1 aufgegeben hat, sonst `null` |
| `advice.primary[]`, `advice.secondary[]` | `{label, deg, errDeg, turns, mm, quiet}` |
| `tips[]` | `{index, id, area, level, params, text, actionLabel}`; `id` stabil (z. B. `focus.tooSmall`, `meas.singleCal`), `params` vorformatiert in `lang` (plus `outwards` als Wahrheitswert), `area` bleibt der deutsche Code (`Fokus`, `Messung`, `Belichtung`, `Sternfeld`, `Seeing`), `actionLabel` = Knopftext oder `null` |

### Advanced API und Message-Broker

- **N.I.N.A. Advanced API** ([ninaAPI](https://github.com/christian-photo/ninaAPI)): Ist das Plugin installiert und sein Server aktiv, sendet Newton-Kollimation je ausgewertetem Bild das WebSocket-Ereignis `NEWTON-COLLIMATION-RESULT` (über `/v2/socket`, wie die eigenen Ereignisse der Advanced API: `Response = {Event, FrameNo, Running, FocusMM, MeasMode, ComaFreePointMM, AxisOffsetMM, ToleranceMM, FieldTiltMrad, FieldTiltLengthMrad, ToleranceMrad, Stability, StabilityReason, MeasurementRestarted, Workflow, Phase, Refining, Calibrated, PrimaryDeg[], SecondaryDeg[], PrimaryLabels[], SecondaryLabels[]}`).
  - Angebunden per Reflection, ohne Abhängigkeit: `ninaAPI.WebService.V2.WebSocketV2.SendEvent(HttpResponse)` mit `ninaAPI.Utility.HttpResponse { Type = "Socket", Response = Hashtable }`; `IsAvailable` wird vorher abgefragt. Nicht `SendAndAddEvent` (das hängt jedes Ereignis an eine unbegrenzte Historie).
  - Höchstens ein Ereignis je Bild, nie zwei gleichzeitig unterwegs, außerhalb des UI-Threads. Jeder Fehler wird einmal geloggt und schaltet die Brücke ab; ohne Advanced API passiert nichts (erneute Suche einmal pro Minute).
  - **Geprüft:** Typ- und Membernamen gegen den Quelltext (main, Stand 28.11.2026). **Nicht geprüft:** mit laufender Advanced API in N.I.N.A.
- **N.I.N.A.-Message-Broker** (`IMessageBroker`, NINA.Plugin 3.2): dasselbe kompakte Ergebnis (ohne `Event`) unter dem Thema `NewtonCollimation_Result`, falls N.I.N.A. den Broker bereitstellt (optionaler MEF-Import). Nicht in N.I.N.A. geprüft.

## Entwicklung

| Projekt | Inhalt |
|---|---|
| `src/CollimationNewt.Core` | Messkern ohne N.I.N.A.-Abhängigkeit (net8.0): Optikmodell, Donut-Analyse (inkl. Randbreite), Feldmodelle, Solver (inkl. Schattenkalibrierung), Wackelsperre (`Stability/`), Assistent (DE/EN), `CollimationSession`, `CollimationWorkflow`, Auflösung der Optikwerte, HTTP-Server mit Routen und Status-JSON (`Http/`) |
| `src/CollimationNewt.Plugin` | Plugin (net8.0-windows, WPF): Manifest, Dock-Panel mit Messschleife, Texte DE/EN (`Strings.cs`), Einstellungen pro Profil, Anbindung des HTTP-Servers, Advanced-API-Brücke und Message-Broker (`Api/`) |
| `tests/CollimationNewt.Core.Tests` | xUnit: Kreuzvergleich mit der JS-Referenz, Randfälle, Optikwerte |
| `touch-n-stars/` | Plugin-Seite für Touch 'N' Stars, siehe [touch-n-stars/README.de.md](touch-n-stars/README.de.md) |

Bauen (Linux oder Windows, .NET 10 SDK; WPF wird dank `EnableWindowsTargeting` auch unter Linux kompiliert). Das Ergebnis liegt in `dist/Newton-Kollimation/` – nur die eigenen Assemblies:

```bash
dotnet build -c Release
```

Unter Windows direkt in N.I.N.A. installieren:

```bash
dotnet build -c Release -p:InstallToNina=true
```

Tests – zuerst die Testbilder aus der JS-Referenz erzeugen (ca. 15 s), dann testen:

```bash
node ../experiments/09_export_fixtures.mjs
```

```bash
dotnet test -c Release
```

Geprüft werden (77 Tests):

- das Optikmodell (C, H, T, Parallaxen- und Jacobi-Matrix identisch zu JS);
- die Messpipeline für alle drei Messpläne gegen die JS-Ergebnisse (`measure()` aus `core/session.js`): gleiche Donut-Anzahl, C auf 0,01 mm, T auf 0,03 mrad, eC und eT auf 5 %, C innerhalb der Toleranz zur Wahrheit;
- die Wackelsperre (ruhige Folge, verschmiertes Bild, Feldsprung mit Neustart, Feldversatz mit fehlenden/zusätzlichen Sternen, echte Bilder mit verschobenem Feld, Drift, langsam gedrehte Schraube, ruhiger periodischer Fehler, Bild mit zu wenigen Sternen);
- die Schattenkalibrierung (synthetisch und mit beiden Fokusseiten der Testbilder, danach einseitig kalibriert innerhalb der Toleranz);
- der Ablauf (Pendeln in Phase 1, adaptives Ende, Phase 2 mit Nachmessen, Neu vermessen, neuer Abstand);
- der Assistent (stabile IDs, DE/EN mit Komma bzw. Punkt, `meas.singleCal`, Rundung wie JS `toFixed`);
- Randfälle (leerer Himmel, Aufnahme im Fokus, flacher Hintergrund, Sättigung), Schraubenumrechnung, Optikwerte;
- HTTP-Parser und -Antworten sowie der Server über eine echte Loopback-Verbindung (`?lang=en`, `remeasure`, `workflow`/`focusPlan`, Tipps, SSE je Sprache).

Releases baut `.github/workflows/release.yml`: Tag `vX.Y.Z` pushen oder den Workflow mit Version starten. Die Version wird per `-p:Version=X.Y.Z` eingesetzt; das Release enthält das ZIP und `manifest.json` für das [N.I.N.A.-Plugin-Verzeichnis](https://github.com/isbeorn/nina.plugin.manifests) (Metadaten aus `Properties/AssemblyInfo.cs`).

Für N.I.N.A. 3.3 (Nightly, .NET 10): in `Directory.Build.props` `NinaPackageVersion` auf `3.3.0.1060-nightly` setzen und im Plugin-Projekt `net10.0-windows` eintragen.

## Offene Punkte

- **Test mit echter Hardware unter Windows:** Messschleife mit echter Kamera und Fokussierer (beide Phasen, Nachmessen, Rückfahrt in den Fokus), Firewall-Freigabe für Port 1890. Mit Simulatoren geprüft sind: Dock-Panel und Optionsseite auf Deutsch und Englisch, Messschleife, automatischer Ablauf mit ASCOM-Fokussierer, Seitenerkennung ohne Fokussierer, Nachführ-Abfrage sowie Installation und Update über die eigene Plugin-Quelle (auch von der veröffentlichten Adresse und dem Release).
- **Validierung an echten Daten:** intra-/extrafokale FITS-Serien vom eigenen Newton (siehe `../docs/methode.md`); Schwellen der Wackelsperre (3″/6″, 0,3 px) an echten Montierungen prüfen.
- **Fokussierer-Spiel (Backlash)** beim automatischen Pendeln: ggf. immer aus derselben Richtung anfahren.
- **Kamera-Orientierung und Drehsinn** per Kalibrierdrehung lernen statt sie einzugeben.
- **Advanced API und Message-Broker** mit laufendem N.I.N.A. prüfen (Ereignis kommt an, kein Fehler im Log).
- **Sicherheit:** Die HTTP-Schnittstelle hat keine Authentifizierung – jeder im LAN (auch eine Webseite in einem Browser im LAN) kann eine Messung starten und den Fokussierer bewegen. Bei Bedarf Origin-Prüfung oder Token nachrüsten; sonst die Schnittstelle abschalten, wenn sie nicht gebraucht wird.
