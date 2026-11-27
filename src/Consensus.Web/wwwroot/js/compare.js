import { SharedClock } from './theatre/clock.js';
import { create as createTheatre, MAJOR } from './theatre/theatre.js';
import { isAlert } from './theatre/model.js';
import { icon, SPEEDS } from './theatre/transport.js';
import { fmtMs, fmtRate, html, text } from './theatre/util.js';

const CHIPS = [0.25, 0.5, 1, 2, 4, 8];
const LANE = 20;
const TOP = 14;
const MIN_CELL = 300;
const GAP = 12;
const REPORT_MS = 250;

const seconds = ms => `${+(ms / 1000).toFixed(1)} s`;

/** Several compact theatres on one shared clock, with a transport whose track has a lane per run. */
export function create(root, options = {}, dotnet = null) {
  const compare = new Compare(root, options, dotnet);
  const handle = {
    setTheme: theme => compare.setTheme(theme),
    play: () => compare.clock.play(),
    pause: () => compare.clock.pause(),
    seek: t => compare.clock.seek(t),
    setRate: rate => compare.setRate(rate),
    now: () => compare.snapshot(),
    dispose: () => compare.dispose()
  };
  root.__compare = handle;
  return handle;
}

class Compare {
  constructor(root, options, dotnet) {
    this.root = root;
    this.options = options;
    this.dotnet = dotnet;
    this.clock = new SharedClock();
    this.runs = options.runs ?? [];
    this.fault = options.fault ?? null;
    this.started = false;
    this.sentT = null;
    this.sentAt = 0;
    this.colors = null;
    root.classList.add('cmp');
    root.tabIndex = 0;
    root.setAttribute('role', 'application');
    root.setAttribute('aria-roledescription', 'protocol comparison');
    root.setAttribute('aria-label',
      `${this.runs.map(r => r.protocol).join(', ')} on one clock. Space plays or pauses, the arrow keys step through events, P presents full screen.`);
    root.style.setProperty('--lanes', String(Math.max(this.runs.length, 1)));
    root.dataset.theme = options.theme === 'dark' ? 'dark' : 'light';

    this.grid = html('div', 'cmp-grid', root);
    this.theatres = this.runs.map(run => {
      const cell = html('div', null, this.grid);
      const handle = createTheatre(cell, {
        mode: 'replay',
        compact: true,
        clock: this.clock,
        title: run.title,
        theme: root.dataset.theme,
        traceUrl: run.traceUrl,
        autoplay: false,
        emptyText: `Loading ${run.protocol}…`
      });
      return { run, cell, handle };
    });
    this.buildTransport();

    this.onKey = ev => this.key(ev);
    root.addEventListener('keydown', this.onKey);
    this.onFullscreen = () => {
      root.classList.toggle('presenting', document.fullscreenElement === root);
      this.layout();
    };
    document.addEventListener('fullscreenchange', this.onFullscreen);
    this.resize = new ResizeObserver(() => this.layout());
    this.resize.observe(root);
    this.layout();
    this.tick = this.tick.bind(this);
    this.raf = requestAnimationFrame(this.tick);
  }

