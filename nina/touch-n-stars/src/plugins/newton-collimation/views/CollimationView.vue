<template>
  <div class="container mx-auto p-2 sm:p-4 max-w-3xl space-y-3">
    <div class="flex items-center justify-between gap-2">
      <h1 class="text-xl sm:text-2xl font-bold text-content">
        {{ $t('plugins.newtonCollimation.title') }}
      </h1>
      <div class="flex gap-2">
        <button
          v-if="!status?.running"
          class="tns-btn-primary w-auto! min-h-touch px-4"
          :disabled="store.pending || !store.connected"
          @click="store.start()"
        >
          {{ $t('plugins.newtonCollimation.start') }}
        </button>
        <button
          v-else
          class="tns-btn-secondary w-auto! min-h-touch px-4"
          :disabled="store.pending"
          @click="store.stop()"
        >
          {{ $t('plugins.newtonCollimation.stop') }}
        </button>
      </div>
    </div>

    <section v-if="store.notInstalled" class="tns-card space-y-2">
      <p class="text-sm text-status-warn">{{ $t('plugins.newtonCollimation.notReachable') }}</p>
      <div class="flex items-center gap-2">
        <label class="text-sm text-content-muted" for="nc-port">{{ $t('plugins.newtonCollimation.port') }}</label>
        <input id="nc-port" v-model.number="port" type="number" class="tns-input w-28" />
        <button class="tns-btn-secondary w-auto! min-h-touch px-3" @click="savePort">
          {{ $t('plugins.newtonCollimation.retry') }}
        </button>
      </div>
    </section>

    <template v-else>
      <section class="tns-card space-y-1">
        <p class="text-sm text-content">{{ status?.status }}</p>
        <p v-if="store.error" class="text-sm text-status-warn">{{ $t('plugins.newtonCollimation.error') }}: {{ errorText }}</p>
        <p class="text-sm text-content-muted">
          {{ $t('plugins.newtonCollimation.focus') }}: {{ fmtFocus(status?.focusMM) }}
          <span v-if="status?.focusMeasuredMM != null">
            · {{ $t('plugins.newtonCollimation.fromDonuts') }} {{ fmtFocus(status.focusMeasuredMM) }}
          </span>
        </p>
        <p class="text-sm text-content-muted">
          {{ $t('plugins.newtonCollimation.mode') }}:
          {{ status?.measMode ? $t(`plugins.newtonCollimation.modes.${status.measMode === 'single' && status.calibrationUsed ? 'singleCal' : status.measMode}`) : '–' }}
          · {{ status?.windowFrames ?? 0 }} {{ $t('plugins.newtonCollimation.frames') }}
        </p>
        <p v-if="status?.optics" class="text-sm" :class="status.optics.usesDefaults ? 'text-status-warn' : 'text-content-muted'">
          {{ $t('plugins.newtonCollimation.optics') }}: f = {{ status.optics.focalLengthMM.toFixed(0) }} mm ({{ src(status.optics.focalLengthSource) }}),
          f/{{ status.optics.fRatio.toFixed(2) }} ({{ src(status.optics.fRatioSource) }}),
          {{ status.optics.pixelSizeUm.toFixed(2) }} µm ({{ src(status.optics.pixelSizeSource) }})
        </p>
        <div class="flex flex-wrap gap-2 pt-2">
          <button
            v-if="isAuto"
            class="tns-btn-secondary w-auto! min-h-touch px-3"
            :disabled="store.pending"
            @click="store.remeasure()"
          >
            {{ $t('plugins.newtonCollimation.remeasure') }}
          </button>
          <button class="tns-btn-secondary w-auto! min-h-touch px-3" :disabled="store.pending" @click="store.reset()">
            {{ $t('plugins.newtonCollimation.turned') }}
          </button>
          <!-- the automatic workflow drives the focuser itself -->
          <button
            v-if="!isAuto"
            class="tns-btn-secondary w-auto! min-h-touch px-3"
            :disabled="store.pending"
            @click="store.flip()"
          >
            {{ $t('plugins.newtonCollimation.otherSide') }}
          </button>
        </div>
      </section>

      <!-- workflow: automatic (measure, then adjust) or manual focuser -->
      <section class="tns-card space-y-2">
        <div class="flex flex-wrap items-center gap-2">
          <span class="text-sm text-content-muted">{{ $t('plugins.newtonCollimation.workflow') }}</span>
          <button
            v-for="opt in workflowOptions"
            :key="opt.value"
            class="w-auto! min-h-touch px-3"
            :class="workflowValue === opt.value ? 'tns-btn-primary' : 'tns-btn-secondary'"
            :disabled="store.pending"
            @click="setWorkflow(opt.value)"
          >
            {{ $t(`plugins.newtonCollimation.${opt.label}`) }}
          </button>
        </div>
        <template v-if="wf">
          <p class="text-sm text-content">
            <b>{{ phaseHead }}</b>
            <span class="text-content-muted"> {{ phaseSub }}</span>
          </p>
          <div v-if="wf.phase === 'measure' && wf.progress" class="h-2 w-full rounded-full bg-black/30" role="progressbar"
               :aria-valuenow="wf.progress.done" :aria-valuemax="wf.progress.total" :aria-label="$t('plugins.newtonCollimation.measureProgress')">
            <div class="h-2 rounded-full bg-accent-action" :style="{ width: `${progressPct}%` }" />
          </div>
          <p v-if="isAuto && wf.calibrated" class="text-sm text-status-ok">
            ✓ {{ $t('plugins.newtonCollimation.calibrated') }}<span v-if="isNum(wf.calErr)"> (±{{ fmtNum(wf.calErr, 2) }} mm)</span>
          </p>
        </template>
        <!-- shake protection -->
        <div v-if="stab" class="flex items-center gap-2 text-sm">
          <span class="h-2.5 w-2.5 shrink-0 rounded-full" :class="stabClass" />
          <span class="text-content">{{ stabText }}</span>
        </div>
        <p v-if="stab?.recentReset" class="text-sm font-semibold text-status-warn">{{ $t('plugins.newtonCollimation.stability.reset') }}</p>
      </section>

      <img
        v-if="status?.frameNo"
        :src="previewUrl"
        class="w-full rounded-control border border-line bg-black"
        :alt="$t('plugins.newtonCollimation.preview')"
      />

      <section class="grid grid-cols-2 gap-2">
        <div class="tns-card">
          <p class="text-xs text-content-muted">{{ $t('plugins.newtonCollimation.axisOffset') }}</p>
          <p class="text-lg font-semibold text-content">{{ fmtLen(status?.comaFreePointMM, 'mm', status?.toleranceMM) }}</p>
        </div>
        <div class="tns-card">
          <p class="text-xs text-content-muted">{{ $t('plugins.newtonCollimation.tilt') }}</p>
          <p class="text-lg font-semibold text-content">{{ fmtLen(status?.focalPlaneTiltMrad, 'mrad', status?.toleranceMrad) }}</p>
        </div>
        <div class="tns-card">
          <p class="text-xs text-content-muted">{{ $t('plugins.newtonCollimation.residualComa') }}</p>
          <p class="text-lg font-semibold text-content">{{ fmtComa(status?.corrector) }}</p>
        </div>
        <div class="tns-card">
          <p class="text-xs text-content-muted">{{ $t('plugins.newtonCollimation.cornerFocus') }}</p>
          <p class="text-lg font-semibold text-content">{{ fmtCorner(status?.corrector) }}</p>
        </div>
      </section>

      <section v-if="status?.tips?.length" class="tns-card space-y-2">
        <h2 class="font-semibold text-content">{{ $t('plugins.newtonCollimation.assistant') }}</h2>
        <div v-for="tip in status.tips" :key="tip.index" class="flex items-start gap-2">
          <span
            class="mt-1.5 h-2.5 w-2.5 shrink-0 rounded-full"
            :class="tip.level === 'warn' ? 'bg-status-warn' : tip.level === 'info' ? 'bg-accent-action' : 'bg-status-ok'"
          />
          <p class="flex-1 text-sm text-content"><b>{{ areaText(tip.area) }}:</b> {{ tipText(tip) }}</p>
          <button
            v-if="tip.actionLabel"
            class="tns-btn-secondary w-auto! min-h-touch px-3 text-sm"
            :disabled="store.pending"
            @click="store.applyTip(tip.index)"
          >
            {{ actionText(tip) }}
          </button>
        </div>
      </section>

      <section v-for="mirror in mirrors" :key="mirror.key" class="tns-card space-y-2">
        <h2 class="font-semibold text-content">{{ $t(`plugins.newtonCollimation.${mirror.key}`) }}</h2>
        <p class="text-xs text-content-muted">{{ $t(`plugins.newtonCollimation.${mirror.key}Hint`) }}</p>
        <div v-if="!status?.advice" class="text-sm text-content-muted">{{ $t('plugins.newtonCollimation.measuring') }}</div>
        <div
          v-for="s in status?.advice?.[mirror.key] ?? []"
          :key="s.label"
          class="grid grid-cols-[2rem_5rem_6rem_1fr] items-center gap-2"
        >
          <span class="text-lg font-bold text-content">{{ s.label }}</span>
          <span class="text-lg font-semibold" :class="s.quiet ? 'text-content-muted' : 'text-content'">
            {{ s.quiet ? '≈ 0°' : fmtDeg(s.deg) }}
          </span>
          <span class="text-sm text-content">{{ s.quiet ? '' : direction(mirror.key, s.deg) }}</span>
          <span class="text-xs text-content-muted">{{ isNum(s.errDeg) ? `± ${s.errDeg.toFixed(1)}°` : '' }}</span>
        </div>
      </section>

      <section class="tns-card space-y-2">
        <h2 class="font-semibold text-content">{{ $t('plugins.newtonCollimation.capture') }}</h2>
        <div class="grid grid-cols-2 gap-2 sm:grid-cols-3">
          <label class="text-sm text-content-muted">
            {{ $t('plugins.newtonCollimation.defocus') }}
            <input v-model.number="form.defocusMM" type="number" step="0.1" class="tns-input w-full" />
          </label>
          <label class="text-sm text-content-muted">
            {{ $t('plugins.newtonCollimation.exposure') }}
            <input v-model.number="form.exposureSeconds" type="number" step="0.5" class="tns-input w-full" />
          </label>
          <label class="text-sm text-content-muted">
            {{ $t('plugins.newtonCollimation.workflow') }}
            <select v-model.number="form.workflow" class="tns-input w-full">
              <option :value="0">{{ $t('plugins.newtonCollimation.wfAuto') }}</option>
              <option :value="1">{{ $t('plugins.newtonCollimation.wfManual') }}</option>
            </select>
          </label>
        </div>
        <details class="pt-1">
          <summary class="cursor-pointer text-sm text-content-muted">{{ $t('plugins.newtonCollimation.overrideTitle') }}</summary>
          <p class="text-xs text-content-muted py-1">{{ $t('plugins.newtonCollimation.overrideHint') }}</p>
          <div class="grid grid-cols-2 gap-2 sm:grid-cols-4">
            <label class="text-sm text-content-muted">
              {{ $t('plugins.newtonCollimation.focalLength') }}
              <input v-model.number="form.focalLengthOverride" type="number" step="1" min="0" class="tns-input w-full" />
            </label>
            <label class="text-sm text-content-muted">
              {{ $t('plugins.newtonCollimation.fRatio') }}
              <input v-model.number="form.fRatioOverride" type="number" step="0.01" min="0" class="tns-input w-full" />
            </label>
            <label class="text-sm text-content-muted">
              {{ $t('plugins.newtonCollimation.pixelSize') }}
              <input v-model.number="form.pixelSizeOverride" type="number" step="0.01" min="0" class="tns-input w-full" />
            </label>
            <label class="text-sm text-content-muted">
              {{ $t('plugins.newtonCollimation.correctorFactor') }}
              <input v-model.number="form.correctorFactor" type="number" step="0.01" min="0.1" class="tns-input w-full" />
            </label>
          </div>
        </details>
        <button class="tns-btn-primary w-auto! min-h-touch px-4" :disabled="store.pending" @click="store.saveSettings({ ...form })">
          {{ $t('plugins.newtonCollimation.save') }}
        </button>
      </section>
    </template>
  </div>
