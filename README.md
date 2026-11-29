# Newtonian collimation on the stars

**English** · [Deutsch](README.de.md)

Collimates a Newtonian telescope, **primary and secondary mirror**, from the defocused stars in your astro camera's live image, and tells you which screw to turn by how many degrees. It is a plugin for [N.I.N.A.](https://nighttime-imaging.eu/) and can also be used from a tablet via [Touch 'N' Stars](https://github.com/Touch-N-Stars/Touch-N-Stars).

<p align="center">
  <img src="docs/images/nina-panel-adjust.png" width="640" alt="The Newton Collimation panel in N.I.N.A.: an amber banner says to turn the screws, below it the star field and, for primary and secondary mirror, the tilt with the degrees and direction for every screw">
</p>

> **Status: test version.** The physics, the measurement and its accuracy have been studied in simulation. The N.I.N.A. plugin has run in N.I.N.A. 3.2 on Windows with simulators (camera, ASCOM focuser and mount) and in the Linux fork PINS, but **not yet on a real telescope**. That is what we are looking for testers for.

## Quick start: install the plugin in N.I.N.A.

You need N.I.N.A. 3.2 on Windows. No programming required.

### Option 1: through N.I.N.A., with automatic updates (recommended)

1. In N.I.N.A., open **Options → General**. At the bottom right, under **Plugin Repositories**, click **+**.
2. Enter this address and confirm with **OK**:

   ```text
   https://neutralenull.github.io/Newton-Star-Collimation-Aid/nina
   ```

   <img src="docs/images/nina-add-repository.png" width="640" alt="N.I.N.A. Options, General: the dialog 'Enter Plugin Repository URL' with the address filled in, below it the Plugin Repositories list with its + button">

3. Open **Plugins → Available**, select **Newton-Kollimation** in the list and click **Install** at the top right.

   <img src="docs/images/nina-plugin-available.png" width="640" alt="N.I.N.A. Plugins, Available: Newton-Kollimation selected in the list, with version 0.1.0, the download address of the release and the Install button">

4. Restart N.I.N.A.

New test versions then show up by themselves at the top of **Plugins → Available**, with an **Update** button. Restart N.I.N.A. afterwards.

### Option 2: by hand

