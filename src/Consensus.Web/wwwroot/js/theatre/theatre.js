import { LiveClock, rateAt, ReplayClock } from './clock.js';
import { matches, nodeName, Timeline, WorldState } from './model.js';
import { Stage } from './stage.js';
import { Ledger } from './ledger.js';
import { Captions } from './captions.js';
import { SPEEDS, Transport } from './transport.js';
import { fmtMs, fmtRate, html, pct, text } from './util.js';
import PbftInstrument from './instruments/pbft.js';
import PowInstrument from './instruments/pow.js';
import PosInstrument from './instruments/pos.js';
import DposInstrument from './instruments/dpos.js';
import PoetInstrument from './instruments/poet.js';

const INSTRUMENTS = { PBFT: PbftInstrument, PoW: PowInstrument, PoS: PosInstrument, DPoS: DposInstrument, PoET: PoetInstrument };
const MAX_ROUNDS = 240;
export const MAJOR = new Set([
  'LeaderElected', 'BlockFound', 'Prepared', 'Commit', 'Finalized', 'ViewChange', 'NewView', 'Fork', 'Reorg', 'Orphan',
  'QuorumReached', 'Checkpoint', 'Slash', 'Equivocation', 'Election', 'SlotMissed', 'TimerFire', 'Flagged',
  'PrivateRelease', 'FaultApplied', 'FaultCleared', 'PolicyChanged', 'SafetyViolation', 'RoundEnd'
]);

const SHORTCUTS = [
  ['Space', 'Play / pause'],
  ['← →', 'Previous / next event'],
  ['Shift + ← →', 'Previous / next key moment'],
  [', .', 'Previous / next round'],
  ['[ ]', 'Slower / faster'],
  ['Home End', 'First round / latest moment'],
  ['F', 'Focus the next node (Shift+F clears)'],
  ['W', 'Show or hide the explanation'],
  ['P', 'Presenter mode (full screen)'],
  ['Esc', 'Close help / leave full screen / exit presentation'],
  ['R', 'Reduced motion'],
  ['?', 'This help']
];

export function create(root, options = {}, dotnet = null) {
  const theatre = new Theatre(root, options, dotnet);
  const handle = {
    load: data => theatre.load(data),
    pushRound: round => theatre.pushRound(round),
    clock: state => theatre.syncClock(state),
    status: status => theatre.setStatus(status),
    setTheme: theme => theatre.setTheme(theme),
    setTitle: title => theatre.setTitle(title),
    focus: i => theatre.setFocus(i, false),
    seek: t => theatre.seek(t),
    play: () => theatre.play(),
    pause: () => theatre.pause(),
    setRate: rate => theatre.setRate(rate),
    find: (kind, nth = 0, where = null) => theatre.find(kind, nth, where),
    jump: spec => theatre.jump(spec),
    watch: (id, spec, after) => theatre.watch(id, spec, after),
    unwatch: id => theatre.watchers.delete(id),
    now: () => theatre.snapshot(),
    dispose: () => theatre.dispose()
  };
  root.__theatre = handle;
  return handle;
}

