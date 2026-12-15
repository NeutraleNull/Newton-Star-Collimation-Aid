# Methode und Validierung

[English](method.md) · **Deutsch**

Wie die Kollimation aus defokussierten Sternen gemessen wird, wie der Ablauf im Plugin aussieht und wie genau das ist. Alle Zahlen stammen aus der Simulation (`core/`, `experiments/`); an echten Daten ist das Verfahren noch nicht geprüft.

## Kurzfassung

- **Hauptspiegel:** Mit Komakorrektor (CC) hat ein dejustierter Hauptspiegel eine im ganzen Feld konstante Koma. Das Loch im Donut sitzt intra- und extrafokal in dieselbe Richtung versetzt. Daraus folgt der komafreie Punkt **C**.
- **Fangspiegel:** Er verrät sich durch eine **Kippung der Bildebene** (T): Die Donuts werden zu einer Feldseite hin größer. Eine schiefe Kamera erzeugt dasselbe Muster; im Ziel „Bildfeld“ gleicht der Fangspiegel beides aus.
- **Korrektor-Abstand:** Steht die Kamera nicht im Arbeitsabstand des CC, bleibt eine nach außen wachsende Restkoma. Sie wird mitgefittet, verfälscht C nicht und wird als Diagnose angezeigt.
- **Genauigkeit:** 8″ f/3,75, APS-C, 2″ Seeing. Mit beiden Fokusseiten liegt C nach etwa einer Minute bei rund 0,02 mm und T bei rund 0,1–0,2 mrad. Die Toleranzen sind 0,18 mm und 0,64 mrad.
- **Ablauf:**
  - Phase 1 vermisst automatisch beide Fokusseiten, bis die Messung genau genug ist.
  - Phase 2 lässt den Fokussierer beim Justieren stehen. In Ruhephasen kommt die andere Seite automatisch wieder dazu.
  - Ein Wackelschutz verwirft Bilder, während das Teleskop nach dem Anfassen schwingt, und startet die Messung nach einer Schraubendrehung von selbst neu.

## 1. Physik

Exakter Raytracer, 200/1000 mm, Fangspiegel 58 mm, Fokus 230 mm neben der Tubusachse. Änderung der Messgrößen pro 1 mrad Kippung:

| Kippung 1 mrad | komafreier Punkt C | Schattenpunkt H | Bildfeld-Tilt T |
|---|---|---|---|
| Hauptspiegel (je Achse) | 1,02 mm | 2,05 mm | ≈ 0 |
| Fangspiegel um x (Auszugsachse) | 0,23 mm | 0,18 mm | 0,77 mrad |
| Fangspiegel um y | 0,43 mm | 0,39 mm | 1,57 mrad |
| Kamera/Auszug | 0 | 0 | 1,00 mrad |

- **C** wird fast nur vom Hauptspiegel bewegt. 0,8 mm Achsversatz verschieben das Loch im Donut um 5,7 µm gegen den Rand.
- **T** kommt nur vom Fangspiegel oder von einer schiefen Kamera. Die Bildfeldwölbung des Hauptspiegels ist um seinen Scheitel zentriert und kippt die Bildebene praktisch nicht.
- **H** ist der Feldpunkt, an dem der Fangspiegelschatten zentriert im Donut sitzt. Der Schatten wandert durch Parallaxe mit der Feldposition und kehrt intra/extra das Vorzeichen um. H hängt aber auch von Offset und Halter des Fangspiegels ab.
- **„Schatten mittig“ ist kein Kriterium:**
  - Schon ein perfekt justierter Newton hat den Schatten in der Bildmitte nicht mittig, weil der Fangspiegel-Offset ihn verschiebt.
    - f/5 (Offset 2,9 mm): H liegt 3,8 mm neben der Sensormitte, in der Mitte ist der Schatten um 2,9 % des Donut-Radius versetzt.
    - f/3,75 (Offset 4,7 mm): H liegt 6,6 mm daneben, Versatz 4,7 %.
  - Wer bei f/3,75 den Punkt zentriert, verstellt den Hauptspiegel um etwa 0,8 mm Achsversatz, rund das 4-Fache der Toleranz.
  - Die Auswertung nutzt deshalb nur den Anteil des Lochversatzes, der intra und extra gleich gerichtet ist (Koma). Offset, Halter und Parallaxe kehren das Vorzeichen um.
- **Schrauben:**
  - 1 mrad am Hauptspiegel entspricht bis zu 22° Schraubendrehung (M6 auf r = 70 mm).
  - 1 mrad am Fangspiegel entspricht bis zu 4,5° (M4 auf r = 10 mm).
  - Angezeigt wird deshalb in Grad.
- **Toleranzen:**
  - Auslegung 2″ Seeing: Eine Aberration darf einen Stern um höchstens ⅓ der FWHM verbreitern.
  - C: Koma mit CC hat die tangentiale Länge 3C/(16N²). T: Defokus in der Sensorecke.
  - f/5: 0,43 mm / 1,1 mrad. f/3,75: 0,18 mm / 0,64 mrad. Bei f/3,75 sind 0,18 mm nur rund 5° Schraubendrehung am Hauptspiegel.

## 2. Messung pro Donut (`core/analysis.js`)

1. **Außenrand (Bild der Hauptspiegelkante):** Fourier-Randmodell `r(φ) = R + a₂cos2φ + b₂sin2φ`. Ein dezentrierter Hauptspiegel erzeugt mit CC feldlinearen Astigmatismus; ein Kreisfit an einen teilweise brauchbaren Ellipsenrand verfälscht sonst den Radius.
2. **Vignettierung:** Am Feldrand schneidet der Fangspiegel die Donuts als Sehne ab. Diese Randpunkte liegen immer innerhalb des wahren Randes und werden iterativ samt Winkel-Schutzzone entfernt. Ohne diesen Schritt täuscht die Vignettierung eine doppelt so große Schattenparallaxe vor.
3. **Loch (Fangspiegelschatten):** robuster Kreisfit.
4. **Kantenbreite:** 20–80 % der Ringhelligkeit je Richtung, mit ihrem cos 2φ/sin 2φ-Anteil. Sie dient dem Wackelschutz.
5. **Ergebnis pro Donut:** Position q, Radius R und Lochversatz h = Loch − Rand.

## 3. Feldmodelle und Messmodi (`core/fieldfit.js`, `core/session.js`)

