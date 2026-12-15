# Method and validation

**English** · [Deutsch](methode.md)

How collimation is measured from defocused stars, what the workflow in the plugin looks like and how accurate it is. All numbers come from the simulation (`core/`, `experiments/`); the method has not yet been tested on real data.

## Summary

- **Primary mirror:** With a coma corrector (CC), a misaligned primary gives a coma that is constant across the whole field. The hole in the donut is offset in the same direction inside and outside focus. This gives the coma-free point **C**.
- **Secondary mirror:** It shows up as a **focal-plane tilt** (T): the donuts grow larger towards one side of the field. A tilted camera produces the same pattern; with the “Image field” target, the secondary compensates both.
- **Corrector spacing:** If the camera is not at the working distance of the CC, a residual coma remains that grows towards the edge. It is fitted as well, does not bias C and is shown as a diagnostic.
- **Accuracy:** 8″ f/3.75, APS-C, 2″ seeing. With both focus sides, after about one minute C is at roughly 0.02 mm and T at roughly 0.1–0.2 mrad. The tolerances are 0.18 mm and 0.64 mrad.
- **Workflow:**
  - Phase 1 automatically measures both focus sides until the measurement is accurate enough.
  - Phase 2 keeps the focuser still while you adjust. In calm periods the other side is automatically taken in again.
  - The shake protection discards frames while the telescope is still swinging after being touched, and restarts the measurement by itself after a screw turn.

## 1. Physics

Exact ray tracer, 200/1000 mm, secondary 58 mm, focus 230 mm off the tube axis. Change of the measured quantities per 1 mrad of tilt:

| Tilt 1 mrad | coma-free point C | shadow point H | focal-plane tilt T |
|---|---|---|---|
| Primary (per axis) | 1.02 mm | 2.05 mm | ≈ 0 |
| Secondary about x (focuser axis) | 0.23 mm | 0.18 mm | 0.77 mrad |
| Secondary about y | 0.43 mm | 0.39 mm | 1.57 mrad |
| Camera/focuser | 0 | 0 | 1.00 mrad |

- **C** is moved almost only by the primary. An axis offset of 0.8 mm shifts the hole in the donut by 5.7 µm relative to the rim.
- **T** comes only from the secondary or from a tilted camera. The field curvature of the primary is centred on its vertex and practically does not tilt the focal plane.
- **H** is the field point at which the secondary shadow sits centred in the donut. Through parallax, the shadow moves with the field position, and its sign flips between intra and extra. H also depends on the offset and the holder of the secondary, though.
- **“Shadow centred” is not a criterion:**
  - Even a perfectly collimated Newtonian does not have the shadow centred at the image centre, because the secondary offset shifts it.
    - f/5 (offset 2.9 mm): H lies 3.8 mm from the sensor centre; at the centre the shadow is offset by 2.9 % of the donut radius.
    - f/3.75 (offset 4.7 mm): H lies 6.6 mm from it, offset 4.7 %.
  - Centring the shadow at f/3.75 throws the primary off by about 0.8 mm of axis offset, roughly 4 times the tolerance.
  - The analysis therefore uses only the part of the hole offset that points the same way inside and outside focus (coma). Offset, holder and parallax flip sign.
- **Screws:**
  - 1 mrad at the primary corresponds to up to 22° of screw turn (M6 at r = 70 mm).
  - 1 mrad at the secondary corresponds to up to 4.5° (M4 at r = 10 mm).
  - The display is therefore in degrees.
- **Tolerances:**
  - Designed for 2″ seeing: an aberration may broaden a star by at most ⅓ of the FWHM.
  - C: coma with a CC has the tangential length 3C/(16N²). T: defocus in the sensor corner.
  - f/5: 0.43 mm / 1.1 mrad. f/3.75: 0.18 mm / 0.64 mrad. At f/3.75, 0.18 mm is only about 5° of screw turn at the primary.

## 2. Measurement per donut (`core/analysis.js`)

1. **Outer rim (image of the primary mirror edge):** Fourier rim model `r(φ) = R + a₂cos2φ + b₂sin2φ`. With a CC, a decentred primary produces astigmatism that is linear in the field; a circle fit to a partly usable elliptical rim would otherwise bias the radius.
2. **Vignetting:** At the edge of the field, the secondary clips the donuts along a chord. These rim points always lie inside the true rim and are removed iteratively, together with an angular guard zone. Without this step, vignetting mimics a shadow parallax twice as large.
3. **Hole (secondary shadow):** robust circle fit.
4. **Edge width:** 20–80 % of the ring brightness per direction, with its cos 2φ/sin 2φ component. It is used by the shake protection.
5. **Result per donut:** position q, radius R and hole offset h = hole − rim.

## 3. Field models and measurement modes (`core/fieldfit.js`, `core/session.js`)

