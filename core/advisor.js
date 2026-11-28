// Measurement assistant: judges the recent frames and tells the user how to change defocus,
// exposure and star field so that the collimation measurement becomes precise and fast.
// All thresholds are expressed in quantities the plugin measures itself.
// Each tip carries a stable `id` plus `params`, and `text` in the requested language (ctx.lang).

export const ADVISOR_DEFAULTS = {
  // donut radius in units of the seeing FWHM (px): the obstruction shadow must be clearly resolved
  minRadiusFwhm: 6,
  // donut radius in pixels: below this the rim has too few edge points
  minRadiusPx: 15,
  // upper limit: fraction of blobs lost to overlaps / vignetting before we call it too large
  maxLossFrac: 0.35,
  // ring signal to background noise per pixel (median donut)
  minRingSNR: 4, goodRingSNR: 10,
  // saturation: fraction of donuts rejected as saturated
  maxSatFrac: 0.05,
  minDonuts: 15,
  minExposure: 2, // s: shorter exposures do not average the seeing boil
};

// number formatting per language (German decimal comma, like the C# port with de-DE)
const fmtNum = (lang, v, digits) => (lang === 'de' ? v.toFixed(digits).replace('.', ',') : v.toFixed(digits));
const minus = () => '−';

// Message texts. p: params already formatted for the language (strings).
export const ADVISOR_TEXTS = {
  de: {
    'focus.inFocus': (p) => `Praktisch im Fokus, keine Donuts. Raus- oder reinfahren, etwa auf ${p.target}.`,
    'focus.noDonuts': (p) => `Keine auswertbaren Donuts. Defokus prüfen, etwa ${p.target}, und ein Feld mit einzeln stehenden Sternen wählen.`,
    'focus.noStars': () => 'Keine Sterne erkannt. Wolken, Belichtung und Fokus prüfen.',
    'focus.tooSmall': (p) => `Donuts zu klein (Radius ${p.radius} px): ${p.outwards ? 'weiter rausfahren (extrafokal)' : 'weiter reinfahren (intrafokal)'}, etwa auf ${p.target}.`,
    'focus.overlap': (p) => `Viele Donuts überlappen oder sind beschnitten (${p.loss} %): ${p.outwards ? 'etwas reinfahren' : 'etwas rausfahren'}, etwa auf ${p.target}.`,
    'focus.ok': (p) => `Defokus passt (Donut-Radius ${p.radius} px).`,
    'focus.tooLarge': (p) => `Donuts größer als nötig (Radius ${p.radius} px): ${p.outwards ? 'etwas reinfahren' : 'etwas rausfahren'}, etwa ${p.target} reicht und lässt mehr Sterne ohne Überlappung zu.`,
    'meas.single': (p) => `Nur eine Fokusseite, ein Abstand: Der Hauptspiegel stützt sich auf die Modellreferenz für den Fangspiegelschatten${p.sys ? ` (systematisch ca. ±${p.sys} mm${p.tol ? ` bei ${p.tol} mm Toleranz` : ''})` : ''}, und der Bildfeld-Tilt (Fangspiegel) ist von einer Seite nur grob bestimmbar. Am besten einmal durch den Fokus auf die andere Seite; alternativ ein zweiter Abstand auf dieser Seite, z. B. ${p.second}.`,
    'meas.singleCal': () => 'Eine Fokusseite mit kalibrierter Schattenreferenz: Der Hauptspiegel wird fast so genau gemessen wie mit beiden Seiten. Der Bildfeld-Tilt (Fangspiegel) ist von einer Seite nur grob bestimmbar – den Fangspiegel nach „Neu vermessen“ (beide Seiten) justieren.',
    'meas.two': () => 'Zwei Abstände auf einer Seite: Hauptspiegel ohne Modellreferenz. Für den Fangspiegel-Tilt bringt die andere Fokusseite noch etwa Faktor 2.',
    'meas.both': () => 'Beide Fokusseiten im Messfenster: höchste Genauigkeit.',
    'exp.saturated': (p) => `${p.frac} % der Donuts sind gesättigt. Kürzer belichten oder Gain senken.`,
    'exp.weak': (p) => `Auch die helleren Donut-Ringe sind schwach (S/N ${p.snr} pro Pixel). Länger belichten, etwa ${p.exp} s.`,
    'exp.min': (p) => `Mindestens ${p.min} s belichten, damit sich das Brodeln der Luft ausmittelt.`,
    'exp.ok': (p) => `Belichtung passt (Ring-S/N ${p.snr}, keine Sättigung).`,
    'field.sparse': (p) => `Nur ${p.used} brauchbare Donuts. Ein sternreicheres Feld wählen (Milchstraße, offener Sternhaufen) – wichtig sind Sterne bis in die Ecken.`,
    'seeing.scatter': () => 'Die Einzelmessungen streuen stark. Länger mitteln; bleibt die Streuung über Minuten, ist der Spiegel vermutlich noch nicht ausgekühlt.',
    'label.otherSide': () => 'Andere Fokusseite',
  },
  en: {
    'focus.inFocus': (p) => `Practically in focus, no donuts. Move out or in, to about ${p.target}.`,
    'focus.noDonuts': (p) => `No usable donuts. Check the defocus, about ${p.target}, and pick a field with well separated stars.`,
    'focus.noStars': () => 'No stars detected. Check clouds, exposure and focus.',
    'focus.tooSmall': (p) => `Donuts too small (radius ${p.radius} px): ${p.outwards ? 'move further out (extrafocal)' : 'move further in (intrafocal)'}, to about ${p.target}.`,
    'focus.overlap': (p) => `Many donuts overlap or are clipped (${p.loss} %): ${p.outwards ? 'move in a little' : 'move out a little'}, to about ${p.target}.`,
    'focus.ok': (p) => `Defocus is fine (donut radius ${p.radius} px).`,
    'focus.tooLarge': (p) => `Donuts larger than needed (radius ${p.radius} px): ${p.outwards ? 'move in a little' : 'move out a little'}; about ${p.target} is enough and leaves more stars without overlap.`,
    'meas.single': (p) => `Only one focus side, one distance: the primary relies on the model reference for the secondary shadow${p.sys ? ` (systematic about ±${p.sys} mm${p.tol ? ` at ${p.tol} mm tolerance` : ''})` : ''}, and the field tilt (secondary) is only roughly known from one side. Best go through focus to the other side once; alternatively a second distance on this side, e.g. ${p.second}.`,
    'meas.singleCal': () => 'One focus side with a calibrated shadow reference: the primary is measured almost as accurately as with both sides. The field tilt (secondary) is only roughly known from one side – adjust the secondary after “Measure again” (both sides).',
    'meas.two': () => 'Two distances on one side: primary without the model reference. For the secondary tilt the other focus side still gains about a factor of 2.',
    'meas.both': () => 'Both focus sides in the measurement window: highest accuracy.',
    'exp.saturated': (p) => `${p.frac} % of the donuts are saturated. Shorten the exposure or lower the gain.`,
    'exp.weak': (p) => `Even the brighter donut rings are faint (S/N ${p.snr} per pixel). Expose longer, about ${p.exp} s.`,
    'exp.min': (p) => `Expose at least ${p.min} s so that the boiling of the air averages out.`,
    'exp.ok': (p) => `Exposure is fine (ring S/N ${p.snr}, no saturation).`,
    'field.sparse': (p) => `Only ${p.used} usable donuts. Pick a richer field (Milky Way, open cluster) – stars out to the corners matter.`,
    'seeing.scatter': () => 'The single measurements scatter a lot. Average longer; if the scatter persists for minutes, the mirror has probably not cooled down yet.',
    'label.otherSide': () => 'Other focus side',
  },
};

