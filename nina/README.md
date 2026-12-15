# N.I.N.A. plugin “Newton-Kollimation”

**English** · [Deutsch](README.de.md)

Collimates a Newtonian (primary and secondary mirror) from defocused stars in the live image of the astro camera and shows the required screw turns in degrees – live, while you turn. For **N.I.N.A. 3.2** (stable, .NET 8).

> **Status: test version.** The measurement core is tested against the JavaScript reference. The plugin ran in N.I.N.A. 3.2 on Windows with simulators (camera, ASCOM focuser and mount), but not yet on a real telescope.

## Installation

**With automatic updates:** in N.I.N.A., enter the address `https://neutralenull.github.io/Newton-Star-Collimation-Aid/nina` under **Options → General → Plugin Repositories → +**, then **Plugins → Available → Newton-Kollimation → Install** and restart N.I.N.A. The repository serves the manifest of the latest release (`pages.yml`). N.I.N.A. shows new versions there with an update button.

**By hand:**
1. Download the ZIP `NewtonKollimation-X.Y.Z.zip` from the [Releases](https://github.com/NeutraleNull/Newton-Star-Collimation-Aid/releases).
2. Extract the contents to `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Newton-Kollimation\`.
3. Restart N.I.N.A. In the Imaging tab, the ring icon to the left of “Info” shows the dock panel **Newton Collimation**.

Every CI build is also available as an artifact (Actions → CI → “Newton-Kollimation-ci-…”).

Test guide for beta testers (what to check, what to send back): [TESTING.md](TESTING.md).

## Setup (Plugins → Newton-Kollimation)

- **Optics come from N.I.N.A.:** focal length and f-ratio from the profile (Telescope), pixel size from the camera driver. Every value can be overridden (0 = N.I.N.A. value). If the profile holds the system focal length with reducer/corrector, the **corrector factor** (e.g. 0.95 or 1.15) converts back to the mirror. A few percent accuracy is enough: errors change only the size of the correction, not the target point. The panel shows the values used with their source and warns when defaults are used.
- **Geometry:** secondary minor axis, distance secondary–focus (along the focuser), tube and focuser radius, coma corrector yes/no, camera rotation.
- **Screws:** radius, thread pitch, position of screw A (primary) or 1 (secondary) in degrees from the focuser, direction of turn. The position is **not standardised**: primary seen from behind, + = clockwise; secondary seen from the front, + = counter-clockwise; 0° = towards the focuser. Set it so that the labels in the panel match your own telescope. The mirror drawings in the panel show the focuser as a ▼ mark “Focuser” on the dashed ring.
- **Focuser:** direction (“increasing steps = move out”).
- **Binning for the measurement:** 1×1 to 4×4 (default 2×2, the setting the measurement was studied with in simulation). 1×1 needs four times the memory and computing time; 3×3 and 4×4 need more defocus, which the measurement assistant suggests. If the camera does not offer the chosen binning, the plugin uses the next smaller one and says so. The optics line in the panel shows the binning in use.
  - **Colour cameras** are always read 1×1, and the plugin averages 2×2 pixels itself (4×4 for the settings 3×3 and 4×4). Each such block holds red, green and blue in the same proportion, so the colour pattern of the Bayer matrix disappears. The camera's own binning can keep that pattern (ZWO does unless “mono bin” is on), and the analysis would take it for noise and stars. Reading 1×1 makes each download take longer.
- **HTTP interface** on/off and port (default 1890); changes apply immediately.
- **Language:** panel, options page, status lines and tips follow the language of N.I.N.A. (Options → General → Language): German if it is German, otherwise English; numbers with a decimal comma or point respectively.

## Usage

1. Slew to a rich star field (Milky Way, open cluster), focus.
2. Choose a workflow and press **Start** in the dock panel. Every start begins a new measurement; the calibrated shadow reference is kept. If a mount is connected that is not tracking, the plugin asks whether it should switch tracking on (Yes: switch on and start, No: do not start). When started via the HTTP interface, the start is refused instead.
   - **Automatic (measure → adjust)**, the default, needs a connected focuser. The current position counts as focus zero.
     - *Probing:*
       - The focuser first moves half the autofocus step size from the N.I.N.A. profile away from focus and doubles it until donuts are measurable.
       - From the measured donut size the plugin learns how much defocus one step causes. The step size from the driver serves only as a first estimate.
       - If the donuts are too small or too large, the workflow applies the assistant's defocus suggestion itself in phase 1.
     - *Phase 1 – Measure:* The focuser alternates between +defocus and −defocus (the side with fewer usable frames first). The phase ends as soon as both sides have at least 4 frames and C and T are known to a quarter of their tolerance, at the latest when the measurement window is full (10 frames per side). After 48 frames without a measurement from both sides the run stops, the focuser returns to focus, and the banner says why. The progress display estimates the required number of frames from the current errors. During this phase the **shadow reference is calibrated** (note in the panel).
     - *Phase 2 – Adjust:* The focuser stays on the start side (extrafocal). Every screw turn quickly shows a new result: measured on one side, with the calibrated shadow reference. If the telescope is steady for 3 frames, the other focus side is measured again (“telescope calm: measuring the other focus side again”), because the field tilt can only be roughly determined from one side. When both sides are complete the focuser rests; every 30 frames it measures the other side anew in one go. At the next shake the focuser returns immediately.
     - **“Measure again”** restarts phase 1 (same distance, same side); so does a new defocus (field or assistant).
   - **Manual (I move the focuser):** You move the focuser; the plugin reads the position relative to focus zero. “Other focus side” mirrors the position through focus.
   - **Without a focuser:** You defocus by hand. After 3 frames the banner tells you to turn through focus to the other side. The plugin detects the change itself from the image (parallax of the secondary shadow, see `docs/method.md`); no button is needed. Without a coma corrector the detection is less reliable: there the “Other focus side” button is still available.
   - **Swapped sides:** If you defocused inwards instead of outwards first, or the focuser moves inwards with increasing steps, the two-sided measurement detects this, continues with the correct calculation and reports it (with a focuser: check the option “increasing steps = move out”).
3. Turn the screws as shown. The **shake protection** watches out:
   - Frames in which the telescope shakes (star field shifted or edges smeared in a common direction) are discarded: “Telescope shaking – frame discarded (…)”, then “waiting to settle (n/2)”, then “Telescope steady”.
   - If, after settling, the star field is more than 6″ away from where it was before (a screw was turned), the measurement window restarts automatically: “Movement detected – measurement restarted”. You do not need to confirm anything, just turn and wait.
   - A field that wanders slowly (unguided mount, polar alignment error, periodic error of a harmonic drive) is followed, up to about 0.75″ per second, at 3.5 as well as 8 s per frame; only sudden jumps count as a turn. A fast periodic error (period below about 4 min) is followed less well at long frame intervals. The speed of the drift may only change slowly, as with a mount.
   - Limit: a screw turned very slowly (a few degrees over a minute) looks like drift. So turn the screws briskly; after a very slow turn, above all at the primary, press **“I turned a screw”**. The button starts a new measurement window; the learnt drift of the mount is kept and checked against the next frames, so a drifting mount costs no frames.
4. The **measurement assistant** says whether to move further in or out, expose longer or shorter, or (manual) change the focus side; “Apply” sets the suggestion.

**The panel** shows only what is needed while adjusting:
- **Top:** the four steps (Prepare, Measure, Adjust, Confirm) and below them **a banner** that says what to do now:
  - **amber:** your turn (start, turn to the other focus side, turn screws),
  - **grey:** don't touch, the plugin is measuring (with progress),
  - **green:** done, both mirrors within tolerance.
- Below, in small print: frame number, what is happening right now (exposing, focuser moving, analysing) and the state of the shake protection.
- **Primary and secondary side by side:** each with “✓ Within tolerance” or the deviation as a multiple of the tolerance (e.g. “0.62 mm · 1.4× tolerance”), plus tilt plate (focuser mark) and screw list (degrees, direction, uncertainty).
- **Assistant:** only the tips that need action.
- **“Details”** (collapsed): preview with donut fits, axis offset C and field tilt T with tolerance, residual coma of the corrector, field curvature, measurement mode, optics values and all tips.

## HTTP interface (Touch 'N' Stars, tablet, browser)

A small server of its own on port **1890** (no dependencies and no URL reservation, with CORS, can be switched off). On the first start the Windows firewall may ask for permission.

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/collimation/info` | Name, plugin and API version (`apiVersion` 2) |
| GET | `/api/collimation/status?lang=de\|en` | last measurement result (JSON); texts in `lang`, without it in the plugin language |
| GET | `/api/collimation/events?lang=de\|en` | Server-Sent Events, a `result` per frame and on start/stop (same content as `status`) |
| GET | `/api/collimation/preview.png` | Preview with donut fits |
| GET / POST | `/api/collimation/settings` | `defocusMM`, `exposureSeconds`, `workflow` (0 automatic, 1 manual; the old name `focusPlan` is still accepted and reported), `binning`, `manualDefocusMM`, `focalLengthOverride`, `fRatioOverride`, `pixelSizeOverride` (0 = N.I.N.A.), `correctorFactor` |
| POST | `/api/collimation/start`, `stop`, `reset`, `flip` | Control the measurement; `reset` = “I turned a screw”: discards the measurement window, keeps the learnt drift (otherwise the shake protection detects turns itself); `flip` only has an effect in the manual workflow |
| POST | `/api/collimation/remeasure` | “Measure again”: restart phase 1 of the automatic workflow |
| POST | `/api/collimation/tip/{index}` | Apply the assistant's suggestion |

Important fields in `status`:

| Field | Content |
|---|---|
| `comaFreePointMM {u,v,eu,ev,length}`, `toleranceMM` | Axis offset C (primary) and tolerance |
| `focalPlaneTiltMrad {u,v,eu,ev,length}`, `toleranceMrad` | Field tilt T (secondary) |
| `measMode`, `calibrationUsed` | `both` / `two` / `single`; whether the one-sided measurement used the calibrated shadow reference |
| `corrector {residualComa, residualComaErr, cornerDefocusUm}` | Residual coma of the corrector, field curvature |
| `optics {focalLengthMM, fRatio, apertureMM, pixelSizeUm, …Source, usesDefaults}` | Optics values used and their source |
| `stats {donuts, blobs, saturated, medianRadiusPx, ringSNR, edgeWidthPx, edgeSmearPx}` | Image statistics (edge width and common smear for the shake protection) |
| `stability {state, settled, needed, shiftArcsec, reason, reset, accepted, recentReset}` | `state` = `stable`/`disturbed`/`settling`; `reason` = `shift`/`smear`/`null`; `reset` = restarted in this frame, `recentReset` = in the last frames |
| `workflow {mode, phase, progress {done,total}, refining, calibrated, calErr, distanceMM, home, failure}` | `mode` = `auto`/`manual`; `phase` = `measure`/`adjust`/`null`; `progress` only in phase 1; `failure` = `donuts`/`shake` if phase 1 gave up, else `null` |
| `advice.primary[]`, `advice.secondary[]` | `{label, deg, errDeg, turns, mm, quiet}` |
| `tips[]` | `{index, id, area, level, params, text, actionLabel}`; `id` stable (e.g. `focus.tooSmall`, `meas.singleCal`), `params` preformatted in `lang` (plus `outwards` as a boolean), `area` stays the German code (`Fokus`, `Messung`, `Belichtung`, `Sternfeld`, `Seeing`), `actionLabel` = button text or `null` |

### Advanced API and message broker

- **N.I.N.A. Advanced API** ([ninaAPI](https://github.com/christian-photo/ninaAPI)): If that plugin is installed and its server is active, Newton-Kollimation sends the WebSocket event `NEWTON-COLLIMATION-RESULT` for each analysed frame (via `/v2/socket`, like the Advanced API's own events: `Response = {Event, FrameNo, Running, FocusMM, MeasMode, ComaFreePointMM, AxisOffsetMM, ToleranceMM, FieldTiltMrad, FieldTiltLengthMrad, ToleranceMrad, Stability, StabilityReason, MeasurementRestarted, Workflow, Phase, Refining, Calibrated, PrimaryDeg[], SecondaryDeg[], PrimaryLabels[], SecondaryLabels[]}`).
  - Connected via reflection, without a dependency: `ninaAPI.WebService.V2.WebSocketV2.SendEvent(HttpResponse)` with `ninaAPI.Utility.HttpResponse { Type = "Socket", Response = Hashtable }`; `IsAvailable` is queried first. Not `SendAndAddEvent` (that appends every event to an unbounded history).
  - At most one event per frame, never two in flight at the same time, outside the UI thread. Any error is logged once and switches the bridge off; without the Advanced API nothing happens (new search once per minute).
  - **Checked:** type and member names against the source code (main, as of 2026-11-28). **Not checked:** with the Advanced API running in N.I.N.A.
- **N.I.N.A. message broker** (`IMessageBroker`, NINA.Plugin 3.2): the same compact result (without `Event`) under the topic `NewtonCollimation_Result`, if N.I.N.A. provides the broker (optional MEF import). Not checked in N.I.N.A.

## Development

| Project | Contents |
|---|---|
| `src/CollimationNewt.Core` | Measurement core without N.I.N.A. dependency (net8.0): optics model, donut analysis (incl. edge width), field models, solver (incl. shadow calibration), shake protection (`Stability/`), assistant (DE/EN), `CollimationSession`, `CollimationWorkflow`, resolution of the optics values, HTTP server with routes and status JSON (`Http/`) |
| `src/CollimationNewt.Plugin` | Plugin (net8.0-windows, WPF): manifest, dock panel with measurement loop, texts DE/EN (`Strings.cs`), settings per profile, HTTP server binding, Advanced API bridge and message broker (`Api/`) |
| `tests/CollimationNewt.Core.Tests` | xUnit: cross-check against the JS reference, edge cases, optics values |
| `touch-n-stars/` | Plugin page for Touch 'N' Stars, see [touch-n-stars/README.md](touch-n-stars/README.md) |

Build (Linux or Windows, .NET 10 SDK; thanks to `EnableWindowsTargeting`, WPF also compiles on Linux). The output goes to `dist/Newton-Kollimation/` – only the plugin's own assemblies:

```bash
dotnet build -c Release
```

On Windows, install directly into N.I.N.A.:

```bash
dotnet build -c Release -p:InstallToNina=true
```

Tests – first generate the test images from the JS reference (about 15 s), then test:

```bash
node ../experiments/09_export_fixtures.mjs
```

```bash
dotnet test -c Release
```

The tests check (77 tests):

- the optics model (C, H, T, parallax and Jacobian matrix identical to JS);
- the measurement pipeline for all three measurement plans against the JS results (`measure()` from `core/session.js`): same donut count, C to 0.01 mm, T to 0.03 mrad, eC and eT to 5 %, C within tolerance of the truth;
- the shake protection (steady sequence, smeared frame, field jump with restart, field shift with missing/extra stars, real images with a shifted field, drift, slowly turned screw, calm periodic error, frame with too few stars);
- the shadow calibration (synthetic and with both focus sides of the test images, then one-sided calibrated within tolerance);
- the workflow (alternating in phase 1, adaptive end, phase 2 with re-measuring, Measure again, new distance);
- the assistant (stable IDs, DE/EN with decimal comma or point, `meas.singleCal`, rounding like JS `toFixed`);
- edge cases (empty sky, frame in focus, flat background, saturation), screw conversion, optics values;
- HTTP parser and responses, and the server over a real loopback connection (`?lang=en`, `remeasure`, `workflow`/`focusPlan`, tips, SSE per language).

Releases are built by `.github/workflows/release.yml`: push a tag `vX.Y.Z` or start the workflow with a version. The version is set via `-p:Version=X.Y.Z`; the release contains the ZIP and `manifest.json` for the [N.I.N.A. plugin directory](https://github.com/isbeorn/nina.plugin.manifests) (metadata from `Properties/AssemblyInfo.cs`).

For N.I.N.A. 3.3 (nightly, .NET 10): set `NinaPackageVersion` in `Directory.Build.props` to `3.3.0.1060-nightly` and enter `net10.0-windows` in the plugin project.

## Open items

- **Test with real hardware on Windows:** measurement loop with a real camera and focuser (both phases, re-measuring, return to focus), firewall permission for port 1890. Checked with simulators: dock panel and options page in English and German, measurement loop, automatic workflow with an ASCOM focuser, side detection without a focuser, tracking prompt, and installation and update via the project's own plugin repository (also from the published address and release).
- **Validation on real data:** intra-/extrafocal FITS series from your own Newtonian (see `../docs/method.md`); check the shake protection thresholds (3″/6″, 0.3 px) on real mounts.
- **Focuser backlash** during automatic alternating: if needed, always approach from the same direction.
- Learn **camera orientation and direction of turn** from a calibration turn instead of entering them.
- Check the **Advanced API and message broker** with N.I.N.A. running (event arrives, no error in the log).
- **Security:** The HTTP interface has no authentication – anyone on the LAN (including a web page in a browser on the LAN) can start a measurement and move the focuser. If needed, add an origin check or a token; otherwise switch the interface off when it is not needed.