**Lochversatz:** `h = σ·(R/a)·(G·q + g₀) + β·k·q + c₀`, σ = ±1 für extra/intra.
- Im Code (`core/fieldfit.js`, `FieldFit.cs`) tragen die Symbole Namen: σ `side`, R/a der Donut-Maßstab (donut scale), G `parallax`, g₀ `shadowOffset`, K `comaGradient`, c₀ `comaOffset`, d₀ (eine Seite) `combinedOffset`.
- Der σ-ungerade Teil ist die Schattenparallaxe: **H = −G⁻¹g₀**.
- Der σ-gerade konstante Teil ist die Koma: **C = c₀/k** mit `k = 1,02 · 3(1−ε²)/(16N²)`. Der Faktor 3 statt 2 entsteht, weil ein Kreisfit an den koma-verzerrten Rand 3·C_s sieht. Die 1,02 sind die Simulator-Kalibrierung; der Wert ist stabil über 0,5–4″ Seeing und 1–2,5 mm Defokus.
- Der radiale Gradient β ist die Restkoma eines CC im falschen Abstand.
  - Ohne diesen Term verfälscht ein Abstandsfehler C um bis zu 0,2 mm, bei f/3,75 die ganze Toleranz.
  - Mit dem Term wird β gemessen (+2 mm Abstandsfehler → β = −0,055) und als „Restkoma“ angezeigt. Welches Vorzeichen „zu nah“ bedeutet, hängt vom Korrektor ab.
- Ohne CC ist die Koma ein lineares Feld mit freier Matrix K.

**Donut-Größe:** `σ·R·2N = Fokus_Bild + s·q + κ·|q|²`.
- Daraus folgen **T = −s** und die Bildfeldwölbung κ, angezeigt als Fokusversatz in der Sensorecke.
- Jedes Bild hat einen eigenen Fokus-Offset. Das fängt Fokusdrift und Seeing-Schwankungen ab und liefert den tatsächlichen Abstand zum Fokus.

**Messmodi** (die Auswertung erkennt sie selbst):

| Modus | Bilder | Hauptspiegel C | Fangspiegel T |
|---|---|---|---|
| `both` | beide Fokusseiten | direkt | direkt |
| `two` | eine Seite, zwei Abstände | Parallaxe skaliert mit R, Koma nicht → trennbar | etwa 2× unsicherer |
| `single` | eine Seite, ein Abstand | braucht eine Schattenreferenz (Modell oder Kalibrierung) | systematisch verfälscht, s. u. |

- **Schattenreferenz (`calibrateOneSide`):**
  - Mit einem einzigen Abstand ist nur `d₀ = σρ̄g₀ + c₀` messbar. Die Auswertung braucht dann die Lage des Schattens aus dem Optikmodell.
  - Stimmt das Modell nicht (Fangspiegel-Offset, Halter), wird C falsch. Bei 1 mm Offsetfehler sind es zwei Drittel der Toleranz und mehr.
  - Sobald beide Seiten gemessen sind, sagt das Modell d₀ für den gemessenen Spiegelzustand voraus. Die Differenz zum gemessenen d₀ auf der später benutzten Seite ist der Modellfehler.
  - Er bleibt beim Schraubendrehen in erster Näherung konstant und korrigiert danach die einseitige Messung.
- **Tilt von einer Seite (`ONE_SIDE_T_SYS`):**
  - Größenänderungen der Donuts, die nicht mit der Fokusseite das Vorzeichen wechseln (Vignettierung, Schattenlage), heben sich nur zwischen intra und extra auf. Sie hängen vom Spiegelzustand ab.
  - Gemessen 0,5–0,6 mrad rms bei einem angezeigten Fitfehler von 0,25 mrad. Ein Jackknife über die Bilder erkennt das nicht, eine konstante Korrektur hilft nicht.
  - T bekommt deshalb in diesem Modus 0,35 mrad je Komponente als systematischen Fehler. Mit beiden Seiten sind die Fehlerbalken ehrlich: Fehler/Fehlerbalken = 0,75.

## 4. Von den Messgrößen zu den Schrauben (`core/solver.js`)

- **Modell:** linear in den vier Steuergrößen (2× Hauptspiegel, 2× Fangspiegel), optional 2× Kamera-Tilt. Die Jacobi-Matrix stammt numerisch aus dem Raytracer und braucht nur die Teleskopdaten.
- **Ziel „Bildfeld“ (Standard):** C → Sensormitte, T → 0. Der Fangspiegel gleicht einen Kamera-Tilt mit aus.
- **Ziel „Mechanik“:** schätzt den Kamera-Tilt zusätzlich über H. Das ist in der Simulation selbst bei gutem Seeing zu ungenau (Fangspiegelfehler 0,9 mrad).
- **Kamera-Tilt sauber trennen:** T bei 0° und 180° Kameradrehung messen. Dann gilt `T_Kamera = (T₀ + T₁₈₀)/2`, `T_Teleskop = (T₀ − T₁₈₀)/2`.
- **Kippung in Schraubenwege:** Die Ebene durch die drei Auflagepunkte liefert Δz je Schraube. Die Werte sind summenfrei, der Fokus bleibt. Über die Gewindesteigung folgt der Drehwinkel.
  - Die Lage der Schrauben relativ zum Okularauszug ist nicht genormt und deshalb einstellbar: Schraube A bzw. 1 in Grad ab Auszug.
- **Unsicherheit:** Jede Schraube bekommt ±Grad aus der Kovarianz. Eine Drehung innerhalb des eigenen Fehlers erscheint als „≈ 0° im Rauschen“.

## 5. Ablauf im Plugin

### Zwei Phasen (`core/workflow.js`)
1. **Vermessen:**
   - Der Fokussierer pendelt zwischen +d und −d. Die Messung läuft, bis |eC| und |eT| unter einem Viertel der Toleranz liegen, mindestens 4 und höchstens 12 Bilder je Seite, aber nie mehr, als das Messfenster fasst (20 Bilder, also 10 je Seite).
   - Sie endet immer: Nach 48 Bildern, verworfene und unbrauchbare eingeschlossen, geht es mit dem weiter, was gemessen ist. Gibt es bis dahin keine Messung von beiden Seiten, stoppt der Lauf, der Fokussierer fährt in den Fokus zurück, und das Plugin nennt den Grund (zu wenige auswertbare Donuts, oder das Sternfeld stand nicht ruhig).
   - Der Messfehler fällt mit 1/√(Messzeit). Bei schlechtem Seeing dauert Phase 1 also von selbst länger.
   - Langsame Störungen wie Tubusseeing oder ein warmer Spiegel mitteln sich so nicht heraus.
   - Nebenbei wird die Schattenreferenz kalibriert.
