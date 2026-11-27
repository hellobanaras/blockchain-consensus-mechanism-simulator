import { fmtMs, html, text } from './util.js';
import { isAlert } from './model.js';

export const SPEEDS = [0.05, 0.1, 0.25, 0.5, 1, 2, 4, 8, 16];
const CHIPS = [0.25, 0.5, 1, 2, 4, 8];

const ICONS = {
  start: 'M5 4h2v16H5zM20 4v16L9 12z',
  back: 'M18 4v16L7 12zM5 4h2v16H5z',
  play: 'M7 4v16l13-8z',
  pause: 'M6 4h4v16H6zM14 4h4v16h-4z',
  step: 'M6 4v16l11-8zM17 4h2v16h-2z',
  live: 'M4 4v16l9-8zM13 4v16l9-8z',
  present: 'M4 4h6v2H6v4H4zM14 4h6v6h-2V6h-4zM4 14h2v4h4v2H4zM18 14h2v6h-6v-2h4z'
};

export function icon(name) {
  return `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${ICONS[name]}"/></svg>`;
}

/** Playback controls and the event-density timeline. */
export class Transport {
  constructor(root, actions) {
    this.actions = actions;
    this.el = html('div', 'th-transport', root);
    const buttons = html('div', 'tp-buttons', this.el);
    this.btn = {};
    const button = (key, label, onClick, cls = '') => {
      const b = html('button', `tp-btn ${cls}`, buttons);
      b.type = 'button';
      b.innerHTML = icon(key);
      b.title = label;
      b.setAttribute('aria-label', label);
      b.addEventListener('click', onClick);
      this.btn[key] = b;
      return b;
    };
    button('start', 'Back to the first round (Home)', () => actions.toStart());
    button('back', 'Previous event (←)', () => actions.stepEvent(-1));
    this.playBtn = button('play', 'Play or pause (Space)', () => actions.togglePlay(), 'primary');
    button('step', 'Next event (→); next round when live', () => actions.stepEvent(1));
    button('live', 'Jump to the latest moment (End)', () => actions.toEnd());

    const time = html('div', 'tp-time', this.el);
    this.time = html('span', 't mono', time);
    this.sub = html('span', 'sub', time);

    const right = html('div', 'tp-right', this.el);
    this.speed = html('div', 'tp-speed', right);
    this.speed.setAttribute('role', 'group');
    this.speed.setAttribute('aria-label', 'Playback speed');
    this.chips = CHIPS.map(rate => {
      const b = html('button', null, this.speed, rate < 1 ? `${rate}×` : `${rate}×`);
      b.type = 'button';
      b.addEventListener('click', () => actions.setRate(rate));
      return { rate, b };
    });
    this.autoPace = this.toggle(right, 'Auto-pace', 'Slow down around events so messages stay visible', v => actions.setAutoPace(v));
    this.batch = this.toggle(right, 'Skip animation', 'Run rounds at full speed without animating them', v => actions.setBatch(v));

    this.track = html('div', 'tp-track', this.el);
    this.canvas = html('canvas', null, this.track);
    this.track.setAttribute('role', 'slider');
    this.track.setAttribute('aria-label', 'Timeline');
    this.track.tabIndex = -1;
    this.cache = null;
    this.cacheKey = null;
    let dragging = false;
    const seek = ev => {
      const rect = this.track.getBoundingClientRect();
      const f = Math.min(Math.max((ev.clientX - rect.left) / rect.width, 0), 1);
      actions.seekFraction(f);
    };
    this.track.addEventListener('pointerdown', ev => {
      dragging = true;
      this.track.setPointerCapture(ev.pointerId);
      seek(ev);
    });
    this.track.addEventListener('pointermove', ev => { if (dragging) seek(ev); });
    this.track.addEventListener('pointerup', () => { dragging = false; });
    this.resize = new ResizeObserver(() => { this.cacheKey = null; });
    this.resize.observe(this.track);
  }

  toggle(root, label, title, onChange) {
    const wrap = html('label', 'tp-toggle', root);
    wrap.title = title;
    const input = html('input', null, wrap);
    input.type = 'checkbox';
    input.addEventListener('change', () => onChange(input.checked));
    wrap.append(label);
    return { wrap, input };
  }