</template>

<script setup>
import { computed, onMounted, onUnmounted, reactive, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useCollimationStore } from '../store/collimationStore';
import { collimationClient, getPort, setPort } from '../utils/collimationClient';

const { t, te, locale } = useI18n();
const store = useCollimationStore();
const status = computed(() => store.status);
const port = ref(getPort());
const form = reactive({
  defocusMM: 1.5,
  exposureSeconds: 2,
  workflow: 0,
  focalLengthOverride: 0,
  fRatioOverride: 0,
  pixelSizeOverride: 0,
  correctorFactor: 1,
});
const mirrors = [{ key: 'primary' }, { key: 'secondary' }];

const previewUrl = computed(() => collimationClient.previewUrl(status.value?.frameNo ?? 0));
// axios error: prefer the plugin's own message ({ ok: false, error })
const errorText = computed(() => store.error?.response?.data?.error ?? store.error?.message ?? String(store.error));

watch(
  () => store.settings,
  (s) => {
    if (s) {
      Object.assign(form, {
        defocusMM: s.defocusMM,
        exposureSeconds: s.exposureSeconds,
        workflow: s.workflow ?? s.focusPlan ?? 0,
        focalLengthOverride: s.focalLengthOverride ?? 0,
        fRatioOverride: s.fRatioOverride ?? 0,
        pixelSizeOverride: s.pixelSizeOverride ?? 0,
        correctorFactor: s.correctorFactor ?? 1,
      });
    }
  },
  { immediate: true }
);