**Hole offset:** `h = σ·(R/a)·(G·q + g₀) + β·k·q + c₀`, σ = ±1 for extra/intra.
- In the code (`core/fieldfit.js`, `FieldFit.cs`) the symbols have names: σ `side`, R/a the donut scale, G `parallax`, g₀ `shadowOffset`, K `comaGradient`, c₀ `comaOffset`, d₀ (one side) `combinedOffset`.
- The σ-odd part is the shadow parallax: **H = −G⁻¹g₀**.
- The σ-even constant part is the coma: **C = c₀/k** with `k = 1.02 · 3(1−ε²)/(16N²)`. The factor 3 instead of 2 arises because a circle fit to the coma-distorted rim sees 3·C_s. The 1.02 is the simulator calibration; the value is stable over 0.5–4″ seeing and 1–2.5 mm defocus.
- The radial gradient β is the residual coma of a CC at the wrong spacing.
  - Without this term, a spacing error biases C by up to 0.2 mm, at f/3.75 the whole tolerance.
  - With the term, β is measured (+2 mm spacing error → β = −0.055) and shown as “residual coma”. Which sign means “too close” depends on the corrector.
- Without a CC, the coma is a linear field with a free matrix K.

**Donut size:** `σ·R·2N = focus_frame + s·q + κ·|q|²`.
- This gives **T = −s** and the field curvature κ, shown as the focus offset in the sensor corner.
- Each frame has its own focus offset. This absorbs focus drift and seeing fluctuations and gives the actual distance from focus.

**Measurement modes** (the analysis detects them by itself):

| Mode | Frames | Primary C | Secondary T |
|---|---|---|---|
| `both` | both focus sides | direct | direct |
| `two` | one side, two distances | parallax scales with R, coma does not → separable | about 2× less certain |
| `single` | one side, one distance | needs a shadow reference (model or calibration) | systematically biased, see below |

- **Shadow reference (`calibrateOneSide`):**
  - With a single distance, only `d₀ = σρ̄g₀ + c₀` can be measured. The analysis then needs the position of the shadow from the optical model.
  - If the model is wrong (secondary offset, holder), C comes out wrong. With a 1 mm offset error that is two thirds of the tolerance and more.
  - As soon as both sides are measured, the model predicts d₀ for the measured mirror state. The difference from the measured d₀ on the side used later is the model error.
  - To first order it stays constant while the screws are turned, and it then corrects the one-sided measurement.
- **Tilt from one side (`ONE_SIDE_T_SYS`):**
  - Changes in donut size that do not flip sign with the focus side (vignetting, shadow position) only cancel between intra and extra. They depend on the mirror state.
  - Measured: 0.5–0.6 mrad rms, with a displayed fit error of 0.25 mrad. A jackknife over the frames does not detect this, and a constant correction does not help.
  - In this mode, T therefore gets 0.35 mrad per component as a systematic error. With both sides the error bars are honest: error/error bar = 0.75.

## 4. From the measured quantities to the screws (`core/solver.js`)

- **Model:** linear in the four control variables (2× primary, 2× secondary), optionally 2× camera tilt. The Jacobian is computed numerically from the ray tracer and needs only the telescope data.
- **“Image field” target (default):** C → sensor centre, T → 0. The secondary also compensates a camera tilt.
- **“Mechanics” target:** additionally estimates the camera tilt via H. In the simulation this is too inaccurate even in good seeing (secondary error 0.9 mrad).
- **Separating the camera tilt cleanly:** measure T at 0° and 180° camera rotation. Then `T_camera = (T₀ + T₁₈₀)/2`, `T_telescope = (T₀ − T₁₈₀)/2`.
- **From tilt to screw travel:** The plane through the three support points gives Δz per screw. The values are sum-free, the focus stays. The turning angle follows from the thread pitch.
  - The position of the screws relative to the focuser is not standardised and is therefore adjustable: screw A or screw 1, in degrees from the focuser.
- **Uncertainty:** Each screw gets ±degrees from the covariance. A turn within its own error appears as “≈ 0° within noise”.

## 5. Workflow in the plugin

### Two phases (`core/workflow.js`)
1. **Measure:**
   - The focuser alternates between +d and −d. The measurement runs until |eC| and |eT| are below a quarter of the tolerance, with at least 4 and at most 12 frames per side, but never more than the measurement window holds (20 frames, so 10 per side).
   - It always ends: after 48 frames, dropped and unusable ones included, it goes on with what was measured. If there is no measurement from both sides by then, the run stops, the focuser returns to focus, and the plugin says why (too few usable donuts, or the star field did not stand still).
   - The measurement error falls as 1/√(measuring time). In poor seeing, phase 1 therefore takes longer by itself.
   - Slow disturbances such as tube currents or a warm mirror do not average out this way.
   - The shadow reference is calibrated along the way.