class Theatre {
  constructor(root, options, dotnet) {
    this.root = root;
    this.options = options;
    this.dotnet = dotnet;
    this.mode = options.mode === 'replay' ? 'replay' : 'live';
    this.canControl = !!options.canControl;
    this.reduced = options.reducedMotion ?? matchMedia('(prefers-reduced-motion: reduce)').matches;
    this.compact = !!options.compact;
    this.shared = this.mode === 'replay' ? options.clock ?? null : null;
    this.focus = null;
    this.status = null;
    this.reviewing = false;
    this.header = null;
    this.liveClock = new LiveClock();
    this.replayClock = null;
    this.watchers = new Map();
    root.classList.add('theatre');
    root.classList.toggle('compact', this.compact);
    if (this.compact) {
      root.setAttribute('role', 'group');
    } else {
      root.tabIndex = 0;
      root.setAttribute('role', 'application');
      root.setAttribute('aria-roledescription', 'consensus theatre');
    }
    root.classList.toggle('presenter', !!options.presenter);
    root.classList.toggle('reduced', this.reduced);
    if (!this.compact) this.buildPresenterActions();
    this.setTheme(options.theme ?? 'light');
    this.placeholder = html('div', 'th-empty', root,
      options.emptyText ?? (this.mode === 'replay' ? 'Loading the recorded run…' : 'Waiting for the first round…'));
    this.onKey = ev => this.key(ev);
    if (!this.compact) root.addEventListener('keydown', this.onKey);
    this.onFullscreen = () => {
      if (!document.fullscreenElement && !this.options.presenter) root.classList.remove('presenter');
      this.updateFullscreenButton();
    };
    document.addEventListener('fullscreenchange', this.onFullscreen);
    this.pending = [];
    this.fetchAbort = new AbortController();
    this.onVisible = () => {
      if (document.visibilityState === 'visible' && this.live) this.refreshLive();
    };
    document.addEventListener('visibilitychange', this.onVisible);
    this.frame = this.frame.bind(this);
    this.raf = requestAnimationFrame(this.frame);
    if (options.data) this.load(options.data);
    else this.fetchInitial();
    if (options.presenter) root.focus({ preventScroll: true });
  }

  buildPresenterActions() {
    this.presenterActions = html('nav', 'th-presenter-actions', this.root);
    this.presenterActions.setAttribute('aria-label', 'Presentation controls');
    if (this.options.exitUrl) {
      this.exitControl = html('a', 'th-presenter-action', this.presenterActions, '← Back to simulation');
      this.exitControl.href = this.options.exitUrl;
      this.exitControl.addEventListener('click', () => {
        if (document.fullscreenElement === this.root) document.exitFullscreen?.().catch(() => {});
      });
    } else {
      this.exitControl = html('button', 'th-presenter-action', this.presenterActions, 'Exit presentation');
      this.exitControl.type = 'button';
      this.exitControl.addEventListener('click', () => this.exitPresenter());
    }
    html('span', 'th-presenter-hint', this.presenterActions, 'Presentation · Esc to exit');
    this.fullscreenButton = html('button', 'th-presenter-action', this.presenterActions);
    this.fullscreenButton.type = 'button';
    this.fullscreenButton.addEventListener('click', () => this.toggleFullscreen());
    this.updateFullscreenButton();
  }

  updateFullscreenButton() {
    if (!this.fullscreenButton) return;
    const full = document.fullscreenElement === this.root;
    text(this.fullscreenButton, full ? 'Leave full screen' : 'Full screen');
    this.fullscreenButton.setAttribute('aria-pressed', String(full));
  }

  toggleFullscreen() {
    if (document.fullscreenElement === this.root) document.exitFullscreen?.().catch(() => {});
    else this.root.requestFullscreen?.().catch(() => {});
  }

  exitPresenter() {
    if (this.options.exitUrl) {
      this.exitControl.click();
      return;
    }
    this.root.classList.remove('presenter');
    if (document.fullscreenElement === this.root) document.exitFullscreen?.().catch(() => {});
    this.root.focus({ preventScroll: true });
  }

  async fetchInitial() {
    try {
      if (this.mode === 'live' && this.options.snapshotUrl) {
        const res = await fetch(this.options.snapshotUrl, { credentials: 'same-origin', signal: this.fetchAbort.signal });
        if (res.ok) {
          this.load(await res.json());
          return;
        }
        if (res.status !== 404) throw new Error(`HTTP ${res.status}`);
        this.mode = 'replay';
        this.placeholder.textContent = 'Loading the recorded run…';
      }
      if (this.options.traceUrl) await this.fetchTrace();
    } catch (err) {
      if (this.disposed) return;
      this.placeholder.textContent = `Could not load this run (${err.message}).`;
    }
  }

