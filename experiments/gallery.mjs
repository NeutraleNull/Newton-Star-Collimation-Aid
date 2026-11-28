// Visual check for a fast f/3.75 Newtonian: phase-screen seeing (short/long exposure) and
// residual errors of the coma corrector, 3 x 3 donuts across the field, intra and extra.
// Usage: node experiments/gallery.mjs   (PNG files in results/)
import { Newtonian, FAST_SCOPE } from '../core/optics.js';
import { Renderer, makeGrid } from '../core/render.js';
import { ScreenAtmosphere } from '../core/turbulence.js';
import { writePNG, stretch, crop, mosaic } from './lib/png.mjs';
import { mkdirSync } from 'node:fs';

mkdirSync(new URL('../results/', import.meta.url), { recursive: true });
const out = (n) => new URL('../results/' + n, import.meta.url).pathname;
const cases = [
  ['screen_0.5s', { exp: 0.5 }, {}],
  ['screen_2s', { exp: 2 }, {}],
  ['screen_2s_backfocus+2mm', { exp: 2 }, { ccBackfocusErr: 2 }],
  ['screen_2s_cc_field50', { exp: 2 }, { ccResidField: 0.5, ccResidComa: 0.1 }],
];
for (const [name, a, sco] of cases) {
  for (const focus of [1.5, -1.5]) {
    const scope = new Newtonian({ ...FAST_SCOPE, ...sco }, { focus });
    const stars = makeGrid(scope, 3, 3, 0.9, 8);
    const atm = new ScreenAtmosphere({ seeing: 2.0, expTime: a.exp, steps: a.exp < 1 ? 16 : 40 }, 5).next(3);
    const r = new Renderer(scope, { rays: 12000 });
    const fr = r.render(stars, atm, { seed: 5 });
    const size = 72;
    const tiles = fr.truth.slice().sort((p, q) => (Math.round(p.y / 300) - Math.round(q.y / 300)) || (p.x - q.x))
      .map((t) => stretch(crop(fr.data, fr.W, fr.H, t.x, t.y, size), size, size, { gamma: 0.7 }));
    const m = mosaic(tiles, size, 3, 2);
    writePNG(out(`fast_${name}_f${focus}.png`), m.W, m.H, m.data);
    console.log(name, focus, 'stars', fr.truth.length);
  }
}
