// Automatic measuring workflow (drives the focuser). The C# port mirrors it.
//
//   Phase 1 'measure': the focuser alternates between +d and -d and integrates until C and T
//     are known to `precision` x their tolerance (seeing averages out with ~1/sqrt(time)),
//     with at least minPerSide and at most maxPerSide usable frames per side.
//   Phase 2 'adjust': the focuser stays on the side the user started on while the screws are
//     being turned (fast feedback for the primary, nothing to wait for). Once the telescope has
//     been calm for calmFrames frames (the user is not touching it), the other side is taken in
//     again ('refining'): from one side alone the field tilt (secondary) is biased.
//     Any disturbance sends the focuser back to the home side.
//   'manual': the user moves the focuser; the workflow does nothing.

export const WORKFLOW_DEFAULTS = {
  minPerSide: 4,   // usable frames per side before phase 1 may end
  maxPerSide: 12,  // ...and after which it ends in any case (about 80 s at 2 s exposures)
  precision: 0.25, // phase 1 ends when |eC| and |eT| are below this fraction of the tolerance
  calmFrames: 3,   // calm frames in phase 2 before the other side is taken in again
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
    this.calm = 0;
    this.refining = false;
    this.progress = null;
    this.last = 0; // side of the last frame
  }

  /** "Measure again": phase 1 at the same distance, same home side. */
  restart() { this.start(this.home * this.dist); }

  setMode(mode, focusNow) { this.mode = mode === 'manual' ? 'manual' : 'auto'; this.start(focusNow); }

  /** New measuring distance (assistant action): phase 1 again. */
  setDistance(d, focusNow) { this.start(Math.sign(focusNow || 1) * d); }

  /** Focuser position for the next frame; focusNow is returned unchanged in manual mode. */
  nextFocus(session, focusNow) {
    if (this.mode !== 'auto') return focusNow;
    const at = (sgn) => Math.round(sgn * this.dist * 100) / 100;
    if (this.phase === 'adjust' && !this.refining) return at(this.home);
    // both sides: the one with fewer usable frames; on a tie the other side than last time
    const a = session.count(1), b = session.count(-1);
    return at(a === b ? -(this.last || -this.home) : a < b ? 1 : -1);
  }

  /** Update after a frame. res: CollimationSession.addFrame() result; focus: that frame's position. */
  update(session, res, focus, tol) {
    if (this.mode !== 'auto') return;
    this.last = Math.sign(focus) || 1;
    const o = this.o;
    if (this.phase === 'measure') {
      const a = session.count(1), b = session.count(-1), n = a + b;
      const m = res.meas;
      const eC = m ? Math.hypot(m.eC[0], m.eC[1]) : Infinity, eT = m ? Math.hypot(m.eT[0], m.eT[1]) : Infinity;
      // frames still needed: errors fall with 1/sqrt(n)
      const f = res.measMode === 'both' ? Math.max(1, (eC / (o.precision * tol.C)) ** 2, (eT / (o.precision * tol.T)) ** 2) : Infinity;
      const total = Math.min(2 * o.maxPerSide, Math.max(2 * o.minPerSide, Math.ceil(n * f)));
      this.progress = { done: Math.min(n, total), total };
      const enough = Math.min(a, b) >= o.minPerSide && res.measMode === 'both';
      if (enough && (f <= 1 || Math.min(a, b) >= o.maxPerSide)) { this.phase = 'adjust'; this.progress = null; this.calm = 0; }
      return;
    }
    // phase 2: count calm frames; touching the telescope ends the excursions to the other side
    if (res.stability.state === 'stable' && !res.stability.reset) this.calm++;
    else this.calm = 0;
    this.refining = this.calm >= o.calmFrames;
  }

  state(session) {
    return {
      mode: this.mode, phase: this.phase, progress: this.progress, refining: this.refining,
      calibrated: !!session.calib, calErr: session.calib?.err ?? null, distance: this.dist, home: this.home,
    };
  }
}