  buildTransport() {
    const bar = html('div', 'cmp-transport', this.root);
    const buttons = html('div', 'tp-buttons', bar);
    const button = (name, label, onClick, cls = '') => {
      const b = html('button', `tp-btn ${cls}`, buttons);
      b.type = 'button';
      b.innerHTML = icon(name);
      b.title = label;
      b.setAttribute('aria-label', label);
      b.addEventListener('click', onClick);
      return b;
    };
    this.startBtn = button('start', 'Back to the start (Home)', () => this.toStart());
    button('back', 'Previous event in any run (←)', () => this.stepEvent(-1, false));
    this.playBtn = button('play', 'Play or pause every run (Space)', () => this.togglePlay(), 'primary');
    button('step', 'Next event in any run (→)', () => this.stepEvent(1, false));
    this.endBtn = button('live', 'Jump to the end (End)', () => this.toEnd());

    const time = html('div', 'tp-time', bar);
    this.timeEl = html('span', 't mono', time);
    this.subEl = html('span', 'sub', time);
    this.faultEl = html('span', 'cmp-fault', time);
    this.faultEl.hidden = !this.fault;

    const right = html('div', 'tp-right', bar);
    const speed = html('div', 'tp-speed', right);
    speed.setAttribute('role', 'group');
    speed.setAttribute('aria-label', 'Playback speed');
    this.chips = CHIPS.map(rate => {
      const b = html('button', null, speed, `${rate}×`);
      b.type = 'button';
      b.addEventListener('click', () => this.setRate(rate));
      return { rate, b };
    });
    const pace = html('label', 'tp-toggle', right);
    pace.title = 'Slow down around events so messages stay visible';
    this.paceInput = html('input', null, pace);
    this.paceInput.type = 'checkbox';
    this.paceInput.checked = this.clock.autoPace;
    this.paceInput.addEventListener('change', () => {
      this.clock.time();
      this.clock.autoPace = this.paceInput.checked;
    });
    pace.append('Auto-pace');
    const present = html('button', 'tp-btn', right);
    present.type = 'button';
    present.innerHTML = icon('present');
    present.title = 'Present full screen (P)';
    present.setAttribute('aria-label', 'Present full screen');
    present.addEventListener('click', () => this.togglePresent());

    const lanes = html('div', 'cmp-lanes', bar);
    const names = html('div', 'cmp-lane-names', lanes);
    this.laneNames = this.runs.map(run => html('span', null, names, run.protocol));
    this.track = html('div', 'tp-track cmp-track', lanes);
    this.canvas = html('canvas', null, this.track);
    this.track.setAttribute('role', 'slider');
    this.track.setAttribute('aria-label', 'Shared timeline');
    this.track.tabIndex = -1;
    let dragging = false;
    const seek = ev => {
      const rect = this.track.getBoundingClientRect();
      const f = Math.min(Math.max((ev.clientX - rect.left) / rect.width, 0), 1);
      this.clock.seek(this.clock.start + f * (this.clock.end - this.clock.start));
    };
    this.track.addEventListener('pointerdown', ev => {
      if (!this.started) return;
      dragging = true;
      this.track.setPointerCapture(ev.pointerId);
      seek(ev);
    });
    this.track.addEventListener('pointermove', ev => { if (dragging) seek(ev); });
    this.track.addEventListener('pointerup', () => { dragging = false; });
    this.cacheKey = null;
  }

  get ready() {
    const timelines = [...this.clock.timelines.values()];
    return timelines.length === this.runs.length && timelines.length > 0 && timelines.every(t => !t.empty);
  }

  layout() {
    const n = Math.max(this.runs.length, 1);
    const preferred = n <= 3 ? n : n === 4 ? 2 : 3;
    const width = this.root.clientWidth || window.innerWidth;
    const cols = Math.max(1, Math.min(preferred, Math.floor((width + GAP) / (MIN_CELL + GAP))));
    this.root.style.setProperty('--cols', String(cols));
    this.root.style.setProperty('--rows', String(Math.ceil(n / cols)));
    this.cacheKey = null;
  }

  tick() {
    this.raf = requestAnimationFrame(this.tick);
    if (!this.ready) {
      text(this.timeEl, 'Loading…');
      text(this.subEl, `${this.clock.timelines.size} of ${this.runs.length} runs ready`);
      return;
    }
    if (!this.started) this.start();
    const t = this.clock.time();
    this.render(t);
    this.report(t);
  }

  start() {
    this.started = true;
    if (this.options.autoplay === false) return;
    this.visibility = new IntersectionObserver(entries => {
      if (!entries.some(e => e.isIntersecting)) return;
      this.visibility.disconnect();
      this.visibility = null;
      if (this.clock.paused && this.clock.t <= this.clock.start + 1e-6) this.clock.play();
    }, { threshold: 0.35 });
    this.visibility.observe(this.grid);
  }

  /** Tells the page where the shared playhead is, at most four times a second while playing. */
  report(t) {
    if (!this.dotnet || t === this.sentT) return;
    const now = performance.now();
    if (!this.clock.paused && now - this.sentAt < REPORT_MS) return;
    this.sentT = t;
    this.sentAt = now;
    this.dotnet.invokeMethodAsync('OnCompareTime', t).catch(() => {});
  }

  render(t) {
    const clock = this.clock;
    const paused = clock.paused;
    if (this.playBtn._paused !== paused) {
      this.playBtn._paused = paused;
      this.playBtn.innerHTML = icon(paused ? 'play' : 'pause');
    }
    text(this.timeEl, `t = ${fmtMs(t)}`);
    const rate = paused ? 0 : clock.rateAt(t) * clock.userRate;
    text(this.subEl, `of ${fmtMs(clock.end)} · ${fmtRate(rate)}`);
    if (this.fault) {
      const state = t < this.fault.at ? 'upcoming' : t < this.fault.until ? 'active' : 'over';
      if (this.faultEl.dataset.state !== state) this.faultEl.dataset.state = state;
      text(this.faultEl, state === 'upcoming'
        ? `${this.fault.label} at ${seconds(this.fault.at)}`
        : state === 'active'
          ? `${this.fault.label} until ${seconds(this.fault.until)}`
          : `fault over at ${seconds(this.fault.until)}`);
    }
    for (const { rate: r, b } of this.chips) {
      const on = String(Math.abs(r - clock.userRate) < 1e-6);
      if (b.getAttribute('aria-pressed') !== on) b.setAttribute('aria-pressed', on);
    }
    if (this.paceInput.checked !== clock.autoPace) this.paceInput.checked = clock.autoPace;
    this.startBtn.disabled = t <= clock.start + 1e-6;
    this.endBtn.disabled = t >= clock.end - 1e-6;
    this.drawTrack(t);
  }