  render(state) {
    const { t, timeline, world, paused, userRate, autoPace, batch, live, reviewing, canControl, colors } = state;
    this.playBtn.innerHTML = icon(paused ? 'play' : 'pause');
    const round = world?.round;
    text(this.time, round ? `t = ${fmtMs(t)}` : '–');
    const parts = [];
    if (round) {
      parts.push(`round ${round.r}`);
      parts.push(`+${fmtMs(t - round.t0)} of ${fmtMs(round.t1 - round.t0)}`);
      parts.push(`${world.messages} msgs`);
    }
    if (reviewing) parts.push('reviewing history');
    text(this.sub, parts.join(' · '));
    for (const { rate, b } of this.chips) {
      b.setAttribute('aria-pressed', String(Math.abs(rate - userRate) < 1e-6));
      b.disabled = live && !reviewing && !canControl;
    }
    this.autoPace.input.checked = autoPace;
    this.autoPace.input.disabled = live && !reviewing && !canControl;
    this.batch.wrap.hidden = !live || reviewing;
    this.batch.input.checked = batch;
    this.batch.input.disabled = !canControl;
    this.btn.play.disabled = live && !reviewing && !canControl;
    this.btn.live.disabled = live ? !reviewing : t >= timeline.end - 1e-6;
    this.drawTrack(timeline, t, colors, live && !reviewing);
  }

  drawTrack(timeline, t, colors, atLiveEdge) {
    const rect = this.track.getBoundingClientRect();
    const dpr = window.devicePixelRatio || 1;
    const w = Math.max(1, Math.round(rect.width * dpr));
    const h = Math.max(1, Math.round(rect.height * dpr));
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
    }
    const key = `${timeline.version}:${w}:${h}:${colors.key}`;
    if (key !== this.cacheKey) {
      this.cacheKey = key;
      this.cache = this.paintStatic(timeline, w, h, dpr, colors);
    }
    const ctx = this.canvas.getContext('2d');
    ctx.clearRect(0, 0, w, h);
    if (this.cache) ctx.drawImage(this.cache, 0, 0);
    if (timeline.empty) return;
    const span = Math.max(timeline.end - timeline.start, 1);
    const x = (t - timeline.start) / span * w;
    ctx.fillStyle = colors.ink;
    ctx.fillRect(Math.round(x - dpr), 0, 2 * dpr, h);
    ctx.beginPath();
    ctx.arc(x, h / 2, 5 * dpr, 0, Math.PI * 2);
    ctx.fillStyle = atLiveEdge ? colors.alert : colors.proto;
    ctx.fill();
    this.track.setAttribute('aria-valuetext', fmtMs(t));
  }

  paintStatic(timeline, w, h, dpr, colors) {
    const canvas = document.createElement('canvas');
    canvas.width = w;
    canvas.height = h;
    const ctx = canvas.getContext('2d');
    if (timeline.empty) return canvas;
    const start = timeline.start;
    const span = Math.max(timeline.end - start, 1);
    const X = v => (v - start) / span * w;
    const mid = h * 0.56;
    timeline.rounds.forEach((round, i) => {
      const x0 = X(round.t0);
      const x1 = X(round.t1);
      ctx.fillStyle = i % 2 ? colors.band2 : colors.band1;
      ctx.fillRect(x0, h * 0.18, Math.max(1, x1 - x0), h * 0.76);
      if (x1 - x0 > 34 * dpr) {
        ctx.fillStyle = colors.muted;
        ctx.font = `${10 * dpr}px ${colors.font}`;
        ctx.fillText(`r${round.r}`, x0 + 4 * dpr, h * 0.18 + 11 * dpr);
      }
    });
    const bins = new Float32Array(Math.max(1, Math.floor(w / (3 * dpr))));
    for (const round of timeline.rounds) {
      for (const e of round.ev) {
        if (e.k === 'TimerStart' || e.k === 'RoundStart' || e.k === 'RoundEnd') continue;
        const b = Math.min(bins.length - 1, Math.max(0, Math.floor(X(e.t) / w * bins.length)));
        bins[b]++;
      }
    }
    const peak = Math.max(...bins, 1);
    ctx.fillStyle = colors.density;
    const bw = w / bins.length;
    bins.forEach((v, i) => {
      if (!v) return;
      const bh = Math.max(2 * dpr, Math.log1p(v) / Math.log1p(peak) * h * 0.5);
      ctx.fillRect(i * bw, mid + h * 0.3 - bh, Math.max(1, bw - dpr), bh);
    });
    for (const round of timeline.rounds) {
      for (const e of round.marks) {
        const x = X(e.t);
        ctx.fillStyle = isAlert(e) ? colors.alert : colors.proto;
        ctx.beginPath();
        ctx.moveTo(x, h * 0.16);
        ctx.lineTo(x - 4 * dpr, 0);
        ctx.lineTo(x + 4 * dpr, 0);
        ctx.closePath();
        ctx.fill();
      }
    }
    return canvas;
  }

  dispose() { this.resize.disconnect(); }
}