1. Under [Releases](https://github.com/NeutraleNull/Newton-Star-Collimation-Aid/releases), download `NewtonKollimation-….zip` from the newest version.
2. Close N.I.N.A.
3. In Explorer, type `%LOCALAPPDATA%\NINA\Plugins\3.0.0` into the address bar, create a folder `Newton-Kollimation` there and copy the contents of the ZIP (4 files) into it.
4. Start N.I.N.A. To update, copy the new files over the old ones the same way.

### First measurement

1. **Plugins → Installed → Newton-Kollimation:** check focal length, focal ratio and pixel size, whether you use a coma corrector, and where the collimation screws sit.

   <img src="docs/images/nina-options.png" width="640" alt="The plugin's options page under Plugins, Installed: focal length, focal ratio and pixel size with their source, secondary and tube dimensions, coma corrector, position and pitch of the screws">

2. **Imaging** tab: the **ring icon left of "Info"** in the toolbar at the top shows the "Newton Collimation" panel.
3. Point at a rich star field, focus, press **Start**. If the mount is not tracking, the plugin asks whether it should switch tracking on.
4. Follow the **banner** at the top of the panel:

   <img src="docs/images/nina-banner-states.png" width="640" alt="The three banner colours: grey 'Don't touch: the focuser measures both sides of focus.', amber 'Turn the screws as listed, then let go.', green 'Done: primary and secondary are within tolerance.'">

   - **amber:** your turn, for example turn screws, or (without a focuser) turn through focus to the other side,
   - **grey:** hands off, the plugin is measuring,
   - **green:** done, both mirrors are within tolerance.

   Below the mirror drawings, every screw is listed with its direction and how far to turn it.

The panel follows N.I.N.A.'s language (English or German). What feedback we need and how to send it is in **[nina/TESTING.md](nina/TESTING.md)**. Bugs and ideas are welcome as [issues](https://github.com/NeutraleNull/Newton-Star-Collimation-Aid/issues).

## What is measured

From many donuts across the whole field (inside and/or outside focus):

| Quantity | Meaning | Adjusted with |
|---|---|---|
| **C**, coma-free point | where the primary mirror's axis meets the sensor (with a coma corrector: constant coma across the field) | primary screws A/B/C |
| **T**, focal-plane tilt | tilt of the image plane against the sensor (donut size changes across the field) | secondary screws 1/2/3 (or camera) |
| residual coma, field curvature | camera not at the coma corrector's working distance | spacer rings |

For an 8″ f/3.75 in 2″ seeing, the measurement errors after about one minute are around 0.02 mm (C) and 0.1 mrad (T), well below the imaging tolerances (0.18 mm / 0.64 mrad).

- **Two phases:**
  - First the focuser moves inside and outside focus by itself and measures both sides.
  - Then it stays on one side while you adjust. The one-sided measurement uses the shadow reference calibrated in phase 1.
- **Shake protection:**
  - Frames in which the telescope shakes (smeared donuts, jumping field) are discarded. Measuring resumes once everything is calm.
  - If the field has jumped afterwards, a mirror was moved and the measurement restarts by itself.
- **Measurement assistant:** suggests the focus position (further in or out, other side of focus) and exposure, in English and German.

Method, physics and all simulation results: **[docs/method.md](docs/method.md)**.

## Try it

- **Web demo** (simulator plus the real analysis, in the browser): **https://neutralenull.github.io/Newton-Star-Collimation-Aid/** (source: `demo/`). It simulates a miscollimated Newtonian and shows what the plugin would measure and advise. Run it locally from the repository root:

  ```bash
  python3 -m http.server 8000
  ```

  and open `http://localhost:8000/demo/`.

  <img src="docs/images/demo.png" width="800" alt="Web demo: simulated star field with the coma-free point and tilt arrow, the measured axis offset C and focal-plane tilt T, the measurement assistant and the workflow">

  <img src="docs/images/demo-mirrors.png" width="800" alt="Web demo: primary and secondary mirror seen from behind and from the front, with arrows on the screws and the degrees to turn each one">

- **N.I.N.A. plugin:** see the [quick start](#quick-start-install-the-plugin-in-nina). Operation and settings in detail: **[nina/README.md](nina/README.md)**.
- **Touch 'N' Stars:** a plugin page to build into Touch 'N' Stars: **[nina/touch-n-stars/README.md](nina/touch-n-stars/README.md)**.

## Repository layout

| Folder | Contents |
|---|---|
| `core/` | Reference implementation in JavaScript (ES modules, no dependencies, Node and browser). **Measurement:** donut analysis, field models, solver, measurement session (`session.js`), workflow (`workflow.js`), shake protection, measurement assistant. **Simulator:** ray tracer of a miscollimated Newtonian including coma corrector, physical seeing, image rendering |
| `demo/` | Web demo for GitHub Pages: simulator plus the real measurement in the browser (uses `core/`) |
| `experiments/` | Simulation studies behind the numbers in `docs/method.md`, export of the test frames for the C# tests |
| `nina/` | N.I.N.A. plugin (C#): measurement core (port of `core/`), plugin, tests, Touch 'N' Stars page |
| `docs/` | Method, simulator and results, screenshots |
| `.github/` | CI, automatic releases, Pages deployment |

## Development

Requirements: Node 22, .NET 10 SDK (also builds on Linux). Create the test frames that the C# core has to reproduce from the JavaScript reference:

```bash
node experiments/09_export_fixtures.mjs
```

Build and test:

```bash
cd nina && dotnet build -c Release && dotnet test -c Release
```

Experiments write to `results/` (not versioned), for example:

```bash
node experiments/gallery.mjs
```

```bash
node experiments/two_phase.mjs trials=4
```

Which script produces which table is listed at the end of [docs/method.md](docs/method.md).

## Automation (GitHub Actions)

| Workflow | Trigger | Result |
|---|---|---|
| `ci.yml` | every push / pull request | JS checks, test frames, build, tests; the plugin as a build artifact to try out |
| `release.yml` | push a tag `vX.Y.Z` **or** start "Release" with a version in the Actions tab | build with version number, tests, GitHub release with plugin ZIP and `manifest.json`; 0.x versions as pre-release. Then starts `pages.yml` |
| `pages.yml` | changes to `demo/` or `core/` on `main`, every release | web demo and the N.I.N.A. plugin repository `nina/plugins/manifests` (manifest of the newest release) on GitHub Pages (once: Settings → Pages → Source "GitHub Actions") |

Start a release:

```bash
git tag v0.1.0 && git push origin v0.1.0
```

## Open points

- Trials on a real telescope and validation with real inside/outside-focus FITS series.
- Listing in the official N.I.N.A. plugin repository ([isbeorn/nina.plugin.manifests](https://github.com/isbeorn/nina.plugin.manifests)) once testing looks good. Every release's `manifest.json` already has the right format.

## Licence

[GNU General Public License v3.0](LICENSE).
