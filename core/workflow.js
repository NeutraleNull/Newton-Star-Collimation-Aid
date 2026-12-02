// Automatic measuring workflow (drives the focuser). The C# port mirrors it.
//
//   Phase 1 'measure': the focuser alternates between +d and -d and integrates until C and T
//     are known to `precision` x their tolerance (seeing averages out with ~1/sqrt(time)),
//     with at least minPerSide and at most maxPerSide usable frames per side (no more than the
//     window holds). After maxFrames frames, usable or not, it ends in any case: with what was
//     measured, or, without a measurement from both sides, as a failure (`failure`: the caller
//     stops the run and says why). The focuser never moves on and on.
//   Phase 2 'adjust': the focuser stays on the side the user started on while the screws are
//     being turned (fast feedback for the primary, nothing to wait for). Once the telescope has
//     been calm for calmFrames frames (the user is not touching it), the other side is taken in
//     again ('refining'): from one side alone the field tilt (secondary) is biased. When both
//     sides are complete the focuser rests at home ('refined'; the session keeps the frames of the
//     other side, see CollimationSession.keepSides); every holdFrames frames the other side is
//     measured anew in one go. Any disturbance sends the focuser back to the home side.
//   'manual': the user moves the focuser; the workflow does nothing.

export const WORKFLOW_DEFAULTS = {
  minPerSide: 4,   // usable frames per side before phase 1 may end
  maxPerSide: 12,  // ...and after which it ends in any case (or when the window is full)
  maxFrames: 48,   // frames of phase 1 in all, dropped and unusable ones too: then it ends or has failed
  precision: 0.25, // phase 1 ends when |eC| and |eT| are below this fraction of the tolerance
  calmFrames: 3,   // calm frames in phase 2 before the other side is taken in again
  holdFrames: 30,  // frames at rest in phase 2 before the other side is measured anew (a very slow screw turn is
                   // invisible to the shake protection: without this its frames would stay old for ever)
  minDonuts: 10,   // fewer donuts per frame (median): that is why phase 1 failed, whatever the shake protection said
};

export class Workflow {
  constructor(mode = 'auto', opts = {}) {
    this.o = { ...WORKFLOW_DEFAULTS, ...opts };
    this.mode = mode === 'manual' ? 'manual' : 'auto';
    this.start(2);
  }

  /** (Re)start phase 1 around the current focuser position (mm from focus). */
  start(focusNow) {
    this.phase = this.mode === 'auto' ? 'measure' : null;
    this.dist = Math.max(0.5, Math.abs(focusNow));
    this.home = focusNow < 0 ? -1 : 1; // phase 2 stays on the side the user started on
    // phase 2: calm frames; refining: the other side is being measured; refined: both sides complete, the focuser rests
    // at home; tries: frames of this refinement; hold: frames at rest; renewLeft: frames still to take on the other side
    this.turned();
    this.progress = null;
    this.last = 0; // side of the last frame
    this.frames = 0;       // frames of phase 1, dropped ones too
    this.dropped = 0;
    this.donuts = [];
    this.failure = null;   // phase 1 failed: 'donuts' | 'shake'
  }

  /** Usable frames per side after which a side is complete: the window holds no more. */
  perSide(session) { return Math.max(1, Math.min(this.o.maxPerSide, Math.floor(session.o.window / 2))); }

  /** "Measure again": phase 1 at the same distance, same home side. */
  restart() { this.start(this.home * this.dist); }

  setMode(mode, focusNow) { this.mode = mode === 'manual' ? 'manual' : 'auto'; this.start(focusNow); }

  /** New measuring distance (assistant action): phase 1 again. */
  setDistance(d, focusNow) { this.start(Math.sign(focusNow || 1) * d); }

  /** A screw was turned and the window cleared: phase 2 starts over on the home side (phase 1 just goes on). */
  turned() {
    this.calm = 0;
    this.refining = this.refined = false;
    this.tries = this.hold = this.renewLeft = 0;
  }

  /** Focuser position (mm) on one side. */
  at(sgn) { return Math.round(sgn * this.dist * 100) / 100; }

