// Prototype variants of the shake protection for the stress test (experiments/stability_stress.mjs variant=...).
// Not used by the plugin or the demo. HISTORICAL: written against core/stability.js before 2026-11-30. 'accel3p'
// (TouchPauseMonitor with maxDriftAccel 0.3) was then adopted into the core (maxDriftAccel, no learning during a
// touch, references only with enough stars). On the current core these classes apply their changes a second time
// and no longer reproduce the stress-test results (results/stress/compare_final.md); use the core directly.
//
// Problem found by the stress test: a screw turned slowly (a few degrees over 40-60 s) moves the field smoothly
// at up to ~1.5"/s. The drift tracking (median of the last 5 frame shifts) learns that motion as mount drift within
// three frames; the frames taken during the turn then count as steady, and after the turn the restart decision
// explains the displacement with the learnt "drift": no restart, the window mixes the old and the new mirror
// state for a whole window length (~70 s).
//
// 'accel': the learnt drift may change only slowly once it is established. A mount's drift changes its speed
// slowly: periodic error +-20" over 288 s accelerates the field by 0.12" per frame per frame (3.5 s frames),
// polar-alignment drift not at all. A slow screw turn accelerates ~10x faster (5 deg in 60 s: ~1.1" per frame
// per frame at the start). The first `driftFrames` samples are learnt freely (drift already there at the start).
import { StabilityMonitor, fieldShift } from '../../core/stability.js';
import { measure } from '../../core/session.js';

export class AccelLimitedMonitor extends StabilityMonitor {
  constructor(opts = {}) { super({ maxDriftAccel: 0.3, ...opts }); }

  reset() {
    super.reset();
    this.velCount = 0; // velocity updates since the start (the drift is "established" after driftFrames of them)
    this.velN = 0;     // frame of the last velocity update
  }

  _updateVelocity() {
    const prev = this.vel;
    super._updateVelocity();
    this.velCount++;
    if (this.velCount > this.o.driftFrames) {
      const a = this.o.maxDriftAccel * Math.max(1, this.n - this.velN), d = [this.vel[0] - prev[0], this.vel[1] - prev[1]], L = Math.hypot(d[0], d[1]);
      if (L > a) this.vel = [prev[0] + d[0] * a / L, prev[1] + d[1] * a / L];
    }
    this.velN = this.n;
  }
}

// 'steady' (optionally with the acceleration limit, 'steadyaccelN'): once the drift is established (driftFrames
// samples), it learns only from frames that are steady against the current prediction. A screw turn makes the
// frames "disturbed" as soon as the field runs ahead of the prediction by more than steadyArcsec, and from then
// on it cannot teach the drift its own speed; the restart decision then sees the whole displacement. While the
// drift is being established (start of a session), every unsmeared frame within the jump threshold counts, as in
// the core: a mount that drifts fast from the start would otherwise never be learnt.
export class SteadyLearnMonitor extends AccelLimitedMonitor {
  constructor(opts = {}) { super({ maxDriftAccel: Infinity, ...opts }); }