const wf = computed(() => status.value?.workflow ?? null);
const stab = computed(() => status.value?.stability ?? null);
const isAuto = computed(() => (wf.value ? wf.value.mode === 'auto' : (store.settings?.workflow ?? 0) === 0));
const workflowValue = computed(() => (isAuto.value ? 0 : 1));
const workflowOptions = [
  { value: 0, label: 'wfAuto' },
  { value: 1, label: 'wfManual' },
];
function setWorkflow(value) {
  form.workflow = value;
  store.saveSettings({ workflow: value });
}
const progressPct = computed(() => {
  const p = wf.value?.progress;
  return p && p.total ? Math.min(100, (100 * (p.done ?? 0)) / p.total) : 0;
});
const phaseHead = computed(() => {
  const w = wf.value;
  if (!w || w.mode !== 'auto') return t('plugins.newtonCollimation.phase.manual');
  if (w.phase === 'measure') return t('plugins.newtonCollimation.phase.measure', { done: w.progress?.done ?? 0, total: w.progress?.total ?? '…' });
  return t('plugins.newtonCollimation.phase.adjust');
});
const phaseSub = computed(() => {
  const w = wf.value;
  if (!w || w.mode !== 'auto') return t('plugins.newtonCollimation.phase.manualSub');
  if (w.phase === 'measure') return t('plugins.newtonCollimation.phase.measureSub');
  if (w.refining) return t('plugins.newtonCollimation.phase.refining');
  return t('plugins.newtonCollimation.phase.adjustSub', { focus: fmtFocus((w.home ?? 1) * (w.distanceMM ?? 0)) });
});
const stabClass = computed(() =>
  stab.value?.state === 'disturbed' ? 'bg-status-warn' : stab.value?.state === 'settling' ? 'bg-accent-action' : 'bg-status-ok'
);
const stabText = computed(() => {
  const s = stab.value;
  if (!s) return '';
  if (s.state === 'disturbed') {
    const detail =
      s.reason === 'shift'
        ? s.shiftArcsec == null
          ? t('plugins.newtonCollimation.stability.lost')
          : t('plugins.newtonCollimation.stability.shift', { a: fmtNum(s.shiftArcsec, 1) })
        : s.reason === 'smear'
          ? t('plugins.newtonCollimation.stability.smear')
          : '';
    return t('plugins.newtonCollimation.stability.disturbed') + (detail ? ` (${detail})` : '');
  }
  if (s.state === 'settling') return t('plugins.newtonCollimation.stability.settling', { n: s.settled ?? 0, m: s.needed ?? 0 });
  return t('plugins.newtonCollimation.stability.stable');
});

