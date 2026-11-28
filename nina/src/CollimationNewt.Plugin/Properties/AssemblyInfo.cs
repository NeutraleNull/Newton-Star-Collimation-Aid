using System.Reflection;
using System.Runtime.InteropServices;

// Plugin manifest (read by NINA's PluginBase). The GUID must never change.
[assembly: Guid("a86c552b-dfda-4815-90ae-9ce74eec4a08")]
[assembly: AssemblyTitle("Newton-Kollimation")]
[assembly: AssemblyDescription("Kollimation von Newton-Teleskopen (Haupt- und Fangspiegel) anhand defokussierter Sterne im Live-Bild.")]
[assembly: AssemblyCompany("NeutraleNull")]
[assembly: AssemblyProduct("Newton-Kollimation")]
[assembly: AssemblyCopyright("Copyright © 2026 NeutraleNull, GPL-3.0")]
// AssemblyVersion / FileVersion come from the MSBuild property Version (release: -p:Version=x.y.z)
[assembly: ComVisible(false)]
[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.9001")]
[assembly: AssemblyMetadata("License", "GPL-3.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.gnu.org/licenses/gpl-3.0.html")]
[assembly: AssemblyMetadata("Repository", "https://github.com/NeutraleNull/Newton-Star-Collimation-Aid")]
[assembly: AssemblyMetadata("Homepage", "https://neutralenull.github.io/Newton-Star-Collimation-Aid/")]
[assembly: AssemblyMetadata("Tags", "Collimation,Newtonian,Kollimation,Donut")]
[assembly: AssemblyMetadata("LongDescription", @"Misst aus intra- und/oder extrafokalen Donuts im ganzen Bildfeld:

- den komafreien Punkt (Hauptspiegel),
- die Kippung der Bildebene (Fangspiegel bzw. Kamera),
- die Restkoma und Bildfeldwölbung des Komakorrektors (Kamera-Abstand).

Daraus berechnet es Schraubendrehungen in Grad für Haupt- und Fangspiegel, live aktualisiert.

- Mit Fokussierer fährt das Plugin beide Fokusseiten selbst an, ohne Fokussierer erkennt es die Fokusseite am Bild.
- Ein Wackelschutz verwirft Bilder, während an den Schrauben gedreht wird, und misst danach neu.
- Ein Mess-Assistent empfiehlt Defokus und Belichtung.
- Eine HTTP-Schnittstelle erlaubt die Bedienung vom Tablet (z. B. Touch 'N' Stars).

**Testversion:** Rückmeldungen bitte über die Issues im Repository.")]