2. **Justieren:**
   - Solange gedreht wird, bleibt der Fokussierer auf der Ausgangsseite. Das gibt schnelles Feedback für den Hauptspiegel mit kalibrierter Referenz.
   - Ist das Teleskop 3 Bilder lang ruhig, nimmt der Ablauf die andere Seite wieder dazu, und der Fangspiegel-Tilt wird wieder genau.
   - Sind beide Seiten vollständig (je 10 Bilder), ruht der Fokussierer auf der Ausgangsseite. Die Bilder der anderen Seite bleiben so lange erhalten; alle 30 Bilder in Ruhe wird sie in einem Zug neu gemessen (zwei Fokussierer-Bewegungen je 40 Bilder; vorher wechselte der Fokussierer bei jedem Bild die Seite: 94 bis 100 Bewegungen in 100 Bildern, jetzt 7 bis 11. Simulation, 4 Läufe ohne Berührung: C weicht im Mittel um 0,10 bis 0,12 Toleranzen ab wie bisher (0,06 bis 0,17), T um 0,17 bis 0,52 (0,12 bis 0,49)). Eine sehr langsame Schraubendrehung sieht der Wackelschutz nicht: Ohne diese Erneuerung würde sie nur zur Hälfte angezeigt.
   - Anfassen schickt den Fokussierer sofort zurück.
   - „Neu vermessen“ startet Phase 1 erneut.

### Wackelschutz (`core/stability.js`)
Jedes Bild wird mit dem vorigen Bild derselben Fokussierer-Position verglichen. Intra- und extrafokale Donutzentren liegen bis zu 6″ auseinander, deshalb werden die Seiten nicht miteinander verglichen.

- **Feldverschiebung:**
  - Gemessen wird der Versatz, auf den sich die meisten Sternpaare einigen: Abstimmung über alle Paare der 25 hellsten Donuts. Das ist robust gegen große Sprünge und gegen fehlende Sterne.
  - Normales Zittern zwischen 2-s-Bildern: ≈ 1″, selten 2″. „Ruhig“ heißt unter 3″ neben der Stelle, an der das Feld jetzt sein sollte, plus 0,5″ je Bild Alter der Referenz.
