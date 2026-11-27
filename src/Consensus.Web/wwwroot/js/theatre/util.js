const NS = 'http://www.w3.org/2000/svg';

export function svg(tag, attrs, parent) {
  const el = document.createElementNS(NS, tag);
  if (attrs) for (const k in attrs) el.setAttribute(k, attrs[k]);
  if (parent) parent.appendChild(el);
  return el;
}

export function html(tag, className, parent, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text != null) el.textContent = text;
  if (parent) parent.appendChild(el);
  return el;
}

/** Sets an attribute only when it changes; SVG attribute writes are the hot path. */
export function attr(el, name, value) {
  const key = `_a_${name}`;
  if (el[key] === value) return;
  el[key] = value;
  el.setAttribute(name, value);
}

export function text(el, value) {
  if (el._t === value) return;
  el._t = value;
  el.textContent = value;
}

export function toggle(el, cls, on) {
  const key = `_c_${cls}`;
  if (el[key] === on) return;
  el[key] = on;
  el.classList.toggle(cls, on);
}

const circlePath = s => `M${-s} 0a${s} ${s} 0 1 0 ${2 * s} 0a${s} ${s} 0 1 0 ${-2 * s} 0Z`;

export function glyphPath(kind, s) {
  switch (kind) {
    case 'block': {
      const r = s * 0.3;
      const a = s * 1.05;
      return `M${-a + r} ${-a}H${a - r}Q${a} ${-a} ${a} ${-a + r}V${a - r}Q${a} ${a} ${a - r} ${a}H${-a + r}Q${-a} ${a} ${-a} ${a - r}V${-a + r}Q${-a} ${-a} ${-a + r} ${-a}Z`;
    }
    case 'diamond': return `M0 ${-s * 1.3}L${s * 1.3} 0L0 ${s * 1.3}L${-s * 1.3} 0Z`;
    case 'triangle': return `M0 ${-s * 1.25}L${s * 1.15} ${s * 0.85}L${-s * 1.15} ${s * 0.85}Z`;
    case 'drop': return `M${-s} ${-s}L${s} ${s}M${s} ${-s}L${-s} ${s}`;
    default: return circlePath(s);
  }
}

/** Message phase → glyph, per the design system: shape and colour both carry meaning. */
export const PHASE_GLYPH = {
  'pre-prepare': 'solid',
  prepare: 'ring',
  commit: 'diamond',
  'view-change': 'triangle',
  'new-view': 'triangle',
  block: 'block',
  attest: 'vote',
  vote: 'vote'
};

export const PHASE_LABEL = {
  'pre-prepare': 'PRE-PREPARE',
  prepare: 'PREPARE',
  commit: 'COMMIT',
  'view-change': 'VIEW-CHANGE',
  'new-view': 'NEW-VIEW',
  block: 'block',
  attest: 'attestation',
  vote: 'vote'
};

export function arcPath(r, fraction, startDeg = -90) {
  const f = Math.max(0, Math.min(1, fraction));
  if (f <= 0) return '';
  if (f >= 0.9999) return circlePath(r);
  const a0 = startDeg * Math.PI / 180;
  const a1 = a0 + f * Math.PI * 2;
  const large = f > 0.5 ? 1 : 0;
  return `M${(r * Math.cos(a0)).toFixed(2)} ${(r * Math.sin(a0)).toFixed(2)}A${r} ${r} 0 ${large} 1 ${(r * Math.cos(a1)).toFixed(2)} ${(r * Math.sin(a1)).toFixed(2)}`;
}

export function slicePath(cx, cy, r, a0, a1) {
  if (a1 - a0 >= Math.PI * 2 - 1e-6) return `M${cx - r} ${cy}a${r} ${r} 0 1 0 ${2 * r} 0a${r} ${r} 0 1 0 ${-2 * r} 0Z`;
  const large = a1 - a0 > Math.PI ? 1 : 0;
  const x0 = cx + r * Math.cos(a0);
  const y0 = cy + r * Math.sin(a0);
  const x1 = cx + r * Math.cos(a1);
  const y1 = cy + r * Math.sin(a1);
  return `M${cx} ${cy}L${x0.toFixed(2)} ${y0.toFixed(2)}A${r} ${r} 0 ${large} 1 ${x1.toFixed(2)} ${y1.toFixed(2)}Z`;
}

function bezier(x1, y1, x2, y2) {
  const cx = 3 * x1, bx = 3 * (x2 - x1) - cx, ax = 1 - cx - bx;
  const cy = 3 * y1, by = 3 * (y2 - y1) - cy, ay = 1 - cy - by;
  const sx = t => ((ax * t + bx) * t + cx) * t;
  const dx = t => (3 * ax * t + 2 * bx) * t + cx;
  const sy = t => ((ay * t + by) * t + cy) * t;
  return x => {
    if (x <= 0) return 0;
    if (x >= 1) return 1;
    let t = x;
    for (let i = 0; i < 6; i++) {
      const err = sx(t) - x;
      if (Math.abs(err) < 1e-5) break;
      const d = dx(t);
      if (Math.abs(d) < 1e-6) break;
      t -= err / d;
    }
    t = Math.min(1, Math.max(0, t));
    return sy(t);
  };
}

export const easeOut = bezier(0.16, 1, 0.3, 1);
export const easeTravel = bezier(0.65, 0, 0.35, 1);

export const clamp = (x, a, b) => Math.min(Math.max(x, a), b);

export function fmtMs(ms) {
  if (ms == null || !Number.isFinite(ms)) return '–';
  const a = Math.abs(ms);
  if (a < 1000) return `${ms.toFixed(a < 10 ? 1 : 0)} ms`;
  if (a < 60000) return `${(ms / 1000).toFixed(a < 10000 ? 2 : 1)} s`;
  const m = Math.floor(a / 60000);
  const s = (a - m * 60000) / 1000;
  return `${ms < 0 ? '-' : ''}${m}:${s.toFixed(1).padStart(4, '0')}`;
}

export const pct = (x, digits = 0) => `${(x * 100).toFixed(digits)}%`;

export function fmtCount(x) {
  if (x < 1e3) return x.toFixed(0);
  const units = ['', 'k', 'M', 'G', 'T', 'P', 'E', 'Z'];
  const e = Math.min(Math.floor(Math.log10(x) / 3), units.length - 1);
  return `${(x / 10 ** (e * 3)).toFixed(1)}${units[e]}`;
}

export function fmtRate(rate) {
  if (!rate) return 'paused';
  if (rate >= 0.995 && rate <= 1.005) return 'real time';
  if (rate < 1) return `${(1 / rate).toFixed(1 / rate >= 10 ? 0 : 1)}× slower`;
  return `${rate.toFixed(rate >= 10 ? 0 : 1)}× faster`;
}

export function legendGlyph(kind) {
  const el = svg('svg', { viewBox: '-8 -8 16 16', 'aria-hidden': 'true' });
  const g = svg('g', { class: `pk ${kind}` }, el);
  svg('path', { class: 'g', d: glyphPath(kind, 5) }, g);
  return el;
}

/** Mulberry32: a tiny seeded PRNG for decorative samples that must replay identically. */
export function prng(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}