2. **Adjust:**
   - While you turn, the focuser stays on the starting side. This gives fast feedback for the primary with a calibrated reference.
   - Once the telescope has been calm for 3 frames, the workflow takes in the other side again, and the secondary tilt becomes accurate again.
   - When both sides are complete (10 frames each) the focuser rests on the starting side. The frames of the other side are kept meanwhile; every 30 frames at rest it is measured anew in one go (two focuser moves per 40 frames; before, the focuser changed sides on every frame: 94 to 100 moves in 100 frames, now 7 to 11. Simulation, 4 runs with nobody touching the telescope: C off by 0.10 to 0.12 tolerances on average as before (0.06 to 0.17), T by 0.17 to 0.52 (0.12 to 0.49)). A very slow screw turn is invisible to the shake protection: without the renewal its effect would only ever show by half.
   - Touching the telescope sends the focuser back immediately.
   - “Measure again” restarts phase 1.

### Shake protection (`core/stability.js`)
Each frame is compared with the previous frame at the same focuser position. Intrafocal and extrafocal donut centres are up to 6″ apart, so the sides are not compared with each other.

- **Field shift:**
  - The measured quantity is the shift that most star pairs agree on: a vote over all pairs of the 25 brightest donuts. This is robust against large jumps and against missing stars.
  - Normal jitter between 2 s frames: ≈ 1″, rarely 2″. “Steady” means below 3″ away from where the field should be by now, plus 0.5″ per frame of reference age.