  async fetchTrace() {
    const page = 200;
    let from = 1;
    let first = true;
    while (!this.disposed) {
      const url = new URL(this.options.traceUrl, document.baseURI);
      url.searchParams.set('from', from);
      url.searchParams.set('count', page);
      const res = await fetch(url, { credentials: 'same-origin', signal: this.fetchAbort.signal });
      if (res.status === 404) {
        this.placeholder.textContent = 'This run has no recorded trace to replay. Runs recorded before the theatre existed cannot be animated.';
        return;
      }
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const data = await res.json();
      if (first) {
        this.load({ header: data.header, rounds: data.rounds });
        first = false;
      } else {
        for (const round of data.rounds) this.timeline.add(round);
      }
      if (data.rounds.length < page) return;
      from = data.rounds[data.rounds.length - 1].r + 1;
    }
  }

  load(data) {
    if (this.disposed) return;
    if (typeof data === 'string') data = JSON.parse(data);
    if (!data?.header) return;
    if (!this.header || this.header.simulationKey !== keyOf(data.header)) this.build(data.header);
    for (const round of data.rounds ?? []) this.timeline.add(round);
    for (const round of this.pending.splice(0)) this.timeline.add(round);
    if (this.live) this.timeline.trim(MAX_ROUNDS);
    if (data.clock) this.liveClock.sync(data.clock);
    if (data.status) this.setStatus(data.status);
    if (this.shared) {
      this.replayClock = this.shared;
    } else if (this.mode === 'replay') {
      this.replayClock = new ReplayClock(this.timeline);
      if (this.options.autoplay === 'visible') this.playWhenVisible();
      else if (this.options.autoplay !== false) this.replayClock.play();
    }
  }

  /** Starts a replay the first time most of the theatre scrolls into view, unless the viewer already moved it. */
  playWhenVisible() {
    this.visibility?.disconnect();
    this.visibility = new IntersectionObserver(entries => {
      if (!entries.some(e => e.isIntersecting)) return;
      this.visibility.disconnect();
      this.visibility = null;
      const clock = this.replayClock;
      if (clock?.paused && clock.t <= this.timeline.start + 1e-6) clock.play();
    }, { threshold: 0.6 });
    this.visibility.observe(this.root);
  }

  pushRound(round) {
    if (typeof round === 'string') round = JSON.parse(round);
    if (!this.timeline) {
      this.pending.push(round);
      return;
    }
    this.timeline.add(round);
    if (this.live) this.timeline.trim(MAX_ROUNDS);
  }

  syncClock(state) {
    if (typeof state === 'string') state = JSON.parse(state);
    this.liveClock.sync(state);
    if (this.live && this.timeline && state.round > 0 && !this.timeline.get(state.round)) this.refreshLive();
  }

  async refreshLive() {
    if (this.refreshing || this.disposed || !this.options.snapshotUrl) return;
    this.refreshing = true;
    try {
      const res = await fetch(this.options.snapshotUrl, { credentials: 'same-origin', signal: this.fetchAbort.signal });
      if (res.ok && !this.disposed) this.load(await res.json());
    } catch {
      // The next clock or visibility change retries after a transient disconnect.
    } finally {
      this.refreshing = false;
    }
  }

  setStatus(status) {
    if (this.finished && !['Completed', 'Stopped', 'Failed'].includes(status)) return;
    this.status = status;
    if (this.live && this.finished && !this.reviewing && this.timeline && !this.timeline.empty) {
      this.enterReview();
      this.replayClock.seek(this.timeline.end);
      this.replayClock.pause();
    }
  }

  setTheme(theme) {
    this.theme = theme === 'dark' ? 'dark' : 'light';
    this.root.dataset.theme = this.theme;
    this.colors = null;
  }

  setTitle(title) {
    this.options.title = title || null;
    if (this.header) this.applyTitle();
  }

  applyTitle() {
    const title = this.options.title ?? `${this.header.protocol} simulation`;
    if (this.titleEl) text(this.titleEl, title);
    this.root.setAttribute('aria-label', this.compact
      ? `${this.header.protocol}: ${title}, ${this.header.nodes.length} nodes`
      : `${title}: ${this.header.protocol}, ${this.header.nodes.length} nodes, ${this.mode}. Press question mark for keyboard shortcuts.`);
  }