- **Drift:**
  - Eine ungeführte Montierung, eine Polausrichtung mit Fehler oder der periodische Fehler des Antriebs verschiebt das Feld langsam. Die Geschwindigkeit (″/s) ist der Median der Verschiebungen der letzten 5 unverschmierten Bilder, jeweils geteilt durch die Zeit seit dem Vergleichsbild. Jeder Vergleich zieht die seit der Referenz erwartete Drift ab: Geschwindigkeit mal vergangene Zeit. Dafür bekommt jedes Bild seine Aufnahmezeit mit (ohne Zeit gelten 3,5 s je Bild).
  - Einzelne Sprünge (eine gedrehte Schraube) und Wackler zählen nicht: In die Schätzung gehen nur Verschiebungen innerhalb der Sprungschwelle um die aktuelle Vorhersage ein, und der Median ignoriert Ausreißer. Als Drift gelten höchstens 0,86″/s (3″ pro Bild bei 3,5 s); eine schnellere stetige Bewegung ist keine Montierung.
  - **Bildtakt:** In N.I.N.A. dauert ein Bild 3,5 bis 8 s (Belichtung, Download, Auswertung, Fokusfahrt). Was die Bewegung beschreibt, gilt deshalb je Sekunde: die Drift, ihre Obergrenze, die Vorhersage und die Beschleunigungsgrenze. Je Vergleich bzw. je Bild bleiben die Ruheschwelle (3″, Seeing-Zittern zwischen zwei Bildern), die Sprungschwelle (6″, etwa ½° an einer Schraube) und der Zuschlag von 0,5″ je Bild Alter der Referenz. Der Fehler der Driftschätzung kommt vom Seeing-Zittern der Proben und wächst mit der Zahl der Bilder, nicht mit den Sekunden. Ein Zuschlag je Sekunde hätte bei 8 s je Bild die Sprungschwelle angehoben: Ein Sprung von 8″ (≈ 0,7°) wurde dann im automatischen Ablauf nur in 1 von 5 Läufen erkannt statt in 5 von 5.
  - **Anlernen aus dem Stand:** Solange die Drift nicht geschätzt ist, ist der Rest der rohe Versatz. Bei 8 s je Bild und 0,75″/s sind das zwischen zwei Bildern derselben Fokusseite 12″, mehr als die Sprungschwelle: Die Drift wurde nie gelernt, 97 % der Bilder wurden verworfen. In der Anlaufphase (erste 5 Schätzungen) darf eine Probe deshalb zusätzlich so viel Versatz enthalten, wie eine Drift an der Obergrenze in der Zeit über 3,5 s je Bild hinaus erzeugt. Bei 3,5 s je Bild ist dieser Zusatz null.
  - **Die Drift ändert sich nur langsam:** Nach den ersten 5 Schätzungen darf sie sich nur so schnell ändern, wie das Feld mit 0,0245″/s² beschleunigt (`maxDriftAccel`). Bei 3,5 s je Bild sind das 0,3″ pro Bild und Bild; die erlaubte Änderung je Bild wächst mit dem Quadrat des Bildabstands, den der Wackelschutz aus den Aufnahmezeiten misst. Eine Montierung beschleunigt das Feld viel langsamer: periodischer Fehler ±20″ über 288 s mit höchstens 0,0095″/s², eine Polausrichtungsdrift gar nicht. Eine langsam gedrehte Schraube etwa zehnmal schneller (5° am Hauptspiegel in 60 s: bis 0,09″/s²). Ohne die Grenze lernt die Driftverfolgung eine solche Drehung in drei Bildern als Drift, und die Messung startet nicht neu. Die ersten 5 Schätzungen sind frei, damit eine Montierung, die von Anfang an driftet, sofort gelernt wird. Eine feste Grenze je Bild wäre bei längerem Bildtakt zu streng: Schon bei 5 s je Bild verwarf sie bei ±20″ über 200 s mehr als die Hälfte der Bilder.
  - Test (`experiments/drift_stability.mjs`, synthetische Sternpositionen, 10 min, 3,5 s pro Bild):
    - Stetige Drift bis 0,75″/s: höchstens 2 % der Bilder verworfen, kein Neustart. Vorher: ab 0,3″/s viele verworfene Bilder; bei 0,5″/s 69 % verworfen und 18 Neustarts in 10 min.
    - Periodischer Fehler ±20″ über 288 s: 1 % verworfen, kein Neustart (vorher: 20 % und 4 Neustarts). ±20″ über 200 s und ±10″ über 120 s: höchstens 2 %.
    - ±20″ über 120 s beschleunigt das Feld um 0,67″ pro Bild und Bild, mehr als die Grenze erlaubt: 77 % verworfen und 7 Neustarts in 10 min im automatischen Ablauf, 46 % und 11 Neustarts im manuellen (ohne die Beschleunigungsgrenze 19 % bzw. 4 %, ohne Driftverfolgung 76 % bzw. 54 %). Das ist der Preis der Grenze.
    - Drift ab 1″/s oder ±40″ über 120 s: weiterhin nicht nutzbar (über der Grenze von 3″ pro Bild).
    - Eine um 1° gedrehte Schraube (11″) wird genau einmal erkannt, auch bei Drift oder periodischem Fehler.
    - Bei 5 und 8 s je Bild (`dt=5`, `dt=8`): Drift bis 0,75″/s höchstens 4 % verworfen (vorher bei 8 s im automatischen Ablauf 93 bis 97 %). Eine 1°-Drehung mit 0,5″/s Drift wird bei 8 s in 5 von 5 Läufen erkannt (vorher 0 von 5). PE ±20″ über 288 s bei 8 s: 15 % im automatischen, 4 % im manuellen Ablauf (vorher 19 % bzw. 4 %). Langsame Drehungen werden bei 5 bis 8 s auch ohne die Beschleunigungsgrenze erkannt, weil das Feld je Bild über die Ruheschwelle läuft.
    - Gerendert bei 8 s je Bild (`experiments/stability_stress.mjs cadence=8`, je 3 Läufe): Bei Drift 0,5″/s + PE ±20″ + Gefummel werden nach der Berührung 29 bis 35 % der Bilder verworfen statt 94 bis 100 %, und der nötige Neustart kommt in jedem Lauf. Ohne Drift bleibt alles gleich; C# und JS entscheiden gleich. Bei 3,5 s je Bild sind alle 36 gerenderten Läufe Bild für Bild identisch mit dem Stand davor.
    - Grenze bei langem Bildtakt: Schnellere periodische Fehler (±20″ über 200 s, ±10″ über 120 s) verfolgt sie bei 8 s je Bild nicht (60 bis 80 % verworfen, vorher ebenso). Das liegt nicht am Seeing (ohne Seeing-Zittern 79 %), sondern an der Verzögerung der Schätzung: Der Median der letzten 5 Proben hinkt bei 8 s je Bild etwa 30 s hinterher, und der Vorhersagefehler je Vergleich wächst mit dem Quadrat des Bildabstands über die Ruheschwelle von 3″.
    - Eine langsam und ohne Wackeln gedrehte Schraube (40″ in 40 s, 55″ in 60 s; auch mit Drift oder periodischem Fehler) startet die Messung in 39 von 40 Läufen neu (manchmal zweimal: während und nach der Drehung), ohne die Beschleunigungsgrenze in 14 von 40.
  - Stresstest mit gerenderten Bildern (`experiments/stability_stress.mjs`: Raytrace und Seeing, echte Auswertung, dieselben Pixel auch durch den C#-Kern; die Montierungsdrift dreht dort die Sternrichtungen, damit jeder Donut Schatten und Größe seines aktuellen Feldorts trägt; 16 Szenarien mit groben Händen wie Drehen mit Spiel, Nachkriechen, Gefummel, Vierteldrehung, Wind und Wolke, je 3 Läufe, die kritischen je 11):
    - Langsames Drehen am Fangspiegel (3° in 40 s) startet die Messung jetzt in 11 von 11 Läufen neu, ohne Altbilder im Fenster. Vorher waren es 2 (manuell) bzw. 7 (automatisch) von 11, mit Altbildern bis 74 s nach dem Loslassen und Fehlern bis 0,70 Toleranzen.
    - Am Hauptspiegel (5° in 60 s) in 6 bzw. 7 von 11 (vorher 0); der größte Fehler sinkt im Median von 0,5 auf 0,4 Toleranzen, im schlechtesten Lauf bleibt er bei 0,6 bis 0,7.
    - Alle anderen Szenarien bleiben gleich. Ein Bild hinter einer Wolke löst keinen unnötigen Neustart mehr aus.
    - C# und JS entscheiden in allen 6.598 Bildern gleich.
  - **Grenze:** Eine Drehung, die das Feld langsamer als etwa 3″ pro Bild bewegt (bei 3,5 s je Bild unter 0,8″/s, also z. B. 1° am Hauptspiegel langsamer als in 13 s), sieht der Wackelschutz grundsätzlich nicht, mit und ohne Driftverfolgung: Jedes Bild ist für sich ruhig. Das Messfenster (20 Bilder) mischt dann bis zu etwa 70 s lang den alten und den neuen Zustand. Abhilfe: zügig drehen oder „Ich habe gedreht“ drücken.
  - **„Ich habe gedreht“:** Der Knopf startet ein neues Messfenster und vergisst alle Referenzen, wie nach einem erkannten Sprung. Die gelernte Drift bleibt als Startwert der Vorhersage, denn die Montierung driftet weiter. Aus den nächsten drei Bildern wird sie neu gelernt, ohne Beschleunigungsgrenze. Bis dahin gilt auch ein Versatz als ruhig, der zu gar keiner Drift passt, denn die behaltene Drift kann falsch sein: eine langsame Drehung, die als Drift gelernt wurde, oder ein periodischer Fehler, der inzwischen weitergelaufen ist. Start vergisst alles. Test (`experiments/turned_button.mjs`, synthetische Sternpositionen, 10 Läufe; verworfene Bilder in den 60 s nach dem Druck):
    - Drehung um 1° bei 0,5 bis 0,75″/s Drift: 0 % bei 3,5, 5 und 8 s je Bild. Vergisst der Druck die Drift (bis 0.2.1; das war der Knopf in Touch 'N' Stars, dem N.I.N.A.-Panel war der Knopf abhandengekommen), kostet das bis 19 % bei 3,5 s und 36 bis 38 % bei 8 s.
    - Nach einer langsamen Drehung, die als Drift gelernt wurde, so wenig wie beim Vergessen: 0 % ohne Drift, 1 bis 11 % mit Drift oder periodischem Fehler bei 3,5 s. Bei 8 s mit periodischem Fehler 36 bis 38 %, die bekannte Grenze bei langem Bildtakt. Die Drift zu behalten, ohne neu zu lernen, kostete bei 3,5 s 2 bis 32 % und bei 8 s mit periodischem Fehler 75 %: Die behaltene Drift passte nicht mehr, jede neue Stichprobe wurde verworfen, und die Drift wurde nie neu gelernt.
    - Ohne Knopfdruck ändert sich nichts (`drift_stability.mjs` bei 3,5, 5 und 8 s je Bild identisch). C# und JS entscheiden in 10.200 synthetischen Bildern mit Knopfdruck gleich.
- **Verschmieren:**
  - Ein Wackler verbreitert die Kanten aller Donuts in dieselbe Richtung. Gemessen wird der feldweite Median des cos 2φ/sin 2φ-Anteils der Kantenbreite.
  - Ruhig ≈ 0,05 px, angefasst ≈ 0,7 px. Die Schwelle liegt 0,3 px über der eigenen Grundlinie.
  - Randbreite oder Rand-rms allein taugen nicht: Die Halbwertskante bleibt bei symmetrischem Wackeln an ihrem Platz, und der robuste Randfit schneidet verschmierte Stücke wie Vignettierung ab.
- **Ablauf:**
  - Ein bewegtes Bild gilt als „wackelt“ und wird verworfen.
  - Danach braucht es 2 ruhige Bilder.
  - Steht das Feld dann mehr als 6″ neben der Lage vor der Störung, wurde ein Spiegel bewegt: Das Messfenster startet neu.
  - Vergleichsbild ist nur ein Bild mit mindestens 5 Sternen. Ein Bild hinter einer Wolke kann nicht verglichen werden; sonst fände der Vergleich nach der Störung keinen Versatz und startete unnötig neu.
  - 1° an einer Hauptspiegelschraube verschiebt das Feld bei f/3,75 um etwa 10″.

### Fokusseite aus dem Bild (`holeSlope`, `readFocusSide`, `focusOrientation` in `core/fieldfit.js`)
Der Schatten des Fangspiegels wandert mit der Feldposition: Parallaxe σ·ρ·G·q. Die Koma (K·q) wechselt dagegen das Vorzeichen mit der Fokusseite nicht. Der lineare Anteil der Lochversätze eines Bildes, h = A·q + d mit A = σρG + K, ändert sich deshalb
- zwischen zwei Bildern derselben Seite um (ρ − ρᵣ)·G,
- zwischen Bildern auf verschiedenen Seiten um (ρ + ρᵣ)·G.

Projiziert auf G ergibt das je Referenzbild einen Wert nahe −1 (gleiche Seite) oder +1 (andere Seite). Das gilt bei jedem Defokus, ohne das absolute Vorzeichen zu kennen. Das Plugin nutzt das auf zwei Arten:
- **Ohne Fokussierer** (`ReadSide`): Der Nutzer dreht selbst durch den Fokus. Jedes Bild wird mit den letzten benutzten Bildern verglichen und notfalls mit der anderen Seite verbucht; der Knopf „Andere Fokusseite“ entfällt. Unklare Bilder (während des Drehens, zu wenige Donuts) werden übersprungen. Ohne Komakorrektor hängt der Koma-Term auch vom Defokus ab: Dann werden nur Bilder mit ähnlicher Donut-Größe (Faktor 1,35) verglichen, und bleibt die Lesung unentschieden, gilt die Seite vom Knopf.
- **Vorzeichenprüfung:** Sobald beide Seiten im Fenster sind, wird G frei mitgefittet. Zeigt ⟨G_fit, G⟩/|G|² ≈ −1, trugen alle Bilder die falsche Seite: zuerst nach innen defokussiert, oder „steigende Schritte = rausfahren“ ist beim Fokussierer falsch eingestellt. Das hätte das Vorzeichen des Bildfeld-Tilts und damit die Drehrichtung am Fangspiegel umgekehrt. Die Sitzung dreht das Fenster um (`FocusSign`) und meldet es.

Simulator (`experiments/focus_side.mjs`, 2 Seeds, Referenz 3 Bilder bei +1,5 mm, je 10 Einzelbilder bei ±0,8…2,5 mm):

| | richtig | unentschieden | falsch | Vorzeichenprüfung |
|---|---|---|---|---|
| f/5 und f/3,75 mit Korrektor (auch 1,5 mm Back-Focus-Fehler) | 80 / 80 | 0 | 0 | 16 / 16 |
| f/5 ohne Korrektor | 6 / 20 | 14 | 0 | 4 / 4 |
| f/3,75 ohne Korrektor | 4 / 20 | 16 | 0 | 4 / 4 |

Mit Korrektor liegt der Wert bei ±1,0 mit einer Streuung von 0,05; auf den Fixture-Bildern des C#-Ports bei ±1,00 ± 0,03.

### Mess-Assistent (`core/advisor.js`)
Tipps mit fester ID, Parametern und Text auf Deutsch oder Englisch. Alle Größen misst die Auswertung selbst.

| Prüfung | Kriterium | Empfehlung |
|---|---|---|
| Donut-Größe | Radius ≥ max(15 px, 6× Seeing-FWHM) | weiter defokussieren, mit Zielwert in mm |
| Überlappung, Beschnitt | > 35 % der Blobs unbrauchbar oder < 15 Donuts | weniger defokussieren |
| unnötig groß | Radius > 2,5× Mindestradius | Zielwert in mm |
| Messmodus | eine Seite | andere Fokusseite oder zweiter Abstand; mit Kalibrierung: Fangspiegel nach „Neu vermessen“ |
| Ring-Signal | S/N pro Pixel der helleren Donuts (75 %-Quantil) < 4 | länger belichten, mit Zielwert in s |
| Sättigung | > 5 % der Donuts | kürzer belichten oder Gain senken |
| Belichtungszeit | < 2 s | mindestens 2 s |
| Sternfeld | < 15 brauchbare Donuts trotz guter Größe und Belichtung | sternreicheres Feld |

Ausgewertet werden Rohdaten; die Bildstreckung spielt keine Rolle.

## 6. Simulator (`core/optics.js`, `core/render.js`, `core/turbulence.js`)

- **Raytracer:**
  - Parabolspiegel mit Kippung um einen Drehpunkt hinter dem Spiegel, elliptischer Fangspiegel mit Offset und Kippung um einen Drehpunkt im Halter
  - Spinne mit vier Streben, Vignettierung durch Fangspiegelrand und Okularauszug
  - Sensor mit Kippung, Dezentrierung und Drehung
- **Komakorrektor:**
  - Er zieht die Aberrationen des perfekt justierten Systems an derselben Sensorposition ab.
  - Bei einem Abstandsfehler bleibt ein Bruchteil stehen: angenommen −3 % Koma und +12 % Wölbung pro mm, als Extremfall 10 % und 50 %. Die echten Werte hängen vom Korrektor ab.
- **Seeing:**
  - von-Kármán-Phasenschirme (äußere Skala 25 m): Bodenschicht 60 % mit 3 m/s (windstill 0,7 m/s), Höhenschicht 40 % in 8 km mit 20 m/s, optional Tubusseeing
  - Die Strahlen werden in 10–40 Zeitschritten je Belichtung abgelenkt.
  - Bei 200 mm und 2″ (r₀ ≈ 5 cm) wirkt die Luft dreifach:

  | Effekt | Theorie | Simulator | sichtbar als |
  |---|---|---|---|
  | ganzer Donut zittert (Tip/Tilt) | ≈ 0,57″ rms je Achse | 0,58″ | Hin- und Herspringen |
  | Rand verformt sich (Neigung kleiner Pupillenbereiche) | – | 0,64″ rms | ausgefranster, wabernder Rand |
  | Helligkeit im Donut brodelt (Szintillation aus der Höhenschicht) | σ_I bis ≈ 0,5–0,8 momentan | ≈ 0,5 momentan, 10 % in 0,1 s, 2 % in 2 s | wandernde helle und dunkle Flecken |

  - **Subharmonische (Lane et al.):** Sie ergänzen die großen Skalen, die das Bildzittern tragen.
  - **Feiner Schirm für 1–4 cm:** Er ist unterhalb der Fresnel-Skala des defokussierten Bildes (≈ 1,2 cm) gedämpft.
  - **Szintillation:** Licht aus der Höhenschicht kommt um h·α versetzt am Spiegel an, also gilt I = 1/det(1 + h·∂α/∂p). Während einer Belichtung mittelt sich das mit √(Fleckgröße/Weg).
  - **Seeingstärke:** schwankt log-normal (±15 %, 40 s).
  - **Montierungszittern:** 0,35″.
  - **Anfassen:** etwa 8″ Wackeln, solange die Hand am Teleskop ist, danach gedämpftes Ausschwingen über 1,2 s.
- **Kamera:**
  - Photonenrauschen, Ausleserauschen, Himmelshintergrund, 16 bit.
  - Sterne V = 6,5–11,5 aus einer realistischen Helligkeitsverteilung.
  - Die Messbilder der Demo sind 3×3 gebinnt; die Lupe zeigt Live-Belichtungen von 0,1 s in voller Auflösung.

## 7. Ergebnisse (8″ f/3,75, APS-C, 2″ Seeing)

Zufällige Dejustage bis 0,6 mrad am Hauptspiegel und 1 mrad am Fangspiegel. Messzeit inklusive 1,5 s pro Bild für Download und Fokussierer. Angegeben sind Median / 90 %-Quantil des Messfehlers.

### Defokus, Belichtung, Bedingungen (`budget_mc.mjs`, beide Seiten, 60 s, je 6 Läufe)
| Bedingung | Fehler C [mm] | Fehler T [mrad] |
|---|---|---|
| ±1,5 mm, 2 s, Wind 3 m/s | 0,016 / 0,028 | 0,09 / 0,26 |
| ±1,0 mm, 2 s | 0,012 / 0,026 | 0,10 / 0,14 |
| ±2,5 mm, 2 s (Donuts unnötig groß, Radius 44 px) | 0,017 / 0,029 | 0,13 / 0,18 |
| ±1,5 mm, 1 s | 0,020 / 0,026 | 0,12 / 0,16 |
| ±1,5 mm, 4 s | 0,021 / 0,027 | 0,08 / 0,10 |
| windstill (0,7 m/s), 2 s | 0,020 / 0,021 | 0,09 / 0,13 |
| windstill, 4 s | 0,018 / 0,026 | 0,09 / 0,14 |
| windstill + Tubusseeing (r₀ 0,12 m, fast stehend) | 0,023 / 0,035 | 0,13 / 0,16 |
| Kamera 2 mm zu weit vom Korrektor | 0,019 / 0,027 | 0,10 / 0,14 |
| Korrektor-Extremfall (10 % Koma, 50 % Wölbung) | 0,019 / 0,033 | 0,13 / 0,24 |

- **Seeing:** 2″ Seeing begrenzt nicht. Mit beiden Seiten liegen die Fehler 6–10× unter den Toleranzen (C 0,18 mm, T 0,64 mrad), auch windstill, mit Tubusseeing und mit Korrektor-Abstandsfehler. Gemessen wird die Form der Donuts, nicht ihre Position, und jedes Bild hat einen eigenen Fokus-Offset.
- **Defokus:** Ein Donut-Radius von etwa 15–30 px ist günstig. Größere Donuts kosten beim Tilt etwa das 1,5-Fache: Weniger Sterne bleiben frei von Überlappung, mehr werden vignettiert, die Ringe sind schwächer.
- **Belichtung:** Bei fester Messzeit sind 1, 2 und 4 s fast gleichwertig; 4 s sind beim Tilt etwas besser. Empfehlung: 2–4 s, nicht sättigen. Länger messen hilft mit etwa 1/√t; die adaptive Phase 1 nutzt das.

### Messplan (`one_side.mjs`, 60 s, je 6 Läufe, ohne Kalibrierung)
Ohne Kalibrierung, d. h. mit der reinen Modellreferenz für den Schatten:

| Messplan | Fehler C [mm] | Fehler T [mrad] |
|---|---|---|
| beide Seiten (±1,5 mm) | 0,013 / 0,024 | 0,08 / 0,09 |
| beide Seiten, Fangspiegel-Offset im Modell 1 mm falsch | 0,011 / 0,023 | 0,07 / 0,20 |
| eine Seite, zwei Abstände (+1,0 / +2,0 mm) | 0,055 / 0,070 | 0,13 / 0,30 |
| eine Seite, ein Abstand (+1,5 mm) | 0,020 / 0,034 | 0,29 / 0,37 |
| eine Seite, ein Abstand (−1,5 mm) | 0,021 / 0,027 | 0,33 / 0,62 |
| **eine Seite, ein Abstand, Modell 1 mm falsch** | **0,116 / 0,132** | 0,29 / 0,43 |

- Mit beiden Seiten ist die Messung unabhängig vom Fangspiegel-Offset im Modell.
- Ein einzelner Abstand reicht für den Hauptspiegel nur, wenn das Modell stimmt. Ein falscher Fangspiegel-Offset kostet sonst rund zwei Drittel der Toleranz; die Kalibrierung aus Phase 1 behebt das (Tabelle 7.3).
- Der Tilt aus einer Seite ist 3–4× schlechter als mit beiden Seiten und verfälscht (Abschnitt 3).

### Automatischer Ablauf (`two_phase.mjs`, je 12 Läufe, RMS-Fehler)
Je Lauf: Phase 1 bis zur Genauigkeitsgrenze, dann „Empfehlung drehen“ mit ±20 % Handfehler (Wackeln und Feldsprung). Danach 3 ruhige Bilder auf einer Seite (das, was man beim Drehen live sieht), dann 4 Bilder auf der anderen Seite.

| | Modell exakt | Fangspiegel-Offset im Modell 1 mm falsch |
|---|---|---|
| Phase 1, Bilder bis zum Ende (Median) | 17 | 18 |
| Phase 1: C / T | 0,018 mm / 0,21 mrad | 0,015 mm / 0,21 mrad |
| eine Seite, 3 Bilder, **kalibriert**: C | 0,043 mm | **0,038 mm** |
| eine Seite, 3 Bilder, nur Modellreferenz: C | 0,047 mm | **0,143 mm** |
| eine Seite: T (angezeigter Fehler) | 0,57 (0,60) mrad | 0,52 (0,61) mrad |
| nach dem Nachmessen der anderen Seite: C / T | 0,017 mm / 0,21 mrad | 0,024 mm / 0,23 mrad |
| Drehung erkannt, Messung neu gestartet | 12 von 12 | 12 von 12 |

- **Hauptspiegel live von einer Seite:** Mit Kalibrierung bleibt C auch bei falschem Modell bei rund einem Viertel der Toleranz. Ohne Kalibrierung sind es fast 80 %.
- **Fangspiegel:** Von einer Seite liegt T bei knapp der Toleranz. Die angezeigten Fehlerbalken sind jetzt ehrlich. Sobald die andere Seite wieder dabei ist, stimmt T wieder auf rund ein Drittel der Toleranz.
- **Wackelschutz:** Pro Drehung fielen 3 Bilder weg (2 × „wackelt“, 1 × „warte auf Ruhe“), einmal nur 2.

## 8. Anbindung an N.I.N.A. und Touch 'N' Stars

- **Plugin:** N.I.N.A. 3.2 (.NET 8). Der Messkern in C# (`nina/src/CollimationNewt.Core`) ist ein Port von `core/` und wird gegen Testbilder aus der JS-Referenz geprüft (`experiments/09_export_fixtures.mjs`).
- **Rechenzeit (C#, 6 Threads):** Die Donut-Analyse rechnet Pixeldurchläufe und Donuts parallel, mit bitgleichem Ergebnis wie seriell. Je Bild:

  | Bildgröße | Donuts | vorher | jetzt |
  |---|---|---|---|
  | 1562×1044 | 44 | 122 ms, 142 MB | 27 ms, 35 MB |
  | 3124×2088 | 174 | 0,34 s | 0,08 s |
  | 6248×4176 | 711 | 1,4 s | 0,27 s |

  Feldfits, Wackelschutz und Assistent brauchen zusammen unter 1 ms.
- **Farbkameras (seit v0.2.4):** N.I.N.A. gibt dem Plugin die Rohpixel und debayert nur das Bild, das es anzeigt. Im Rohbild einer Farbkamera unterscheiden sich benachbarte Pixel durch ihren Filter. Die Auswertung hält dieses Muster für Rauschen (kein Stern wird gefunden) oder für Sterne, und der Wackelschutz findet das Sternfeld von Bild zu Bild nicht wieder. Das Binning der Kamera kann das Muster erhalten: ZWO fasst Pixel gleicher Farbe zusammen, damit sich das gebinnte Bild noch debayern lässt, solange „Mono-Bin“ aus ist.
  - Bei einer Farbkamera (Sensortyp nicht monochrom, oder Bilder, die N.I.N.A. als Bayer-Mosaik kennzeichnet) liest das Plugin deshalb mit 1×1 aus und mittelt selbst je 2×2 Pixel (bei den Einstellungen 3×3 und 4×4 je 4×4; `SoftwareBinning` im C#-Kern). Jeder gerade Block enthält Rot, Grün und Blau im Verhältnis 1 : 2 : 1, unabhängig von Anordnung (RGGB, GRBG, …) und Versatz. Ein Block mit einem übersteuerten Pixel bleibt übersteuert.
  - Simuliert mit `experiments/colour_camera.mjs` (200/640 f/3,2, IMX571 RGGB, 1,2 mm Defokus, 2 s, je 12 Bilder, Teleskop in Ruhe; angenommener Anteil am Signal eines Monopixels hinter dem roten, grünen und blauen Filter: Stern 0,23/0,42/0,27, Himmel 0,27/0,42/0,23):

    | Kamera und Binning | Donuts je Bild | Nicht verwendete Bilder (von 12) |
    |---|---|---|
    | Mono, 2×2 | 34–42 | 0 (2 Sternfelder) |
    | Farbe, Kamera bint gleiche Farben (Mosaik bleibt) | 34–43 | 11 und 12 (2 Sternfelder) |
    | Farbe, 1×1 und 2×2-Mittel (das Plugin) | 20–31 | 0, 1, 8, 2, 0, 0 (6 Sternfelder) |

    Ein Farbbild enthält weniger messbare Donuts: Die Filter lassen etwa ein Drittel des Lichts durch, und das Auslesen mit 1×1 bringt in jedes gemittelte Pixel das Ausleserauschen von vier Pixeln, wie es auch das digitale Binning einer CMOS-Kamera tut (der Simulator rechnet die Zeilen mit Kamera-Binning mit einem Auslesen je 2×2-Block, was sie etwas begünstigt). Im Sternfeld mit 8 nicht verwendeten Bildern wurde das Feld in 4 Bildern nicht wiedergefunden. Mit demselben Licht und demselben 1×1-Auslesen, aber ohne Mosaik (`cell1sp`) ergibt dieses Feld ebenfalls 8 und das andere 2: Der Rest ist Signal-Rausch-Verhältnis, nicht das Farbmuster. Mit 4 s Belichtung wurden alle 12 Bilder verwendet; mit Farbkamera sind 3–4 s die sicherere Wahl.
  - In C# an einem Testbild (`SoftwareBinningTests`): mit Mosaik 0 statt 46 Donuts, nach dem Mitteln 46.
  - In N.I.N.A. 3.2 (dessen File Camera, simulierte RGGB-Bilder 3000×2000 mit 1×1, Einstellungen wie in der Tabelle): 56–75 Sterne und 14–20 Donuts je Bild, 17 von 21 Bildern im Messfenster, Defokus aus der Donutgröße +1,18 mm (wahr +1,20 mm). Die File Camera meldet auch bei Bayer-Bildern einen Monosensor; das Plugin stellt dann nach dem ersten Mosaikbild auf 1×1 um. N.I.N.A.s eigene Anzeige dieser Bilder braucht das Bayer-Muster im Profil (bei „Auto“ schlägt sie bei dieser Kamera fehl). Den Weg über den Sensortyp, den echte Farbkameras nehmen, decken die Unit-Tests und das Review ab, nicht dieser Lauf.
  - Den Schritt gibt es nur im Plugin; die JS-Demo simuliert Monokameras.
- **Eigene HTTP-Schnittstelle (Port 1890):** JSON, Server-Sent Events, Vorschaubild, Steuerbefehle. Touch 'N' Stars bindet Fremd-Plugins nur über Seiten im eigenen Repo an. Vorbild ist Perihelion mit eigenem Port.
- **Advanced API (ninaAPI):**
  - Sie hat keine Erweiterungsschnittstelle: Ihr Webserver legt die Module beim Start fest, und Anbindungen anderer Plugins sind fest eingebaut.
  - Ereignisse lassen sich aber per Reflection über die öffentliche statische Methode `WebSocketV2.SendEvent` an alle verbundenen Clients schicken.
  - `SendAndAddEvent` speichert jedes Ereignis in einer unbegrenzten Liste und ist für ein Ereignis pro Bild ungeeignet.
  - Live-Ergebnisse gehen deshalb zusätzlich über die Advanced API raus, Befehle bleiben auf dem eigenen Port.
- **PINS (Linux-Fork von N.I.N.A., headless):**
  - PINS ersetzt WPF durch eine eigene Kompatibilitätsschicht. Ein für Windows gebautes Plugin lädt dort nicht, weil `PresentationFramework` und `PresentationCore` fehlen. PINS fängt das ab und läuft weiter.
  - Eine eigene `net10.0`-Variante gegen die PINS-Bibliotheken (ohne XAML, wie ninaAPI) lief im Test im PINS-Rootfs-Container durch:
    - Das Plugin lädt, und die HTTP-Schnittstelle samt SSE und Vorschaubild funktioniert.
    - Die Ereignisse kommen über den WebSocket der Advanced API an.
    - Gemessen wurde auf Bildern der Simulator-Kamera.
    - Der automatische Ablauf lief mit dem INDI-Fokussierer-Simulator. Der Fokussierer stand danach wieder an der Startposition.
    - Das PINS-Log hatte keine Fehlerzeile.
  - Für diese Variante müssen 8 Zeichenaufrufe der WPF-Oberfläche (Farben, Geometrien) bedingt kompiliert werden.

## 9. Grenzen und nächste Schritte

1. **Echte Daten:** intra/extra-Serien (FITS) am eigenen Newton, vor und nach einer bewusst verstellten Schraube. Damit lassen sich Koma-Konstante, Vignettierung, Schattenform und die Schwellen des Wackelschutzes prüfen.
2. **Langsame, nicht-turbulente Störungen** (Warmluftfahne, Spiegel-Grenzschicht, mechanisches Nachgeben) mitteln sich nicht heraus. Die Streuung der Einzelmessungen sollte sichtbar sein, und bei Drift ohne Schraubendrehung sollte das Plugin warnen.
3. **Echter Komakorrektor:** eigener Restastigmatismus und eigene Koma, eventuell verkippt.
4. **Fangspiegelhalter:** Die reale Schattenform ist nicht kreisförmig. Das betrifft vor allem H und die einseitige Messung; die Kalibrierung fängt einen konstanten Anteil ab.
5. **Wackelschutz an echten Montierungen:** ohne Guiding (periodischer Fehler), bei Wind und beim Dithern. Die Schwellen sind Parameter (`STABILITY_DEFAULTS`).
6. **Kamera-Orientierung und Drehsinn** per Kalibrierdrehung lernen statt eingeben. Eine Schraube z. B. 30° drehen: Die Feldverschiebung liefert Orientierung, Vorzeichen und Empfindlichkeit.

## Reproduzieren

| Skript | Inhalt |
|---|---|
| `experiments/gallery.mjs` | Beispiel-Donuts im Feld (PNG): kurze/lange Belichtung, Korrektor-Abstand |
| `experiments/budget_mc.mjs`, `budget_summary.mjs` | Defokus, Belichtung, Wind, Tubusseeing, Korrektor (Tabelle 7.1) |
| `experiments/one_side.mjs` | Messpläne (Tabelle 7.2) |
| `experiments/two_phase.mjs` | automatischer Ablauf mit Wackelschutz und Kalibrierung (Tabelle 7.3) |
| `experiments/drift_stability.mjs` | Wackelschutz bei Drift, periodischem Fehler und langsam gedrehten Schrauben (synthetische Sternpositionen) |
| `experiments/turned_button.mjs` | was „Ich habe gedreht“ mit der gelernten Drift macht: vergessen, behalten oder behalten und neu lernen (synthetische Sternpositionen) |
| `experiments/stability_stress.mjs` | Stresstest des Wackelschutzes mit gerenderten Bildern und groben Händen; mit `cs=1` laufen dieselben Pixel durch den C#-Kern (`experiments/stress_harness`) |
| `experiments/focus_side.mjs` | Fokusseite aus dem Bild und Vorzeichenprüfung (Abschnitt 5) |
| `experiments/colour_camera.mjs` | Farbkamera (RGGB) gegen Mono, mit und ohne 2×2-Mittel (Abschnitt 8) |
| `experiments/09_export_fixtures.mjs` | Testbilder und Referenzergebnisse für die C#-Tests |

Die Skripte schreiben nach `results/` (nicht versioniert).