// Tip texts: translated here from tip.id + tip.params (plugins.newtonCollimation.tips.<id>); texts with a
// condition have variants (.out/.in for the focuser direction, .sysTol/.sys/.plain for meas.single).
// Unknown ids (newer plugin) fall back to the plugin's own text, which comes in de or en.
function tipKey(tip) {
  const p = tip.params ?? {};
  let key = `plugins.newtonCollimation.tips.${tip.id}`;
  if (typeof p.outwards === 'boolean') key += p.outwards ? '.out' : '.in';
  else if (tip.id === 'meas.single') key += p.sys ? (p.tol ? '.sysTol' : '.sys') : '.plain';
  return key;
}
function tipText(tip) {
  if (!tip.id) return tip.text;
  const key = tipKey(tip);
  return te(key) || te(key, 'en') ? t(key, tip.params ?? {}) : tip.text;
}
function areaText(area) {
  const key = `plugins.newtonCollimation.areas.${area}`;
  return te(key) || te(key, 'en') ? t(key) : area;
}
function actionText(tip) {
  const flip = tip.id === 'meas.single' || tip.id === 'meas.two';
  return t(flip ? 'plugins.newtonCollimation.otherSide' : 'plugins.newtonCollimation.apply');
}
// the plugin formats numbers in the requested language: reconnect when the TNS language changes
watch(locale, () => store.relang());