// frames: recent per-frame stats from analyseFrame().stats plus {focus, exp}
// ctx: {N (f-ratio), pixMM, seeingFwhmPx, focusNow, measMode, sysC, tolC, nearFocus,
//       calibrated, calErr, frameScatter: {C, T, tolC, tolT} (optional), lang: 'de' | 'en'}
export function advise(frames, ctx, opts = {}) {
  const o = { ...ADVISOR_DEFAULTS, ...opts };
  const lang = ADVISOR_TEXTS[ctx.lang] ? ctx.lang : 'de';
  const T = ADVISOR_TEXTS[lang];
  const num = (v, d) => fmtNum(lang, v, d);
  const med = (k) => { const v = frames.map((f) => f[k]).filter(Number.isFinite).sort((a, b) => a - b); return v.length ? v[v.length >> 1] : NaN; };
  const R = med('medR'), snr = med('p75RingSNR');
  const used = med('used'), blobs = med('blobs');
  const sat = med('saturated');
  const exp = med('exp'), defocus = Math.abs(med('focus'));
  const tips = [];
  const say = (id, area, level, params = {}, action = null) => {
    if (action && action.flip) action = { ...action, label: T['label.otherSide']() };
    tips.push({ id, area, level, params, text: T[id](params), action });
  };

  // ---- defocus ----
  const rMin = Math.max(o.minRadiusPx, o.minRadiusFwhm * (ctx.seeingFwhmPx || 2));
  const mmFor = (rPx) => 2 * ctx.N * rPx * ctx.pixMM;
  const side = ctx.focusNow !== undefined ? Math.sign(ctx.focusNow || 1) : 1;
  const outwards = side > 0;
  const fmt = (mm) => (side > 0 ? '+' : minus(lang)) + num(mm, 1) + ' mm';
  if (ctx.nearFocus) {
    const target = mmFor(rMin * 1.4);
    say('focus.inFocus', 'Fokus', 'warn', { target: fmt(target) }, { defocusMM: target });
    return tips;
  }
  // fraction of detected blobs lost to overlaps, clipping or failed fits (median over frames)
  const losses = frames.filter((f) => f.blobs > 0).map((f) => Math.min(1, ((f.shape ?? 0) + (f.fitFail ?? 0) + (f.saturated ?? 0)) / f.blobs)).sort((a, b) => a - b);
  const loss = losses.length ? losses[losses.length >> 1] : 0;
  if (!Number.isFinite(R)) {
    // no donut measured in these frames: radius and S/N are unknown
    if (blobs > 0) {
      const target = mmFor(rMin * 1.4);
      say('focus.noDonuts', 'Fokus', 'warn', { target: fmt(target) }, { defocusMM: target });
    } else say('focus.noStars', 'Fokus', 'warn');
  } else if (R < rMin) {
    const target = mmFor(rMin * 1.2);
    say('focus.tooSmall', 'Fokus', 'warn', { radius: R.toFixed(0), outwards, target: fmt(target) }, { defocusMM: target });
  } else if (loss > o.maxLossFrac || used < o.minDonuts) {
    if (R > 1.8 * rMin) {
      const target = Math.max(mmFor(rMin * 1.2), defocus * 0.7);
      say('focus.overlap', 'Fokus', 'warn', { loss: String(Math.round(loss * 100)), outwards, target: fmt(target) }, { defocusMM: target });
    } else say('focus.ok', 'Fokus', 'ok', { radius: R.toFixed(0) });
  } else if (R > 2.5 * rMin) {
    // simulation (f/3.75, 2" seeing): radius 44 px gave a ~1.5x worse tilt than 18-27 px
    const target = mmFor(rMin * 1.6);
    say('focus.tooLarge', 'Fokus', 'info', { radius: R.toFixed(0), outwards, target: fmt(target) }, { defocusMM: target });
  } else {
    say('focus.ok', 'Fokus', 'ok', { radius: R.toFixed(0) });
  }

  // ---- measurement mode (which focus positions have been measured) ----
  // simulation (f/3.75, 2" seeing, 60 s): both sides C 0.011 mm / T 0.10 mrad; one side two distances
  // 0.044 / 0.18; one side one distance 0.022 / 0.27 but +0.1 mm if the model's secondary offset is 1 mm off
  if (ctx.measMode === 'single' && ctx.calibrated) {
    say('meas.singleCal', 'Messung', 'info');
  } else if (ctx.measMode === 'single') {
    const second = R >= 1.5 * rMin ? mmFor(rMin * 1.1) : mmFor(Math.min(2.4 * rMin, R * 1.5));
    say('meas.single', 'Messung', 'info', {
      sys: ctx.sysC ? num(ctx.sysC, 2) : '', tol: Number.isFinite(ctx.tolC) ? num(ctx.tolC, 2) : '', second: fmt(second),
    }, { flip: true });
  } else if (ctx.measMode === 'two') {
    say('meas.two', 'Messung', 'info', {}, { flip: true });
  } else if (ctx.measMode === 'both') {
    say('meas.both', 'Messung', 'ok');
  }

  // ---- exposure ----
  const satFrac = blobs > 0 ? sat / blobs : 0;
  if (satFrac > o.maxSatFrac) {
    say('exp.saturated', 'Belichtung', 'warn', { frac: String(Math.round(satFrac * 100)) }, { expFactor: 0.6 });
  } else if (snr < o.minRingSNR) {
    const f = Math.min(4, (o.goodRingSNR / snr) ** 2);
    say('exp.weak', 'Belichtung', 'warn', { snr: num(snr, 1), exp: (exp * f).toFixed(0) }, { expFactor: f });
  } else if (exp < o.minExposure) {
    say('exp.min', 'Belichtung', 'info', { min: String(o.minExposure) }, { exp: o.minExposure });
  } else if (Number.isFinite(snr)) { // without donuts the ring S/N is unknown: no verdict
    say('exp.ok', 'Belichtung', 'ok', { snr: num(snr, 1) });
  }

  // ---- star field ----
  if (used < o.minDonuts && R >= rMin && snr >= o.minRingSNR) {
    say('field.sparse', 'Sternfeld', 'warn', { used: String(Math.round(used)) });
  }

  // ---- seeing / thermal ----
  if (ctx.frameScatter) {
    const { C, T: sT, tolC, tolT } = ctx.frameScatter;
    if (C > 2 * tolC || sT > 2 * tolT) say('seeing.scatter', 'Seeing', 'warn');
  }
  return tips;
}