- **Drift:**
  - An unguided mount, a polar alignment error or the periodic error of the drive moves the field slowly. Its velocity (″/s) is the median of the shifts of the last 5 unsmeared frames, each divided by the time since its reference frame. Every comparison subtracts the drift expected since the reference: velocity times elapsed time. For this every frame carries its capture time (without one, 3.5 s per frame are assumed).
  - Single jumps (a turned screw) and wobbles do not count: only shifts within the jump threshold of the current prediction enter the estimate, and the median ignores outliers. At most 0.86″/s (3″ per frame at 3.5 s) is taken as drift; a faster steady motion is not a mount.
  - **Frame interval:** in N.I.N.A. a frame takes 3.5 to 8 s (exposure, download, analysis, focuser move). Whatever describes the motion is therefore per second: the drift, its upper limit, the prediction and the acceleration limit. Per comparison or per frame stay the steady threshold (3″, seeing jitter between two frames), the jump threshold (6″, about ½° at a screw) and the allowance of 0.5″ per frame of age of the reference. The error of the drift estimate comes from the seeing jitter of the samples and grows with the number of frames, not with the seconds. An allowance per second would have raised the jump threshold at 8 s per frame: a jump of 8″ (≈ 0.7°) was then detected in only 1 of 5 runs in the automatic workflow instead of 5 of 5.
  - **Learning from standstill:** while no drift has been estimated, the residual is the raw shift. At 8 s per frame and 0.75″/s that is 12″ between two frames of the same focus side, more than the jump threshold: the drift was never learnt and 97 % of the frames were dropped. During the start (first 5 estimates) a sample may therefore also contain the shift that a drift at the upper limit produces in the time beyond 3.5 s per frame. At 3.5 s per frame this addition is zero.
  - **The drift changes only slowly:** after the first 5 estimates it may change only as fast as a field accelerating at 0.0245″/s² (`maxDriftAccel`). At 3.5 s per frame that is 0.3″ per frame per frame; the change allowed per frame grows with the square of the frame interval, which the shake protection measures from the capture times. A mount accelerates the field much more slowly: periodic error ±20″ over 288 s by at most 0.0095″/s², polar-alignment drift not at all. A slowly turned screw does about ten times faster (5° at the primary in 60 s: up to 0.09″/s²). Without the limit the drift tracking learns such a turn as drift within three frames, and the measurement does not restart. The first 5 estimates are free, so that a mount drifting from the start is learnt at once. A fixed limit per frame would be too strict at longer frame intervals: already at 5 s per frame it dropped more than half of the frames with ±20″ over 200 s.
  - Test (`experiments/drift_stability.mjs`, synthetic star positions, 10 min, 3.5 s per frame):
    - Steady drift up to 0.75″/s: at most 2 % of the frames dropped, no restart. Before: from 0.3″/s on, many dropped frames; at 0.5″/s 69 % dropped and 18 restarts in 10 min.
    - Periodic error ±20″ over 288 s: 1 % dropped, no restart (before: 20 % and 4 restarts). ±20″ over 200 s and ±10″ over 120 s: at most 2 %.
    - ±20″ over 120 s accelerates the field by 0.67″ per frame per frame, more than the limit allows: 77 % dropped and 7 restarts in 10 min in the automatic workflow, 46 % and 11 restarts in the manual one (without the acceleration limit 19 % and 4 %, without drift tracking 76 % and 54 %). This is the price of the limit.
    - Drift of 1″/s and more, or ±40″ over 120 s: still not usable (beyond the 3″ per frame limit).
    - A screw turned by 1° (11″) is detected exactly once, also with drift or periodic error.
    - At 5 and 8 s per frame (`dt=5`, `dt=8`): drift up to 0.75″/s at most 4 % dropped (before, at 8 s in the automatic workflow, 93 to 97 %). A 1° turn on top of 0.5″/s drift is detected at 8 s in 5 of 5 runs (before: 0 of 5). PE ±20″ over 288 s at 8 s: 15 % in the automatic, 4 % in the manual workflow (before: 19 % and 4 %). Slow turns are detected at 5 to 8 s even without the acceleration limit, because the field runs past the steady threshold in every frame.
    - Rendered at 8 s per frame (`experiments/stability_stress.mjs cadence=8`, 3 runs each): with drift 0.5″/s + PE ±20″ + fumbling, 29 to 35 % of the frames after the touch are dropped instead of 94 to 100 %, and the needed restart comes in every run. Without drift nothing changes; C# and JS decide alike. At 3.5 s per frame all 36 rendered runs are identical frame by frame to the state before.
    - Limit at long frame intervals: faster periodic errors (±20″ over 200 s, ±10″ over 120 s) are not followed at 8 s per frame (60 to 80 % dropped, as before). This is not the seeing (79 % without any seeing jitter) but the lag of the estimate: the median of the last 5 samples lags about 30 s behind at 8 s per frame, and the prediction error per comparison grows with the square of the frame interval beyond the 3″ steady threshold.
    - A screw turned slowly and without wobble (40″ in 40 s, 55″ in 60 s; also with drift or periodic error) restarts the measurement in 39 of 40 runs (sometimes twice: during and after the turn), without the acceleration limit in 14 of 40.
  - Stress test with rendered frames (`experiments/stability_stress.mjs`: ray trace and seeing, real analysis, the same pixels also through the C# core; the mount drift turns the star directions there, so that every donut carries the shadow and size of its current field point; 16 scenarios with rough hands such as turning with backlash, creep, fumbling, a quarter turn, wind and a cloud, 3 runs each, the critical ones 11):
    - Turning the secondary slowly (3° in 40 s) now restarts the measurement in 11 of 11 runs, with no old frames left in the window. Before: 2 (manual) and 7 (automatic) of 11, with old frames up to 74 s after letting go and errors up to 0.70 tolerances.
    - At the primary (5° in 60 s) in 6 and 7 of 11 (before: 0); the largest error drops from 0.5 to 0.4 tolerances in the median run and stays at 0.6 to 0.7 in the worst one.
    - All other scenarios stay the same. A frame behind a cloud no longer causes a needless restart.
    - C# and JS decide alike in all 6,598 frames.
  - **Limit:** a turn that moves the field more slowly than about 3″ per frame (below 0.8″/s at 3.5 s per frame, e.g. 1° at the primary slower than in 13 s) is invisible to the shake protection in principle, with and without drift tracking: every frame on its own is steady. The measurement window (20 frames) then mixes the old and the new state for up to about 70 s. Remedy: turn briskly, or press “I turned a screw”.
  - **“I turned a screw”:** the button starts a new measurement window and forgets every reference, as after a detected jump. The learnt drift stays as the start value of the prediction, because the mount goes on drifting; it is learnt anew from the next three frames, without the acceleration limit. Until then a shift that fits no drift at all counts as steady too, because the kept drift may be wrong: a slow turn taken for drift, or a periodic error that went on meanwhile. Start forgets everything. Test (`experiments/turned_button.mjs`, synthetic star positions, 10 runs; frames dropped in the 60 s after the press):
    - A 1° turn with a drift of 0.5 to 0.75″/s: 0 % at 3.5, 5 and 8 s per frame. Forgetting the drift on the press (up to 0.2.1; it was the Touch 'N' Stars button, the N.I.N.A. panel had lost the button) costs up to 19 % at 3.5 s and 36 to 38 % at 8 s.
    - After a slow turn that was taken for drift, as little as forgetting it: 0 % without drift, 1 to 11 % with drift or periodic error at 3.5 s. At 8 s with periodic error 36 to 38 %, the known limit at long frame intervals. Keeping the drift without relearning cost 2 to 32 % at 3.5 s, and 75 % at 8 s with periodic error: the kept drift no longer fitted, so every new sample was rejected and the drift was never learnt anew.
    - Without a press nothing changes (`drift_stability.mjs` identical at 3.5, 5 and 8 s per frame). C# and JS decide alike in 10,200 synthetic frames with a press.
- **Smearing:**
  - A shake broadens the edges of all donuts in the same direction. The measured quantity is the field-wide median of the cos 2φ/sin 2φ component of the edge width.
  - Steady ≈ 0.05 px, touched ≈ 0.7 px. The threshold is 0.3 px above its own baseline.
  - Rim width or rim rms alone do not work: with symmetric shaking the half-maximum edge stays in place, and the robust rim fit cuts off smeared pieces as if they were vignetting.
- **Sequence:**
  - A frame with movement counts as “shaking” and is discarded.
  - After that, 2 steady frames are needed.
  - If the field then sits more than 6″ from its position before the disturbance, a mirror was moved: the measurement window restarts.
  - Only a frame with at least 5 stars becomes a reference. A frame behind a cloud cannot be compared with; otherwise the comparison after the disturbance would find no shift and restart needlessly.
  - 1° at a primary screw shifts the field by about 10″ at f/3.75.

### Focus side from the image (`holeSlope`, `readFocusSide`, `focusOrientation` in `core/fieldfit.js`)
The secondary shadow moves with the field position: parallax σ·ρ·G·q. The coma (K·q), in contrast, does not change sign with the focus side. The linear part of the hole offsets of a frame, h = A·q + d with A = σρG + K, therefore changes
- between two frames on the same side by (ρ − ρᵣ)·G,
- between frames on different sides by (ρ + ρᵣ)·G.

Projected onto G, this gives a value close to −1 (same side) or +1 (other side) for each reference frame. This holds at any defocus, without knowing the absolute sign. The plugin uses this in two ways:
- **Without a focuser** (`ReadSide`): The user turns through focus by hand. Each frame is compared with the last frames used and, if needed, assigned to the other side; the “Other focus side” button is not needed. Unclear frames (while turning, too few donuts) are skipped. Without a coma corrector the coma term also depends on the defocus: then only frames with a similar donut size (factor 1.35) are compared, and if the reading stays undecided, the side set by the button applies.
- **Sign check:** As soon as both sides are in the window, G is fitted freely as well. If ⟨G_fit, G⟩/|G|² ≈ −1, all frames carried the wrong side: defocused inwards first, or “increasing steps = move out” is set wrongly for the focuser. That would have reversed the sign of the focal-plane tilt, and with it the direction of turn at the secondary. The session flips the window (`FocusSign`) and reports it.

Simulator (`experiments/focus_side.mjs`, 2 seeds, reference 3 frames at +1.5 mm, 10 single frames each at ±0.8…2.5 mm):

| | correct | undecided | wrong | sign check |
|---|---|---|---|---|
| f/5 and f/3.75 with corrector (also 1.5 mm back-focus error) | 80 / 80 | 0 | 0 | 16 / 16 |
| f/5 without corrector | 6 / 20 | 14 | 0 | 4 / 4 |
| f/3.75 without corrector | 4 / 20 | 16 | 0 | 4 / 4 |

With a corrector the value is ±1.0 with a scatter of 0.05; on the fixture images of the C# port it is ±1.00 ± 0.03.

### Measurement assistant (`core/advisor.js`)
Tips with a fixed ID, parameters and text in German or English. The analysis measures all quantities itself.

| Check | Criterion | Recommendation |
|---|---|---|
| Donut size | radius ≥ max(15 px, 6× seeing FWHM) | defocus further, with a target value in mm |
| Overlap, clipping | > 35 % of the blobs unusable or < 15 donuts | defocus less |
| unnecessarily large | radius > 2.5× minimum radius | target value in mm |
| Measurement mode | one side | other focus side or a second distance; with calibration: secondary after “Measure again” |
| Ring signal | S/N per pixel of the brighter donuts (75th percentile) < 4 | expose longer, with a target value in s |
| Saturation | > 5 % of the donuts | shorter exposure or lower gain |
| Exposure time | < 2 s | at least 2 s |
| Star field | < 15 usable donuts despite good size and exposure | richer star field |

The analysis works on raw data; the image stretch does not matter.

## 6. Simulator (`core/optics.js`, `core/render.js`, `core/turbulence.js`)

- **Ray tracer:**
  - Parabolic mirror with tilt about a pivot behind the mirror, elliptical secondary with offset and tilt about a pivot in the holder
  - Spider with four vanes, vignetting by the secondary edge and the focuser
  - Sensor with tilt, decentring and rotation
- **Coma corrector:**
  - It subtracts the aberrations of the perfectly aligned system at the same sensor position.
  - With a spacing error, a fraction remains: assumed −3 % coma and +12 % curvature per mm, as an extreme case 10 % and 50 %. The real values depend on the corrector.
- **Seeing:**
  - von Kármán phase screens (outer scale 25 m): ground layer 60 % at 3 m/s (calm air 0.7 m/s), high layer 40 % at 8 km with 20 m/s, optional tube currents
  - The rays are deflected in 10–40 time steps per exposure.
  - At 200 mm and 2″ (r₀ ≈ 5 cm) the air has three effects:

  | Effect | Theory | Simulator | visible as |
  |---|---|---|---|
  | whole donut jitters (tip/tilt) | ≈ 0.57″ rms per axis | 0.58″ | jumping back and forth |
  | rim deforms (tilt of small pupil regions) | – | 0.64″ rms | ragged, wobbling rim |
  | brightness in the donut boils (scintillation from the high layer) | σ_I up to ≈ 0.5–0.8 instantaneous | ≈ 0.5 instantaneous, 10 % in 0.1 s, 2 % in 2 s | drifting bright and dark patches |

  - **Subharmonics (Lane et al.):** They add the large scales that carry the image jitter.
  - **Fine screen for 1–4 cm:** It is damped below the Fresnel scale of the defocused image (≈ 1.2 cm).
  - **Scintillation:** Light from the high layer reaches the mirror displaced by h·α, so I = 1/det(1 + h·∂α/∂p). During an exposure this averages down with √(patch size/path).
  - **Seeing strength:** varies log-normally (±15 %, 40 s).
  - **Mount jitter:** 0.35″.
  - **Touching:** about 8″ of shaking while the hand is on the telescope, then a damped ring-down over 1.2 s.
- **Camera:**
  - Photon noise, read noise, sky background, 16 bit.
  - Stars V = 6.5–11.5 from a realistic brightness distribution.
  - The demo's measurement frames are binned 3×3; the magnifier shows live exposures of 0.1 s at full resolution.

## 7. Results (8″ f/3.75, APS-C, 2″ seeing)

Random misalignment up to 0.6 mrad at the primary and 1 mrad at the secondary. The measuring time includes 1.5 s per frame for download and focuser. Values are median / 90th percentile of the measurement error.

### Defocus, exposure, conditions (`budget_mc.mjs`, both sides, 60 s, 6 runs each)
| Condition | Error C [mm] | Error T [mrad] |
|---|---|---|
| ±1.5 mm, 2 s, wind 3 m/s | 0.016 / 0.028 | 0.09 / 0.26 |
| ±1.0 mm, 2 s | 0.012 / 0.026 | 0.10 / 0.14 |
| ±2.5 mm, 2 s (donuts unnecessarily large, radius 44 px) | 0.017 / 0.029 | 0.13 / 0.18 |
| ±1.5 mm, 1 s | 0.020 / 0.026 | 0.12 / 0.16 |
| ±1.5 mm, 4 s | 0.021 / 0.027 | 0.08 / 0.10 |
| calm air (0.7 m/s), 2 s | 0.020 / 0.021 | 0.09 / 0.13 |
| calm air, 4 s | 0.018 / 0.026 | 0.09 / 0.14 |
| calm air + tube currents (r₀ 0.12 m, almost stationary) | 0.023 / 0.035 | 0.13 / 0.16 |
| camera 2 mm too far from the corrector | 0.019 / 0.027 | 0.10 / 0.14 |
| corrector extreme case (10 % coma, 50 % curvature) | 0.019 / 0.033 | 0.13 / 0.24 |

- **Seeing:** 2″ seeing is not the limit. With both sides the errors are 6–10× below the tolerances (C 0.18 mm, T 0.64 mrad), also in calm air, with tube currents and with a corrector spacing error. What is measured is the shape of the donuts, not their position, and every frame has its own focus offset.
- **Defocus:** A donut radius of about 15–30 px is favourable. Larger donuts cost about a factor of 1.5 in tilt: fewer stars stay free of overlap, more are vignetted, the rings are fainter.
- **Exposure:** At a fixed measuring time, 1, 2 and 4 s are almost equivalent; 4 s is slightly better for the tilt. Recommendation: 2–4 s, do not saturate. Measuring longer helps, roughly as 1/√t; the adaptive phase 1 makes use of this.

### Measurement plan (`one_side.mjs`, 60 s, 6 runs each, without calibration)
Without calibration, i.e. with the pure model reference for the shadow:

| Measurement plan | Error C [mm] | Error T [mrad] |
|---|---|---|
| both sides (±1.5 mm) | 0.013 / 0.024 | 0.08 / 0.09 |
| both sides, secondary offset in the model 1 mm off | 0.011 / 0.023 | 0.07 / 0.20 |
| one side, two distances (+1.0 / +2.0 mm) | 0.055 / 0.070 | 0.13 / 0.30 |
| one side, one distance (+1.5 mm) | 0.020 / 0.034 | 0.29 / 0.37 |
| one side, one distance (−1.5 mm) | 0.021 / 0.027 | 0.33 / 0.62 |
| **one side, one distance, model 1 mm off** | **0.116 / 0.132** | 0.29 / 0.43 |

- With both sides, the measurement is independent of the secondary offset in the model.
- A single distance is enough for the primary only if the model is right. Otherwise a wrong secondary offset costs about two thirds of the tolerance; the calibration from phase 1 fixes this (Table 7.3).
- The tilt from one side is 3–4× worse than with both sides, and biased (section 3).

### Automatic workflow (`two_phase.mjs`, 12 runs each, RMS error)
Per run: phase 1 up to the accuracy limit, then “Turn as advised” with ±20 % hand error (shaking and field jump). After that, 3 steady frames on one side (what you see live while turning), then 4 frames on the other side.

| | Model exact | Secondary offset in the model 1 mm off |
|---|---|---|
| Phase 1, frames until it ends (median) | 17 | 18 |
| Phase 1: C / T | 0.018 mm / 0.21 mrad | 0.015 mm / 0.21 mrad |
| one side, 3 frames, **calibrated**: C | 0.043 mm | **0.038 mm** |
| one side, 3 frames, model reference only: C | 0.047 mm | **0.143 mm** |
| one side: T (displayed error) | 0.57 (0.60) mrad | 0.52 (0.61) mrad |
| after re-measuring the other side: C / T | 0.017 mm / 0.21 mrad | 0.024 mm / 0.23 mrad |
| turn detected, measurement restarted | 12 of 12 | 12 of 12 |

- **Primary live from one side:** With calibration, C stays at about a quarter of the tolerance even with a wrong model. Without calibration it is almost 80 %.
- **Secondary:** From one side, T is just under the tolerance. The displayed error bars are now honest. As soon as the other side is included again, T is again accurate to about a third of the tolerance.
- **Shake protection:** Each turn cost 3 frames (2 × “shaking”, 1 × “waiting to settle”), once only 2.

## 8. Integration with N.I.N.A. and Touch 'N' Stars

- **Plugin:** N.I.N.A. 3.2 (.NET 8). The measurement core in C# (`nina/src/CollimationNewt.Core`) is a port of `core/` and is checked against test images from the JS reference (`experiments/09_export_fixtures.mjs`).
- **Computing time (C#, 6 threads):** The donut analysis runs pixel passes and donuts in parallel, with a bit-identical result to the serial run. Per frame:

  | Image size | Donuts | before | now |
  |---|---|---|---|
  | 1562×1044 | 44 | 122 ms, 142 MB | 27 ms, 35 MB |
  | 3124×2088 | 174 | 0.34 s | 0.08 s |
  | 6248×4176 | 711 | 1.4 s | 0.27 s |

  Field fits, shake protection and assistant together take less than 1 ms.
- **Colour cameras (since v0.2.4):** N.I.N.A. hands the plugin the raw pixels and debayers only the image it displays. In a raw colour frame neighbouring pixels differ by their filter. The analysis takes this pattern for noise (no star is found) or for stars, and the shake protection then misses the star field from frame to frame. The camera's binning can keep the pattern: ZWO combines pixels of the same colour so that the binned frame can still be debayered, unless “mono bin” is on.
  - For a colour camera (sensor type not monochrome, or frames that N.I.N.A. marks as Bayer mosaic) the plugin therefore reads 1×1 and averages 2×2 pixels itself (4×4 for the settings 3×3 and 4×4; `SoftwareBinning` in the C# core). Every even block holds red, green and blue 1 : 2 : 1, whatever the layout (RGGB, GRBG, …) or offset. A block with a saturated pixel stays saturated.
  - Simulated with `experiments/colour_camera.mjs` (200/640 f/3.2, IMX571 RGGB, 1.2 mm defocus, 2 s, 12 frames each, telescope at rest; assumed share of a mono pixel's signal behind the red, green and blue filters: star 0.23/0.42/0.27, sky 0.27/0.42/0.23):

    | Camera and binning | Donuts per frame | Frames not used (of 12) |
    |---|---|---|
    | Mono, 2×2 | 34–42 | 0 (2 star fields) |
    | Colour, camera bins same colours (mosaic kept) | 34–43 | 11 and 12 (2 star fields) |
    | Colour, 1×1 and 2×2 mean (the plugin) | 20–31 | 0, 1, 8, 2, 0, 0 (6 star fields) |

    A colour frame holds fewer measurable donuts: the filters pass about a third of the light, and the 1×1 read adds the read noise of four pixels to every averaged pixel, as the digital binning of a CMOS camera does (the simulator renders the camera-binning rows with one read per 2×2 block, which favours them slightly). In the star field with 8 frames not used, the field was not found again in 4 frames. With the same light and the same 1×1 read but without a mosaic (`cell1sp`), that field also gives 8, and the other one 2: the rest is signal-to-noise, not the colour pattern. At 4 s exposure all 12 frames were used; with a colour camera, 3–4 s is the safer choice.
  - In C# on a test frame (`SoftwareBinningTests`): with the mosaic 0 instead of 46 donuts, after averaging 46.
  - In N.I.N.A. 3.2 (its File Camera, simulated RGGB frames 3000×2000 at 1×1, settings as in the table): 56–75 stars and 14–20 donuts per frame, 17 of 21 frames in the measurement window, defocus from the donut size +1.18 mm (true +1.20 mm). The File Camera reports a mono sensor even for Bayer frames; the plugin then switches to 1×1 after the first mosaic frame. N.I.N.A.'s own display of these frames needs the Bayer pattern set in the profile (on “Auto” it fails for this camera). The path through the sensor type, which real colour cameras take, is covered by the unit tests and the review, not by this run.
  - The step exists only in the plugin; the JS demo simulates mono cameras.
- **Own HTTP interface (port 1890):** JSON, server-sent events, preview image, control commands. Touch 'N' Stars only integrates third-party plugins through pages in its own repo. The model for this is Perihelion with its own port.
- **Advanced API (ninaAPI):**
  - It has no extension interface: its web server fixes its modules at startup, and integrations of other plugins are hard-coded.
  - Events can, however, be sent to all connected clients via reflection, through the public static method `WebSocketV2.SendEvent`.
  - `SendAndAddEvent` stores every event in an unbounded list and is unsuitable for one event per frame.
  - Live results are therefore also sent out via the Advanced API; commands stay on the plugin's own port.
- **PINS (Linux fork of N.I.N.A., headless):**
  - PINS replaces WPF with its own compatibility layer. A plugin built for Windows does not load there, because `PresentationFramework` and `PresentationCore` are missing. PINS catches this and keeps running.
  - A separate `net10.0` variant against the PINS libraries (without XAML, like ninaAPI) ran through a test in the PINS rootfs container:
    - The plugin loads, and the HTTP interface including SSE and preview image works.
    - The events arrive via the WebSocket of the Advanced API.
    - Measurements ran on frames from the simulator camera.
    - The automatic workflow ran with the INDI focuser simulator. Afterwards the focuser was back at its start position.
    - The PINS log had no error line.
  - For this variant, 8 drawing calls of the WPF UI (colours, geometries) have to be compiled conditionally.

## 9. Limits and next steps

1. **Real data:** intra/extra series (FITS) on our own Newtonian, before and after a deliberately detuned screw. This allows checking the coma constant, vignetting, shadow shape and the thresholds of the shake protection.
2. **Slow, non-turbulent disturbances** (warm-air plume, mirror boundary layer, mechanical flexure) do not average out. The scatter of the individual measurements should be visible, and the plugin should warn about drift without a screw turn.
3. **Real coma corrector:** its own residual astigmatism and its own coma, possibly tilted.
4. **Secondary holder:** The real shadow shape is not circular. This mainly affects H and the one-sided measurement; the calibration absorbs a constant part.
5. **Shake protection on real mounts:** without guiding (periodic error), in wind and while dithering. The thresholds are parameters (`STABILITY_DEFAULTS`).
6. **Camera orientation and direction of turn:** learn them from a calibration turn instead of entering them. Turn one screw by e.g. 30°: the field shift gives orientation, sign and sensitivity.

## Reproducing

| Script | Content |
|---|---|
| `experiments/gallery.mjs` | example donuts in the field (PNG): short/long exposure, corrector spacing |
| `experiments/budget_mc.mjs`, `budget_summary.mjs` | defocus, exposure, wind, tube currents, corrector (Table 7.1) |
| `experiments/one_side.mjs` | measurement plans (Table 7.2) |
| `experiments/two_phase.mjs` | automatic workflow with shake protection and calibration (Table 7.3) |
| `experiments/drift_stability.mjs` | shake protection under drift, periodic error and slowly turned screws (synthetic star positions) |
| `experiments/turned_button.mjs` | what “I turned a screw” does with the learnt drift: forget, keep, or keep and relearn (synthetic star positions) |
| `experiments/stability_stress.mjs` | stress test of the shake protection with rendered frames and rough hands; with `cs=1` the same pixels also go through the C# core (`experiments/stress_harness`) |
| `experiments/focus_side.mjs` | focus side from the image and sign check (section 5) |
| `experiments/colour_camera.mjs` | colour camera (RGGB) against mono, with and without the 2×2 mean (section 8) |
| `experiments/09_export_fixtures.mjs` | test images and reference results for the C# tests |

The scripts write to `results/` (not under version control).