  build(header) {
    header.simulationKey = keyOf(header);
    for (const child of [...this.root.children]) {
      if (child !== this.placeholder && child !== this.presenterActions) child.remove();
    }
    this.stage?.dispose();
    this.ledger?.dispose();
    this.transport?.dispose();
    this.header = header;
    this.root.dataset.proto = header.protocol;
    this.colors = null;
    this.timeline = new Timeline(header, { live: this.mode === 'live' });
    this.shared?.attach(this, this.timeline);
    this.world = new WorldState(header);

    const head = html('div', 'th-head', this.root);
    html('span', 'th-proto', head, header.protocol);
    this.titleEl = html('span', 'th-title', head);
    this.applyTitle();
    if (!this.compact) html('span', 'th-meta', head, `seed ${header.seed} · ${header.nodes.length} nodes · ${header.topology} · ${header.latencyMs} ms links`);
    html('span', 'grow', head);
    this.roundEl = html('span', 'th-round', head);

    this.stage = new Stage(this.root, header, { onFocus: i => this.setFocus(this.focus === i ? null : i, true), compact: this.compact });
    if (this.compact) {
      this.ledger = new Ledger(this.root, header);
      this.captions = new Captions(this.root, header, null);
      this.root.appendChild(this.placeholder);
      return;
    }

    this.badge = html('span', 'th-badge', head);
    this.rateEl = html('span', 'th-rate mono', head);
    const help = html('button', 'tp-btn', head, '?');
    help.type = 'button';
    help.title = 'Keyboard shortcuts (?)';
    help.addEventListener('click', () => this.toggleHelp());

    const side = html('div', 'th-side', this.root);
    const instrument = html('div', 'th-section', side);
    const Instrument = INSTRUMENTS[header.protocol];
    this.instrument = Instrument ? new Instrument(instrument, header) : null;
    const inspector = html('div', 'th-section', side);
    const inspectorHead = html('h3', null, inspector, 'Node');
    this.inspectorName = html('span', 'aside', inspectorHead);
    this.inspector = html('dl', 'th-kv', inspector);
    const log = html('div', 'th-section', side);
    html('h3', null, log, 'What just happened');
    const logList = html('ol', 'th-log', log);

    this.ledger = new Ledger(this.root, header);
    this.captions = new Captions(this.root, header, logList);
    this.transport = new Transport(this.root, {
      togglePlay: () => this.togglePlay(),
      stepEvent: dir => this.stepEvent(dir, false),
      toStart: () => this.toStart(),
      toEnd: () => this.toEnd(),
      setRate: rate => this.setRate(rate),
      setAutoPace: on => this.setAutoPace(on),
      setBatch: on => this.command('batch', on ? 1 : 0),
      seekFraction: f => this.seek(this.timeline.start + f * (this.timeline.end - this.timeline.start))
    });

    this.help = html('div', 'th-help', this.root);
    this.help.hidden = true;
    html('h4', null, this.help, 'Keyboard shortcuts');
    const dl = html('dl', null, this.help);
    for (const [k, v] of SHORTCUTS) {
      html('dt', null, dl, k);
      html('dd', null, dl, v);
    }
    this.root.appendChild(this.placeholder);
  }

  get live() { return this.mode === 'live'; }
  get finished() { return ['Completed', 'Stopped', 'Failed'].includes(this.status); }

  get clock() {
    if (this.mode === 'replay' || this.reviewing) return this.replayClock;
    return this.liveClock;
  }

  now() {
    const clock = this.clock;
    if (!clock) return 0;
    return clock === this.liveClock ? clock.time(this.timeline) : clock.time();
  }