  /** Focuser position for the next frame; focusNow is returned unchanged in manual mode. */
  nextFocus(session, focusNow) {
    if (this.mode !== 'auto' || this.failure) return focusNow;
    if (this.phase === 'adjust' && !this.refining) return this.at(this.home);
    if (this.phase === 'adjust' && this.renewLeft > 0) return this.at(-this.home);
    // both sides: the one with fewer usable frames; on a tie the other side than last time
    const a = session.count(1), b = session.count(-1);
    return this.at(a === b ? -(this.last || -this.home) : a < b ? 1 : -1);
  }

  /** Update after a frame. res: CollimationSession.addFrame() result; focus: that frame's position. */
  update(session, res, focus, tol) {
    if (this.mode !== 'auto') return;
    this.last = Math.sign(focus) || 1;
    if (this.phase === 'measure') this._updateMeasure(session, res, tol);
    else this._updateAdjust(session, res);
  }

  _updateMeasure(session, res, tol) {
    const o = this.o, full = this.perSide(session), min = Math.min(o.minPerSide, full);
    const a = session.count(1), b = session.count(-1), n = a + b, m = res.meas;
    this.frames++;
    if (!res.accepted) this.dropped++;
    this.donuts.push(res.donuts ?? 0);
    const eC = m ? Math.hypot(m.eC[0], m.eC[1]) : Infinity, eT = m ? Math.hypot(m.eT[0], m.eT[1]) : Infinity;
    // frames still needed: errors fall with 1/sqrt(n)
    const f = res.measMode === 'both' ? Math.max(1, (eC / (o.precision * tol.C)) ** 2, (eT / (o.precision * tol.T)) ** 2) : Infinity;
    const total = Math.min(2 * full, Math.max(2 * min, Math.ceil(n * f)));
    this.progress = { done: Math.min(n, total), total };
    const enough = Math.min(a, b) >= min && res.measMode === 'both', over = this.frames >= o.maxFrames;
    if (enough && (f <= 1 || Math.min(a, b) >= full || over)) { this.phase = 'adjust'; this.progress = null; this.calm = 0; }
    else if (over) {
      // plenty of donuts, but many frames dropped (each gust also restarts the window): the field did not stand still
      const d = [...this.donuts].sort((p, q) => p - q);
      this.failure = d[d.length >> 1] >= o.minDonuts && 4 * this.dropped > this.frames ? 'shake' : 'donuts';
    }
  }

  _updateAdjust(session, res) {
    const o = this.o, full = this.perSide(session), min = Math.min(o.minPerSide, full);
    // count calm frames; touching the telescope ends the rest and the excursions to the other side
    if (res.stability.state !== 'stable' || res.stability.reset) { this.turned(); return; }
    if (++this.calm < o.calmFrames) return;
    const a = session.count(this.home), b = session.count(-this.home);
    if (!this.refined) {
      // take in the other side until both are complete (or it does not work: rest anyway)
      this.refining = Math.min(a, b) < full && this.tries++ < 2 * full;
      if (!this.refining) { this.refined = true; this.hold = 0; }
    } else if (this.renewLeft > 0) {
      if (--this.renewLeft === 0) {
        this.refining = false;
        this.hold = 0;
        // a cloud during the renewal: its empty frames have pushed the good ones out
        if (b < min) { this.refined = false; this.tries = 0; }
      }
    } else if (++this.hold >= o.holdFrames) {
      this.renewLeft = Math.max(min, b);
      this.refining = true;
      session.stability.forget(this.at(-this.home)); // last measured holdFrames ago
    }
  }

  /** Phase 2 at rest: the session must keep the frames of the other side (CollimationSession.keepSides). */
  get keepSides() { return this.mode === 'auto' && this.phase === 'adjust' && this.refined; }

  state(session) {
    return {
      mode: this.mode, phase: this.phase, progress: this.progress, refining: this.refining,
      calibrated: !!session.calib, calErr: session.calib?.err ?? null, distance: this.dist, home: this.home,
      failure: this.failure,
    };
  }
}
