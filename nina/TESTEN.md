# Newton-Kollimation testen (Beta)

[English](TESTING.md) · **Deutsch**

Danke fürs Ausprobieren! Das Plugin ist ein **früher Testbuild**. Die Messung ist per Simulation geprüft. Das Plugin lief stabil im Linux-Fork PINS und in N.I.N.A. 3.2 unter Windows, dort aber nur in einer virtuellen Maschine mit Simulatoren (Kamera, ASCOM-Fokussierer und -Montierung). Mit echter Kamera, Fokussierer und Montierung lief es **noch nie**. Genau das sollst du prüfen.

## Voraussetzungen
- N.I.N.A. **3.2** unter Windows
- Ein Newton mit Komakorrektor (ohne geht auch, ist aber ungenauer)
- Optional ein motorischer Fokussierer. Ohne fokussierst du selbst.

## Installation
Am einfachsten über N.I.N.A. selbst, dann kommen neue Testversionen automatisch:
1. **Options → General → Plugin Repositories → +** und `https://neutralenull.github.io/Newton-Star-Collimation-Aid/nina` eintragen.
2. **Plugins → Available → Newton-Kollimation → Install**, dann N.I.N.A. neu starten.

Von Hand geht es auch: N.I.N.A. beenden und den Inhalt von `NewtonKollimation-…zip` (vier Dateien) nach `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Newton-Kollimation\` entpacken. Den Ordner gibt es noch nicht, einfach anlegen. Dann N.I.N.A. starten.

## Schritt 1: Startet alles? (ohne Teleskop, 5 Minuten)
Das ist der wichtigste Teil. Bitte jeden Punkt kurz mit „ok“ oder „Problem“ melden:

- [ ] N.I.N.A. startet ohne Fehlermeldung.
- [ ] Unter **Plugins → Installiert** steht „Newton-Kollimation“.
- [ ] Die Optionsseite des Plugins öffnet sich und zeigt Brennweite, Öffnungsverhältnis und Pixelgröße samt Quelle.
- [ ] Im Reiter **Bildaufnahme** blendet das Ring-Symbol links neben „Info“ das Dock-Panel „Newton-Kollimation“ ein. Es zeigt die Kippteller mit dem Marker „Auszug“.
- [ ] Mit der **Simulator-Kamera** von N.I.N.A.: **Start** im Panel → es werden Bilder aufgenommen, **Stopp** beendet. N.I.N.A. bleibt dabei bedienbar.
  - Sinnvolle Messwerte sind hier nicht zu erwarten, die Simulator-Kamera liefert keine Donuts.
- [ ] Folgt das Panel der Sprache von N.I.N.A. (Deutsch, wenn N.I.N.A. auf Deutsch steht, sonst Englisch)?
- [ ] Optional: Im Browser `http://localhost:1890/api/collimation/status` öffnen. Es kommt ein JSON-Text zurück. Beim ersten Mal fragt eventuell die Windows-Firewall.

Stürzt N.I.N.A. ab oder friert ein, ist das der wichtigste Fund überhaupt. Bitte sofort melden, mit Log (siehe unten).

## Schritt 2: Am Himmel (wenn Schritt 1 klappt)
1. Ein sternreiches Feld anfahren (Milchstraße, offener Haufen) und scharfstellen.
2. Im Panel **Start** drücken.
   - Mit Fokussierer läuft es **automatisch**: Zuerst tastet sich der Fokussierer an eine passende Donut-Größe heran, ausgehend von der halben Autofokus-Schrittweite aus dem Profil. Dann pendelt Phase 1 intra/extra, bis die Messung genau genug ist (etwa 1 Minute). Danach bleibt der Fokussierer zum Justieren stehen.
   - Interessant: Findet das Herantasten die Donuts? Wie viele Schritte braucht es? Steht die Autofokus-Schrittweite in deinem Profil sinnvoll?
   - Ohne Fokussierer selbst etwa 1–2 mm rausfahren. Nach 3 Bildern sagt das Band „durch den Fokus auf die andere Seite drehen“. Interessant: Erkennt das Plugin den Wechsel ohne Knopf? Wie lange dauert es?
   - Ist die Montierung verbunden, aber die Nachführung aus, fragt das Plugin beim Start nach. Bitte einmal ausprobieren: Schaltet „Ja“ die Nachführung ein? Bricht „Nein“ ab?
3. Den Schrauben-Anzeigen folgen.
   - Beim Drehen wackelt das Bild. Das Plugin verwirft diese Bilder, erkennt die Drehung selbst und misst neu. Du musst nichts bestätigen.
   - Hast du sehr langsam gedreht, drück „Ich habe gedreht“. Interessant: Gehen danach Bilder verloren, obwohl die Montierung nur driftet?
   - Ziel: Bei Haupt- und Fangspiegel steht „✓ In Toleranz“, und das Band oben wird grün („Fertig“).
   - Das Band sagt immer, was gerade zu tun ist: amber = du bist dran, grau = nicht anfassen, grün = fertig.
   - Den Fangspiegel am besten nach „Neu vermessen“ justieren.
   - Nicht nach Augenmaß „den Punkt zentrieren“: Der Fangspiegel-Offset verschiebt den Schatten auch bei perfekter Justage. Bei f/3,75 ergäbe ein zentrierter Punkt etwa das 4-Fache der Toleranz.
4. Interessant für uns:
   - Konvergiert die Anzeige, wenn du den Empfehlungen folgst?
   - Stimmen Drehrichtung und Schraubenbezeichnung? Die Lage von Schraube A bzw. 1 relativ zum Auszug ist in den Optionen einstellbar.
   - Wie sieht ein Stern im Fokus danach aus?

## Was bitte zurückschicken
- Welche Punkte aus Schritt 1 ok waren und welche nicht
- **N.I.N.A.-Log** der Sitzung: `%LOCALAPPDATA%\NINA\Logs\` (die neueste Datei); es enthält je Bild eine Zeile mit dem, was die Auswertung gefunden und der Wackelschutz entschieden hat
- Screenshots vom Panel, bei Problemen gern auch von der Optionsseite
- Teleskop (Öffnung, Brennweite, Korrektor), Kamera (mono oder Farbe) und Binning, Fokussierer
- Optional für die Auswertung: ein paar intra- und extrafokale FITS-Bilder (je 2–4 s, ±1–2 mm)

## Bekannte Einschränkungen
- Nur Simulation geprüft. Echte Daten sind der nächste Schritt.
- Die Schnittstelle auf Port 1890 hat keine Anmeldung: Jeder im lokalen Netz kann eine Messung starten und den Fokussierer bewegen. Bei Bedarf in den Optionen abschalten.
- Die Kamera-Orientierung und der Drehsinn der Schrauben müssen in den Optionen passen. Eine automatische Kalibrierung gibt es noch nicht.