  frame() {
    this.raf = requestAnimationFrame(this.frame);
    if (!this.timeline || this.timeline.empty) {
      this.placeholder.hidden = false;
      return;
    }
    this.placeholder.hidden = true;
    this.colors ??= this.readColors();
    const clock = this.clock;
    const t = this.now();
    if (this.watchers.size) this.checkWatchers(t);
    const world = this.world.at(this.timeline, t);
    if (!world) return;
    const userRate = clock.userRate ?? 1;
    const autoPace = clock.autoPace ?? true;
    const timeline = this.timeline;
    const shared = this.shared;
    const index = timeline.indexAt(t);
    const previous = index > 0 ? timeline.rounds[index - 1] : null;
    const view = {
      focus: this.focus,
      reduced: this.reduced,
      paused: clock.paused,
      previous,
      wallSince: shared ? (a, b) => shared.wallBetween(a, b) : (a, b) => timeline.wallBetween(a, b, userRate, autoPace),
      pace: shared ? round => shared.paceFor(round) : round => timeline.paceOf(round, autoPace),
      recentRounds: round => (previous ? [previous, round] : [round])
    };
    this.stage.render(world, t, view);
    this.ledger.render(world, this.reduced);
    this.captions.render(world, t, view);
    this.instrument?.render(world, t, view);
    this.renderInspector(world, t);
    this.renderHeader(world, t, clock, view);
    this.transport?.render({
      t, timeline, world, paused: clock.paused, userRate, autoPace, batch: this.liveClock.batch,
      live: this.live, reviewing: this.reviewing, canControl: this.canControl, colors: this.colors
    });
  }

  renderHeader(world, t, clock, view) {
    const r = world.round.r;
    let line = `Round ${r}`;
    switch (this.header.protocol) {
      case 'PBFT': line += ` · view ${world.view} · primary ${nodeName(this.header, world.primary)}`; break;
      case 'PoS': line = `Slot ${world.slot ?? r} · epoch ${world.epoch ?? 0}`; break;
      case 'DPoS': line += world.schedule?.length ? ` · turn ${world.turn + 1}/${world.schedule.length}` : ''; break;
      default: line += ` · height #${world.tip()?.h ?? 0}`;
    }
    text(this.roundEl, line);
    if (!this.badge) return;

    let state;
    let label;
    if (this.mode === 'replay') [state, label] = clock.paused ? ['paused', 'REPLAY · PAUSED'] : ['replay', 'REPLAY'];
    else if (this.reviewing) [state, label] = ['replay', this.finished ? `${this.status.toUpperCase()} · REVIEW` : 'REVIEWING'];
    else if (this.finished) [state, label] = ['done', this.status.toUpperCase()];
    else if (clock.paused) [state, label] = ['paused', 'PAUSED'];
    else if (clock.batch) [state, label] = ['live', 'LIVE · FAST'];
    else [state, label] = ['live', 'LIVE'];
    if (this.badge.dataset.state !== state) this.badge.dataset.state = state;
    text(this.badge, label);

    const rate = clock.paused ? 0 : rateAt(view.pace(world.round), t) * (clock.userRate ?? 1);
    text(this.rateEl, clock.batch && !this.reviewing ? 'no animation' : fmtRate(rate));
  }

