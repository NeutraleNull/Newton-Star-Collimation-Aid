# Testing Newton-Kollimation (beta)

**English** · [Deutsch](TESTEN.md)

Thanks for trying it out! The plugin is an **early test build**. The measurement is checked by simulation. The plugin ran stably in the Linux fork PINS and in N.I.N.A. 3.2 on Windows, but there only in a virtual machine with simulators (camera, ASCOM focuser and mount). It has **never** run with a real camera, focuser and mount. That is exactly what you should check.

## Requirements
- N.I.N.A. **3.2** on Windows
- A Newtonian with a coma corrector (it also works without one, but is less accurate)
- Optionally a motorised focuser. Without one, you focus yourself.

## Installation
Easiest via N.I.N.A. itself; then new test versions arrive automatically:
1. **Options → General → Plugin Repositories → +** and enter `https://neutralenull.github.io/Newton-Star-Collimation-Aid/nina`.
2. **Plugins → Available → Newton-Kollimation → Install**, then restart N.I.N.A.

By hand also works: close N.I.N.A. and extract the contents of `NewtonKollimation-…zip` (four files) to `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Newton-Kollimation\`. The folder does not exist yet, just create it. Then start N.I.N.A.

## Step 1: Does everything start? (without a telescope, 5 minutes)
This is the most important part. Please report each item briefly with “ok” or “problem”:

- [ ] N.I.N.A. starts without an error message.
- [ ] Under **Plugins → Installed** you see “Newton-Kollimation”.
- [ ] The plugin's options page opens and shows focal length, f-ratio and pixel size with their source.
- [ ] In the **Imaging** tab, the ring icon to the left of “Info” shows the dock panel “Newton Collimation”. It shows the tilt plates with the marker “Focuser”.
- [ ] With N.I.N.A.'s **simulator camera**: **Start** in the panel → frames are captured, **Stop** ends it. N.I.N.A. stays usable meanwhile.
  - Do not expect meaningful measurement values here, the simulator camera delivers no donuts.
- [ ] Does the panel follow N.I.N.A.'s language (German if N.I.N.A. is set to German, otherwise English)?
- [ ] Optional: open `http://localhost:1890/api/collimation/status` in a browser. A JSON text comes back. The first time, the Windows firewall may ask.

If N.I.N.A. crashes or freezes, that is the most important finding of all. Please report it right away, with the log (see below).

## Step 2: Under the sky (if step 1 works)
1. Slew to a rich star field (Milky Way, open cluster) and focus.
2. Press **Start** in the panel.
   - With a focuser it runs **automatically**: first the focuser works its way to a suitable donut size, starting from half the autofocus step size from the profile. Then phase 1 alternates intra/extra until the measurement is accurate enough (about 1 minute). After that the focuser stays put for adjusting.
   - Of interest: does the probing find the donuts? How many steps does it take? Is the autofocus step size in your profile sensible?
   - Without a focuser, move out about 1–2 mm yourself. After 3 frames the banner says “turn through focus to the other side”. Of interest: does the plugin detect the change without a button? How long does it take?
   - If the mount is connected but tracking is off, the plugin asks at start. Please try it once: does “Yes” switch tracking on? Does “No” cancel?
3. Follow the screw displays.
   - The image shakes while you turn. The plugin discards these frames, detects the turn itself and measures again. You do not need to confirm anything.
   - If you turned very slowly, press “I turned a screw”. Of interest: are frames lost afterwards although the mount only drifts?
   - Goal: primary and secondary both show “✓ Within tolerance”, and the banner at the top turns green (“Done”).
   - The banner always says what to do right now: amber = your turn, grey = don't touch, green = done.
   - Best adjust the secondary after “Measure again”.
   - Do not “centre the dot” by eye: the secondary offset shifts the shadow even with perfect collimation. At f/3.75 a centred dot would give about 4 times the tolerance.
4. Of interest to us:
   - Does the display converge when you follow the recommendations?
   - Are the direction of turn and the screw labels right? The position of screw A or 1 relative to the focuser can be set in the options.
   - What does a star in focus look like afterwards?

## What to send back
- Which items from step 1 were ok and which were not
- **N.I.N.A. log** of the session: `%LOCALAPPDATA%\NINA\Logs\` (the newest file); it has one line per frame with what the analysis found and what the shake protection decided
- Screenshots of the panel, for problems also of the options page
- Telescope (aperture, focal length, corrector), camera (mono or colour) and binning, focuser
- Optional, for the analysis: a few intrafocal and extrafocal FITS images (2–4 s each, ±1–2 mm)

## Known limitations
- Only checked in simulation. Real data are the next step.
- The interface on port 1890 has no login: anyone on the local network can start a measurement and move the focuser. If needed, switch it off in the options.
- The camera orientation and the direction of turn of the screws must be set correctly in the options. There is no automatic calibration yet.