  update(frame) {
    const o = this.o, key = frame.focus.toFixed(2), asp = frame.arcsecPerPx, n = ++this.n;
    const tolPx = Math.max(1.5, 1.2 * o.steadyArcsec / asp);
    const toArc = (s) => (s ? Math.hypot(s.dx, s.dy) * asp : null);
    const drift = (ref) => o.driftArcsec * Math.max(0, n - ref.n - 1);
    const residual = (s, ref) => Math.hypot(s.dx * asp - this.vel[0] * (n - ref.n), s.dy * asp - this.vel[1] * (n - ref.n));
    const prevRef = this.last.get(key), prev = prevRef?.points;
    const sPrev = prev ? fieldShift(prev, frame.points, { tolPx: tolPx + drift(prevRef) / asp, minMatches: o.minMatches }) : null;
    const shiftArcsec = toArc(sPrev);
    const bl = this.base.get(key) ?? [];
    const base = bl.length ? [...bl].sort((a, b) => a - b)[bl.length >> 1] : 0.05;
    const smear = Number.isFinite(frame.smear) && frame.smear > base + o.smearPx && frame.smear > o.smearFactor * base;
    const learn = () => {
      this.velSamples.push([sPrev.dx * asp / (n - prevRef.n), sPrev.dy * asp / (n - prevRef.n)]);
      if (this.velSamples.length > o.driftFrames) this.velSamples.shift();
      this._updateVelocity();
    };
    const established = this.velCount >= o.driftFrames;
    // CHANGE: while establishing, learn first (as the core does); once established, only from steady frames (below)
    if (!established && sPrev && !smear && residual(sPrev, prevRef) <= o.jumpArcsec + drift(prevRef)) learn();
    const lost = prev && !sPrev && prev.length >= o.minMatches && frame.points.length >= o.minMatches;
    const moving = smear || lost || (sPrev !== null && residual(sPrev, prevRef) > o.steadyArcsec + drift(prevRef));
    if (established && sPrev && !moving) learn();
    this.last.set(key, { points: frame.points, n });
    let state, accept = false, reset = false, reason = null;
    if (moving) {
      state = 'disturbed'; reason = smear ? 'smear' : 'shift';
      this.disturbed = true; this.settled = 0;
    } else if (this.disturbed) {
      this.settled++;
      const anc = this.anchor.get(key);
      if (anc) {
        const sA = fieldShift(anc.points, frame.points, { tolPx: Math.max(tolPx, 3) + drift(anc) / asp, minMatches: o.minMatches });
        if (!sA || residual(sA, anc) > o.jumpArcsec + drift(anc)) this.jump = true;
      }
      if (this.settled >= o.settleFrames) {
        state = 'stable'; accept = true; reset = this.jump;
        this.disturbed = false; this.jump = false;
        if (reset) { this.anchor.clear(); this.base.clear(); this.last.clear(); this.last.set(key, { points: frame.points, n }); }
      } else state = 'settling';
    } else {
      state = 'stable'; accept = true;
    }
    if (accept) {
      this.anchor.set(key, { points: frame.points, n });
      if (Number.isFinite(frame.smear)) { const b = this.base.get(key) ?? []; b.push(frame.smear); if (b.length > 6) b.shift(); this.base.set(key, b); }
    }
    return { state, settled: Math.min(this.settled, o.settleFrames), needed: o.settleFrames, shiftArcsec, reason, reset, accept,
      driftArcsecPerFrame: Math.hypot(this.vel[0], this.vel[1]) };
  }
}

// 'consist' (session level, works with any monitor): compare the collimation measured from the latest `recent`
// frames on the home side with the one from the older frames of the window on that side. A moved mirror shows
// up there whatever the field did (slow turn learnt as drift, field shifts of two screws cancelling); a drifting
// mount does not change it. If they differ by more than `thresh` tolerances in C, the older frames are dropped.
// Both subsets use the same shadow reference and side, so the one-side systematics cancel in the difference.
export function consistencyTrim(session, side, tolC, { recent = 3, minOld = 3, thresh = 0.4 } = {}) {
  const fr = session.frames.filter((f) => f.samples.length && Math.sign(f.focus) === side);
  if (fr.length < recent + minOld) return null;
  const R = fr.slice(-recent), O = fr.slice(0, -recent);
  const opts = { estMode: session.o.estMode, calib: session.calib };
  const mR = measure(R.flatMap((f) => f.samples), session.model, opts), mO = measure(O.flatMap((f) => f.samples), session.model, opts);
  if (!mR || !mO || mR.measMode !== mO.measMode) return null;
  const d = Math.hypot(mR.meas.C[0] - mO.meas.C[0], mR.meas.C[1] - mO.meas.C[1]) / tolC;
  if (d <= thresh) return { d, trimmed: false };
  const first = R[0].id;
  const dropped = session.frames.filter((f) => f.id < first).map((f) => f.id);
  session.frames = session.frames.filter((f) => f.id >= first);
  return { d, trimmed: true, dropped };
}

// 'accelNp': as 'accelN', and the drift is not learnt during a touch: from the first smeared frame until a frame is
// used again. Those shifts contain the ring-down of the wobble and the mount giving way when the hand lets go; with
// them the learnt drift dips or jumps right when the restart decision needs it (stress test, drift + fumbling).
// The drift known before the touch goes on, and it is what the comparison with the anchor should predict.
export class TouchPauseMonitor extends AccelLimitedMonitor {
  reset() { super.reset(); this.touched = false; this.pausing = false; }

  _updateVelocity() {
    if (this.pausing) { this.velSamples.pop(); return; }
    super._updateVelocity();
  }

  update(frame) {
    this.pausing = this.touched; // smeared frames never teach the drift; the frames after them in the episode neither
    const r = super.update(frame);
    if (r.reason === 'smear') this.touched = true;
    if (r.accept) this.touched = false;
    return r;
  }
}