  renderInspector(world, t) {
    if (!this.inspector) return;
    const i = this.focus;
    if (i == null) {
      text(this.inspectorName, '');
      if (this.inspector._key !== 'none') {
        this.inspector._key = 'none';
        this.inspector.replaceChildren(html('dd', 'in-note', null, 'Click a node to follow it. Its messages stay visible and the instruments show its view.'));
        this.inspector.firstChild.style.gridColumn = '1 / -1';
        this.inspector.firstChild.style.textAlign = 'left';
        this.inspector.firstChild.style.fontWeight = '400';
      }
      return;
    }
    const h = this.header;
    const node = h.nodes[i];
    const rows = [];
    const status = world.down.has(i) ? 'offline (crashed)'
      : world.byz.has(i) ? `Byzantine: ${this.stage.behaviour(i, world)}`
      : world.flagged.has(i) ? 'quarantined'
      : world.slashed.has(i) ? 'slashed'
      : 'honest, online';
    rows.push(['Status', status]);
    rows.push(['Role', this.stage.roleText(world, i, t, world.nodes[i].phase)]);
    const total = world.stake.reduce((a, b) => a + b, 0) || 1;
    switch (h.protocol) {
      case 'PoW': rows.push(['Hash power', `${node.power} ${h.proto?.hashUnit ?? ''} (${pct((world.p.share ?? h.proto?.share ?? [])[i] ?? 0)})`]); break;
      case 'PoS': rows.push(['Stake', `${world.stake[i].toFixed(1)} (${pct(world.stake[i] / total)})`]); break;
      case 'DPoS':
        rows.push(['Stake', `${world.stake[i].toFixed(0)}`]);
        if (world.tally) rows.push(['Votes received', `${Math.round(world.tally[i])}`]);
        if (world.reliability) rows.push(['Reliability', pct(world.reliability[i] ?? 1)]);
        break;
      case 'PoET': {
        const timer = world.nodes[i].timer;
        rows.push(['Timer', timer && t < timer.end ? `${fmtMs(timer.end - t)} left` : 'not running']);
        break;
      }
      case 'PBFT': rows.push(['View', String(world.nodes[i].view ?? world.view)]); break;
    }
    const head = world.heads[i] ? world.chain.get(world.heads[i]) : null;
    if (h.protocol !== 'PBFT' && head) rows.push(['Chain head', `#${head.h} · ${head.id}`]);
    let sent = 0;
    let received = 0;
    for (const e of world.round.sends) {
      if (e.t > t) break;
      if (e.n === i) sent++;
      if (e.to === i && e.a <= t && e.d?.drop == null) received++;
    }
    rows.push(['Messages this round', `${sent} sent · ${received} received`]);
    text(this.inspectorName, nodeName(h, i));
    const key = rows.flat().join('|');
    if (this.inspector._key === key) return;
    this.inspector._key = key;
    this.inspector.replaceChildren(...rows.flatMap(([a, b]) => [html('dt', null, null, a), html('dd', null, null, b)]));
  }

  readColors() {
    const cs = getComputedStyle(this.root);
    const v = name => cs.getPropertyValue(name).trim();
    return {
      key: `${this.theme}:${this.header.protocol}`,
      ink: v('--stage-ink'),
      alert: v('--alert'),
      proto: v('--proto'),
      muted: v('--muted'),
      band1: alpha(v('--stage-wire'), 0.22),
      band2: alpha(v('--stage-wire'), 0.38),
      density: alpha(v('--proto'), 0.55),
      font: v('--font') || 'sans-serif'
    };
  }

  command(name, value = 0) {
    if (!this.canControl) return;
    this.dotnet?.invokeMethodAsync('OnTheatreCommand', name, value).catch(() => {});
  }

  enterReview() {
    if (!this.live || this.reviewing) return;
    const t = this.liveClock.time(this.timeline);
    this.replayClock = new ReplayClock(this.timeline);
    this.replayClock.userRate = this.liveClock.userRate;
    this.replayClock.autoPace = this.liveClock.autoPace;
    this.replayClock.seek(t);
    this.reviewing = true;
  }

  exitReview() {
    this.reviewing = false;
  }

  togglePlay() {
    if (this.live && !this.reviewing) {
      this.command(this.liveClock.paused ? 'resume' : 'pause');
      return;
    }
    const clock = this.replayClock;
    if (clock.paused) clock.play();
    else clock.pause();
  }

  seek(t) {
    if (!this.timeline || this.timeline.empty) return;
    if (this.live) this.enterReview();
    this.replayClock.seek(t);
  }

  play() {
    if (this.live && !this.reviewing) {
      if (this.liveClock.paused) this.command('resume');
    } else {
      this.replayClock?.play();
    }
  }

  pause() {
    if (this.live && !this.reviewing) {
      if (!this.liveClock.paused) this.command('pause');
    } else {
      this.replayClock?.pause();
    }
  }

  find(kind, nth, where) {
    let seen = 0;
    for (const round of this.timeline?.rounds ?? []) {
      for (const e of round.ev) {
        if ((kind == null || e.k === kind) && (!where || where(e, round)) && seen++ === nth) return { r: round.r, t: e.t, n: e.n, d: e.d };
      }
    }
    return null;
  }

  /** Pauses on the spec.nth event matching a declarative spec (see matches), offset by spec.delta. */
  jump(spec) {
    const found = this.find(spec.kind, spec.nth ?? 0, (e, round) => matches(e, round, spec));
    if (!found) return null;
    this.pause();
    this.seek(found.t + (spec.delta ?? 0));
    return found;
  }

