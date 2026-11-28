// Summarise the fast-Newton Monte Carlo (results/mc_fast/*.jsonl)
import { readdirSync, readFileSync, writeFileSync } from 'node:fs';

const dir = new URL('../results/mc_fast/', import.meta.url).pathname;
const rows = readdirSync(dir).filter((f) => f.endsWith('.jsonl')).flatMap((f) =>
  readFileSync(dir + f, 'utf8').split('\n').filter((l) => l.startsWith('{')).map((l) => JSON.parse(l)));
const q = (a, p) => { const s = a.filter(Number.isFinite).sort((x, y) => x - y); return s.length ? s[Math.min(s.length - 1, Math.floor(p * (s.length - 1) + 0.5))] : NaN; };
const key = (r) => `defocus ${r.defocus} | exp ${r.exp}s | wind ${r.wind ?? 3} | tube ${r.tube ? r.tube + '@' + (r.tubev ?? 0.25) + 'm/s' : '-'} | bf ${r.bf} field ${r.field} coma ${r.coma}`;
const groups = new Map();
for (const r of rows) { const k = key(r) + ` | ${r.budget}s`; if (!groups.has(k)) groups.set(k, []); groups.get(k).push(r); }
const out = [];
for (const [k, g] of [...groups].sort(([a], [b]) => a.localeCompare(b, 'en', { numeric: true }))) {
  const s = {
    config: k, n: g.length,
    errC: [q(g.map((r) => r.errC), 0.5), q(g.map((r) => r.errC), 0.9)],
    errT: [q(g.map((r) => r.errT), 0.5), q(g.map((r) => r.errT), 0.9)],
    beta: q(g.map((r) => r.beta), 0.5), cornerCurv: q(g.map((r) => r.curv * 196 * 1e3), 0.5),
    medR: q(g.map((r) => r.quality.medR), 0.5), ringSNR: q(g.map((r) => r.quality.ringSNR), 0.5), donuts: q(g.map((r) => r.quality.donuts), 0.5),
  };
  out.push(s);
}
writeFileSync(new URL('../results/mc_fast_summary.json', import.meta.url), JSON.stringify(out, null, 1));
const f = (v, d = 3) => `${v[0].toFixed(d)} / ${v[1].toFixed(d)}`;
console.log('config | budget | n | err C [mm] med/p90 | err T [mrad] med/p90 | beta | corner focus [um] | R px | ring S/N | donuts');
for (const s of out) console.log(`${s.config} | ${s.n} | ${f(s.errC)} | ${f(s.errT)} | ${s.beta?.toFixed(3)} | ${s.cornerCurv.toFixed(0)} | ${s.medR.toFixed(1)} | ${s.ringSNR.toFixed(1)} | ${s.donuts}`);