  readColors() {
    const cs = getComputedStyle(this.root);
    const v = name => cs.getPropertyValue(name).trim();
    return {
      key: this.root.dataset.theme,
      ink: v('--stage-ink'),
      muted: v('--muted'),
      alert: v('--alert'),
      final: v('--final'),
      band: v('--panel-line'),
      font: v('--font') || 'sans-serif',
      lanes: this.theatres.map(({ cell }) => getComputedStyle(cell).getPropertyValue('--proto').trim() || v('--stage-ink'))
    };
  }

  drawTrack(t) {
    const rect = this.track.getBoundingClientRect();
    const dpr = window.devicePixelRatio || 1;
    const w = Math.max(1, Math.round(rect.width * dpr));
    const h = Math.max(1, Math.round(rect.height * dpr));
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
      this.cacheKey = null;
    }
    this.colors ??= this.readColors();
    const versions = [...this.clock.timelines.values()].map(tl => tl.version).join(',');
    const key = `${versions}:${w}:${h}:${this.colors.key}`;
    if (key !== this.cacheKey) {
      this.cacheKey = key;
      this.cache = this.paintLanes(w, h, dpr);
      this.laneNames.forEach((el, i) => { el.style.color = this.colors.lanes[i]; });
    }
    const ctx = this.canvas.getContext('2d');
    ctx.clearRect(0, 0, w, h);
    ctx.drawImage(this.cache, 0, 0);
    const span = Math.max(this.clock.end - this.clock.start, 1);
    const x = (t - this.clock.start) / span * w;
    ctx.fillStyle = this.colors.ink;
    ctx.fillRect(Math.round(x - dpr), 0, 2 * dpr, h);
    ctx.beginPath();
    ctx.arc(x, 6 * dpr, 5 * dpr, 0, Math.PI * 2);
    ctx.fill();
    this.track.setAttribute('aria-valuetext', fmtMs(t));
  }

  paintLanes(w, h, dpr) {
    const canvas = document.createElement('canvas');
    canvas.width = w;
    canvas.height = h;
    const ctx = canvas.getContext('2d');
    const colors = this.colors;
    const start = this.clock.start;
    const span = Math.max(this.clock.end - start, 1);
    const X = v => (v - start) / span * w;
    const lane = LANE * dpr;
    const top = TOP * dpr;

    if (this.fault) {
      ctx.fillStyle = colors.muted;
      ctx.font = `700 ${10 * dpr}px ${colors.font}`;
      ctx.fillText('fault', X(this.fault.at) + 3 * dpr, 10 * dpr);
      ctx.fillRect(X(this.fault.at), 0, dpr, h);
      ctx.fillRect(X(this.fault.until), 0, dpr, h);
    }

    this.theatres.forEach(({ cell }, i) => {
      const timeline = [...this.clock.timelines.entries()].find(([owner]) => owner.root === cell)?.[1];
      const y = top + i * lane;
      const color = colors.lanes[i];
      ctx.globalAlpha = 0.5;
      ctx.fillStyle = colors.band;
      ctx.fillRect(0, y + lane - dpr, w, dpr);
      ctx.globalAlpha = 1;
      if (!timeline || timeline.empty) return;

      let faultFrom = null;
      const spans = [];
      for (const round of timeline.rounds) {
        for (const e of round.ev) {
          if (e.k === 'FaultApplied' && faultFrom == null) faultFrom = e.t;
          else if (e.k === 'FaultCleared' && faultFrom != null) {
            spans.push([faultFrom, e.t]);
            faultFrom = null;
          }
        }
      }
      if (faultFrom != null) spans.push([faultFrom, timeline.end]);
      ctx.globalAlpha = 0.16;
      ctx.fillStyle = colors.alert;
      for (const [a, b] of spans) ctx.fillRect(X(a), y + 2 * dpr, Math.max(dpr, X(b) - X(a)), lane - 4 * dpr);
      ctx.globalAlpha = 1;

      const bins = new Float32Array(Math.max(1, Math.floor(w / (3 * dpr))));
      for (const round of timeline.rounds) {
        for (const e of round.ev) {
          if (e.k === 'TimerStart' || e.k === 'RoundStart' || e.k === 'RoundEnd') continue;
          bins[Math.min(bins.length - 1, Math.max(0, Math.floor(X(e.t) / w * bins.length)))]++;
        }
      }
      const peak = Math.max(...bins, 1);
      const bw = w / bins.length;
      ctx.fillStyle = color;
      ctx.globalAlpha = 0.55;
      bins.forEach((v, b) => {
        if (!v) return;
        const bh = Math.max(2 * dpr, Math.log1p(v) / Math.log1p(peak) * (lane - 7 * dpr));
        ctx.fillRect(b * bw, y + lane - 2 * dpr - bh, Math.max(1, bw - dpr), bh);
      });
      ctx.globalAlpha = 1;

      for (const round of timeline.rounds) {
        for (const e of round.ev) {
          if (e.k === 'Finalized') {
            ctx.fillStyle = colors.final;
            ctx.fillRect(Math.round(X(e.t)), y + 1 * dpr, 2 * dpr, 5 * dpr);
          } else if (isAlert(e) && e.k !== 'MsgDrop') {
            const x = X(e.t);
            ctx.fillStyle = colors.alert;
            ctx.beginPath();
            ctx.moveTo(x, y + 7 * dpr);
            ctx.lineTo(x - 4 * dpr, y);
            ctx.lineTo(x + 4 * dpr, y);
            ctx.closePath();
            ctx.fill();
          }
        }
      }
    });
    return canvas;
  }

  togglePlay() {
    if (!this.started) return;
    if (this.clock.paused) this.clock.play();
    else this.clock.pause();
  }

  toStart() {
    this.clock.pause();
    this.clock.seek(this.clock.start);
  }

  toEnd() {
    this.clock.pause();
    this.clock.seek(this.clock.end);
  }

  setRate(rate) {
    this.clock.time();
    this.clock.userRate = rate;
  }

  nudgeRate(dir) {
    let i = SPEEDS.findIndex(s => s >= this.clock.userRate - 1e-9);
    if (i < 0) i = SPEEDS.length - 1;
    this.setRate(SPEEDS[Math.min(SPEEDS.length - 1, Math.max(0, i + dir))]);
  }

  /** Steps to the nearest event in any run, so the runs can be compared moment by moment. */
  stepEvent(dir, major) {
    if (!this.started) return;
    const t = this.clock.time();
    const filter = major ? e => MAJOR.has(e.k) : e => e.k !== 'TimerStart';
    let best = null;
    for (const timeline of this.clock.timelines.values()) {
      const e = timeline.eventNear(t, dir, filter);
      if (e && (!best || (dir > 0 ? e.t < best.t : e.t > best.t))) best = e;
    }
    this.clock.pause();
    if (best) this.clock.seek(best.t);
  }

  togglePresent() {
    if (document.fullscreenElement === this.root) document.exitFullscreen?.().catch(() => {});
    else this.root.requestFullscreen?.().catch(() => {});
  }

  key(ev) {
    if (ev.defaultPrevented || ev.metaKey || ev.ctrlKey || ev.altKey) return;
    if (ev.target.closest?.('input, select, textarea, [contenteditable]')) return;
    const onButton = ev.target.closest?.('button, a');
    const k = ev.key;
    let handled = true;
    if (k === ' ' && !onButton) this.togglePlay();
    else if (k === 'ArrowRight') this.stepEvent(1, ev.shiftKey);
    else if (k === 'ArrowLeft') this.stepEvent(-1, ev.shiftKey);
    else if (k === ']') this.nudgeRate(1);
    else if (k === '[') this.nudgeRate(-1);
    else if (k === 'Home') this.toStart();
    else if (k === 'End') this.toEnd();
    else if (k === 'p' || k === 'P') this.togglePresent();
    else handled = false;
    if (handled) ev.preventDefault();
  }

  setTheme(theme) {
    this.root.dataset.theme = theme === 'dark' ? 'dark' : 'light';
    for (const { handle } of this.theatres) handle.setTheme(this.root.dataset.theme);
    this.colors = null;
    this.cacheKey = null;
  }

  snapshot() {
    const t = this.ready ? this.clock.time() : null;
    return {
      t,
      ready: this.ready,
      paused: this.clock.paused,
      userRate: this.clock.userRate,
      end: this.clock.end,
      theatres: this.theatres.map(({ run, handle }) => ({ protocol: run.protocol, ...handle.now() }))
    };
  }

  dispose() {
    cancelAnimationFrame(this.raf);
    this.visibility?.disconnect();
    this.resize.disconnect();
    this.root.removeEventListener('keydown', this.onKey);
    document.removeEventListener('fullscreenchange', this.onFullscreen);
    if (document.fullscreenElement === this.root) document.exitFullscreen?.().catch(() => {});
    for (const { handle } of this.theatres) handle.dispose();
    this.root.replaceChildren();
    this.root.classList.remove('cmp', 'presenting');
    delete this.root.__compare;
  }
}