  get lastRound() {
    const rounds = this.timeline?.rounds;
    return rounds?.length ? rounds[rounds.length - 1].r : 0;
  }

  /**
   * Reports the first matching event the playhead passes after a moment, once, via
   * OnTheatreMoment. The moment is {t, r} (default: now); an event exactly at t counts only if
   * its round is later than r, which is how an action applied at the next round start is seen
   * while paused on a round boundary. Passing the previous hit keeps events that played in the
   * gap before a pause took effect.
   */
  watch(id, spec, after) {
    const ready = this.timeline && !this.timeline.empty;
    this.watchers.set(id, {
      spec,
      since: after ? after.t : ready ? this.now() : -Infinity,
      known: after ? after.r : ready ? this.lastRound : 0,
    });
  }

  checkWatchers(t) {
    for (const [id, w] of this.watchers) {
      const hit = this.scan(w.spec, w.since, w.known, t);
      if (t > w.since) {
        w.since = t;
        w.known = this.lastRound;
      }
      if (!hit) continue;
      this.watchers.delete(id);
      this.dotnet?.invokeMethodAsync('OnTheatreMoment', id, hit).catch(() => {});
    }
  }

  scan(spec, from, known, to) {
    if (to < from || (to === from && this.lastRound <= known)) return null;
    const rounds = this.timeline.rounds;
    for (let i = Math.max(0, this.timeline.indexAt(from) - 1); i < rounds.length; i++) {
      const round = rounds[i];
      if (round.t0 > to) break;
      for (const e of round.ev) {
        if (e.t < from || (e.t === from && round.r <= known)) continue;
        if (e.t > to) break;
        if (matches(e, round, spec)) {
          return { r: round.r, t: e.t, n: e.n ?? null, k: e.k, d: e.d ?? null, ok: round.out?.ok ?? null, why: round.out?.why ?? null };
        }
      }
    }
    return null;
  }

  stepEvent(dir, major) {
    if (this.live && !this.reviewing && dir > 0) {
      this.command('step');
      return;
    }
    if (this.live) this.enterReview();
    const t = this.replayClock.time();
    const e = this.timeline.eventNear(t, dir, major ? ev => MAJOR.has(ev.k) : ev => ev.k !== 'TimerStart');
    this.replayClock.pause();
    if (e) this.replayClock.seek(e.t);
  }

  stepRound(dir) {
    if (this.live && !this.reviewing && dir > 0) {
      this.command('step');
      return;
    }
    if (this.live) this.enterReview();
    const t = this.replayClock.time();
    const i = this.timeline.indexAt(t);
    const round = this.timeline.rounds[i];
    const target = dir < 0
      ? (t - round.t0 > 1 ? round : this.timeline.rounds[Math.max(0, i - 1)])
      : this.timeline.rounds[Math.min(this.timeline.rounds.length - 1, i + 1)];
    this.replayClock.pause();
    this.replayClock.seek(dir > 0 && target === round ? round.t1 : target.t0);
  }

  toStart() {
    this.seek(this.timeline.start);
    this.replayClock.pause();
  }

  toEnd() {
    if (this.live && !this.finished) {
      this.exitReview();
      return;
    }
    this.replayClock.seek(this.timeline.end);
    this.replayClock.pause();
  }

  setRate(rate) {
    if (this.live && !this.reviewing) this.command('rate', rate);
    else this.replayClock.userRate = rate;
  }

  nudgeRate(dir) {
    const current = this.clock.userRate ?? 1;
    let i = SPEEDS.findIndex(s => s >= current - 1e-9);
    if (i < 0) i = SPEEDS.length - 1;
    const next = SPEEDS[Math.min(SPEEDS.length - 1, Math.max(0, i + dir))];
    this.setRate(next);
  }

  setAutoPace(on) {
    if (this.live && !this.reviewing) this.command('autoPace', on ? 1 : 0);
    else this.replayClock.autoPace = on;
  }

