using System.Reflection;
using System.Runtime.InteropServices;

// Plugin manifest (read by NINA's PluginBase). The GUID must never change.
[assembly: Guid("a86c552b-dfda-4815-90ae-9ce74eec4a08")]
[assembly: AssemblyTitle("Newton-Kollimation")]
[assembly: AssemblyDescription("Collimates Newtonian telescopes (primary and secondary mirror) from defocused stars in the live image.")]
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
// Shown in N.I.N.A.'s plugin list (markdown); English for the international audience, the panel itself is English or German.
[assembly: AssemblyMetadata("LongDescription", @"Measures from inside- and/or outside-focus donuts across the whole field:

- the coma-free point (primary mirror),
- the tilt of the image plane (secondary mirror or camera),
- the residual coma and field curvature of the coma corrector (camera spacing).

From these it works out screw turns in degrees for the primary and secondary mirror, updated live.

- With a focuser, the plugin moves to both sides of focus by itself; without one, it reads the focus side from the image.
- Shake protection discards frames while the screws are being turned and measures again afterwards.
- A measurement assistant suggests defocus and exposure.
- An HTTP interface allows control from a tablet (e.g. Touch 'N' Stars).

The panel follows N.I.N.A.'s language (English or German).

**Test version:** please send feedback through the issues in the repository.")]