function savePort() {
  setPort(port.value);
  store.attach();
}

// the plugin sends null for values it cannot compute (e.g. no donuts yet)
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

function src(source) {
  return t(`plugins.newtonCollimation.sources.${source}`);
}
// decimal comma for German, like the plugin's own texts
function fmtNum(v, digits) {
  const s = Number(v).toFixed(digits);
  return String(locale.value ?? '').toLowerCase().startsWith('de') ? s.replace('.', ',') : s;
}
function fmtFocus(mm) {
  if (!isNum(mm)) return '–';
  return `${mm > 0 ? '+' : mm < 0 ? '−' : '±'}${fmtNum(Math.abs(mm), 2)} mm`;
}
function fmtLen(v, unit, tol) {
  if (!isNum(v?.length)) return '–';
  return `${v.length.toFixed(2)} ${unit}${isNum(tol) && v.length < tol ? ' ✓' : ''}`;
}
function fmtDeg(deg) {
  if (!isNum(deg)) return '–';
  const a = Math.abs(deg);
  return `${a.toFixed(a < 10 ? 1 : 0)}°`;
}
function fmtComa(c) {
  if (!isNum(c?.residualComa)) return '–';
  const pc = c.residualComa * 100;
  if (Math.abs(pc) < Math.max(1, 2 * (c.residualComaErr ?? 0) * 100)) return '≈ 0 % ✓';
  return `${pc > 0 ? '+' : '−'}${Math.abs(pc).toFixed(0)} % ${t(pc > 0 ? 'plugins.newtonCollimation.under' : 'plugins.newtonCollimation.over')}`;
}
function fmtCorner(c) {
  if (!isNum(c?.cornerDefocusUm)) return '–';
  return `${c.cornerDefocusUm >= 0 ? '+' : '−'}${Math.abs(c.cornerDefocusUm).toFixed(0)} µm`;
}
// Positive degrees move that point of the mirror (primary) or holder (secondary) towards the sky.
function direction(mirror, deg) {
  const adv = status.value?.advice;
  const cwUp = mirror === 'primary' ? adv?.primaryClockwiseMovesForward !== false : adv?.secondaryClockwisePushesDown === false;
  const cw = (deg > 0) === cwUp;
  return cw ? t('plugins.newtonCollimation.clockwise') : t('plugins.newtonCollimation.counterClockwise');
}

onMounted(() => store.attach());
onUnmounted(() => store.detach());
</script>