  setFocus(i, notify) {
    this.focus = i == null || i < 0 || i >= (this.header?.nodes.length ?? 0) ? null : i;
    if (notify) this.dotnet?.invokeMethodAsync('OnTheatreFocus', this.focus ?? -1).catch(() => {});
  }

  toggleHelp() {
    if (this.help) this.help.hidden = !this.help.hidden;
  }

  togglePresenter() {
    if (this.options.presenter) {
      this.toggleFullscreen();
      return;
    }
    const on = !this.root.classList.contains('presenter');
    this.root.classList.toggle('presenter', on);
    if (on && !document.fullscreenElement) this.root.requestFullscreen?.().catch(() => {});
    else if (!on && document.fullscreenElement) document.exitFullscreen?.().catch(() => {});
  }

  key(ev) {
    const k = ev.key;
    if (k === 'Escape') {
      if (this.help && !this.help.hidden) this.toggleHelp();
      else if (document.fullscreenElement === this.root) document.exitFullscreen?.().catch(() => {});
      else if (this.root.classList.contains('presenter')) this.exitPresenter();
      else return;
      ev.preventDefault();
      return;
    }
    if (ev.target.closest?.('input, select, textarea, [contenteditable]') || ev.metaKey || ev.ctrlKey || ev.altKey) return;
    if (k === 'p' || k === 'P') {
      this.togglePresenter();
      ev.preventDefault();
      return;
    }
    if (!this.timeline || this.timeline.empty) return;
    if (k === ' ' && ev.target.closest?.('button, a')) return;
    let handled = true;
    if (k === ' ') this.togglePlay();
    else if (k === 'ArrowRight') this.stepEvent(1, ev.shiftKey);
    else if (k === 'ArrowLeft') this.stepEvent(-1, ev.shiftKey);
    else if (k === '.') this.stepRound(1);
    else if (k === ',') this.stepRound(-1);
    else if (k === ']') this.nudgeRate(1);
    else if (k === '[') this.nudgeRate(-1);
    else if (k === 'Home') this.toStart();
    else if (k === 'End') this.toEnd();
    else if (k === 'f' || k === 'F') {
      const n = this.header.nodes.length;
      this.setFocus(ev.shiftKey ? null : this.focus == null ? 0 : (this.focus + 1) % n, true);
    } else if (k === 'w' || k === 'W') this.captions.setWhy(!this.captions.showWhy);
    else if (k === 'r' || k === 'R') {
      this.reduced = !this.reduced;
      this.root.classList.toggle('reduced', this.reduced);
    } else if (k === '?') this.toggleHelp();
    else handled = false;
    if (handled) ev.preventDefault();
  }

  snapshot() {
    const t = this.timeline && !this.timeline.empty ? this.now() : null;
    return {
      t,
      round: t != null ? this.timeline.roundAt(t)?.r : null,
      rounds: this.timeline?.rounds.length ?? 0,
      paused: this.clock?.paused ?? true,
      reviewing: this.reviewing,
      focus: this.focus,
      packets: this.stage?.pool.filter(p => p.g.getAttribute('visibility') === 'visible').length ?? 0,
      caption: this.captions?.text.textContent ?? ''
    };
  }

  dispose() {
    this.disposed = true;
    this.fetchAbort.abort();
    document.removeEventListener('visibilitychange', this.onVisible);
    this.shared?.detach(this);
    cancelAnimationFrame(this.raf);
    this.visibility?.disconnect();
    this.root.removeEventListener('keydown', this.onKey);
    document.removeEventListener('fullscreenchange', this.onFullscreen);
    this.stage?.dispose();
    this.ledger?.dispose();
    this.transport?.dispose();
    this.root.replaceChildren();
    delete this.root.__theatre;
  }
}

function keyOf(header) {
  return `${header.protocol}:${header.seed}:${header.nodes.length}:${header.topology}`;
}

function alpha(color, a) {
  const m = /^#([0-9a-f]{6})$/i.exec(color);
  if (!m) return color;
  const n = parseInt(m[1], 16);
  return `rgba(${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}, ${a})`;
}
