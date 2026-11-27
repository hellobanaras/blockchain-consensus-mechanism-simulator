// Playback pacing, ported from Consensus.Core/Simulation/Engine/Pacer.cs so the
// browser and the server agree on how a round's virtual time maps to wall time.
// A pace is a list of [fromT, toT, virtual ms per wall ms] segments.

const FLIGHT_WALL_MS = 700;
const EVENT_HOLD_WALL_MS = 260;
const MIN_IDLE_WALL_MS = 160;
const MAX_IDLE_WALL_MS = 900;
const MAX_ROUND_WALL_MS = 14000;
const MIN_ROUND_WALL_MS = 900;

const round1 = x => Math.round(x * 10) / 10;

export function computePace(round, typicalLatencyMs, autoPace) {
  const t0 = round.t0;
  const t1 = Math.max(round.t1, t0 + 1);
  if (!autoPace) return [[t0, t1, 1]];

  const focusRate = Math.max(typicalLatencyMs, 1) / FLIGHT_WALL_MS;
  const hold = EVENT_HOLD_WALL_MS * focusRate;
  const spans = [];
  for (const e of round.ev) {
    if (e.k === 'RoundStart' || e.k === 'RoundEnd' || e.k === 'TimerStart') continue;
    if (e.k === 'MsgSend' && e.a != null) spans.push([e.t, Math.max(e.a, e.t + hold)]);
    else spans.push([e.t - hold / 2, e.t + hold]);
  }
  const clipped = spans
    .map(([a, b]) => [Math.max(t0, a), Math.min(t1, b)])
    .filter(([a, b]) => b > a)
    .sort((x, y) => x[0] - y[0]);

  const merged = [];
  for (const [a, b] of clipped) {
    const last = merged[merged.length - 1];
    if (last && a <= last[1]) last[1] = Math.max(last[1], b);
    else merged.push([a, b]);
  }

  const segments = [];
  let cursor = t0;
  for (const [a, b] of merged) {
    if (a > cursor) segments.push(idle(cursor, a, focusRate));
    segments.push([Math.max(cursor, a), b, focusRate]);
    cursor = b;
  }
  if (cursor < t1) segments.push(idle(cursor, t1, focusRate));

  const wall = segments.reduce((sum, s) => sum + (s[1] - s[0]) / s[2], 0);
  const scale = wall > MAX_ROUND_WALL_MS ? wall / MAX_ROUND_WALL_MS : wall < MIN_ROUND_WALL_MS ? wall / MIN_ROUND_WALL_MS : 1;
  return segments
    .map(s => [round1(s[0]), round1(s[1]), Math.round(s[2] * scale * 1e6) / 1e6])
    .filter(s => s[1] > s[0]);
}

function idle(a, b, focusRate) {
  const gap = b - a;
  const wall = Math.min(Math.max(gap / (focusRate * 25), MIN_IDLE_WALL_MS), MAX_IDLE_WALL_MS);
  return [a, b, Math.max(gap / wall, focusRate)];
}

export function wallMs(pace, from, to, userRate) {
  if (to <= from) return 0;
  userRate = Math.max(userRate, 0.01);
  if (!pace || pace.length === 0) return (to - from) / userRate;
  let total = 0;
  for (const s of pace) {
    const a = Math.max(s[0], from);
    const b = Math.min(s[1], to);
    if (b > a) total += (b - a) / (s[2] * userRate);
  }
  return total;
}

export function advance(pace, from, wall, userRate) {
  userRate = Math.max(userRate, 0.01);
  if (!pace || pace.length === 0) return from + wall * userRate;
  let t = from;
  let remaining = wall;
  for (const s of pace) {
    if (s[1] <= t) continue;
    const a = Math.max(s[0], t);
    const rate = s[2] * userRate;
    const segmentWall = (s[1] - a) / rate;
    if (remaining <= segmentWall) return a + remaining * rate;
    remaining -= segmentWall;
    t = s[1];
  }
  return t;
}

export function rateAt(pace, t) {
  if (!pace || pace.length === 0) return 1;
  for (const s of pace) if (t >= s[0] && t < s[1]) return s[2];
  return pace[pace.length - 1][2];
}

/** Follows the server's clock: extrapolates between heartbeats along the round's pace. */
export class LiveClock {
  constructor() {
    this.state = null;
    this.syncedAt = 0;
  }

  sync(state) {
    if (this.state && (state.round < this.state.round || (state.round === this.state.round && state.t < this.state.t))) return;
    this.state = state;
    this.syncedAt = performance.now();
  }

  get paused() { return !this.state || this.state.paused; }
  get userRate() { return this.state?.userRate ?? 1; }
  get autoPace() { return this.state?.autoPace ?? true; }
  get batch() { return !!this.state?.batch; }

  time(timeline) {
    const s = this.state;
    if (!s) return timeline.end;
    const round = timeline.get(s.round);
    if (!round) return Math.min(s.t, timeline.end);
    if (s.batch) return round.t1;
    if (s.paused) return s.t;
    const t = advance(round.pace, s.t, performance.now() - this.syncedAt, s.userRate);
    return Math.min(t, round.t1);
  }
}

/**
 * One clock for several timelines, as on the Compare page. Virtual time advances at the slowest
 * pace any timeline needs at that instant, so a busy moment in one run slows them all, and every
 * theatre reads the same t within a frame.
 */
export class SharedClock {
  constructor() {
    this.timelines = new Map();
    this.epoch = 0;
    this.t = 0;
    this.playing = false;
    this.userRate = 1;
    this.autoPace = true;
    this.last = null;
    this.mergedKey = null;
    this.merged = [];
    this.rounds = new WeakMap();
  }

  get paused() { return !this.playing; }
  get batch() { return false; }

  get start() {
    let start = Infinity;
    for (const timeline of this.timelines.values()) if (!timeline.empty) start = Math.min(start, timeline.start);
    return Number.isFinite(start) ? start : 0;
  }

  get end() {
    let end = 0;
    for (const timeline of this.timelines.values()) if (!timeline.empty) end = Math.max(end, timeline.end);
    return end;
  }

  attach(owner, timeline) {
    this.timelines.set(owner, timeline);
    this.epoch++;
  }

  detach(owner) {
    if (this.timelines.delete(owner)) this.epoch++;
  }

  play() {
    if (this.t >= this.end - 1e-6) this.t = this.start;
    this.playing = true;
    this.last = null;
  }

  pause() {
    this.time();
    this.playing = false;
  }

  seek(t) {
    this.t = Math.min(Math.max(t, this.start), this.end);
    this.last = null;
  }

  /** Frame-coherent: every caller in one animation frame gets the same instant. */
  time() {
    const now = document.timeline?.currentTime ?? performance.now();
    if (this.playing && this.last != null && now > this.last) {
      // A hidden tab stops animation frames; resume where the viewer left rather than skip ahead.
      this.t = this.advance(this.t, Math.min(now - this.last, 250));
      if (this.t >= this.end - 1e-6) {
        this.t = this.end;
        this.playing = false;
      }
    }
    this.last = now;
    return this.t;
  }

  advance(t, wall) {
    const pace = this.pace();
    const userRate = Math.max(this.userRate, 0.01);
    for (let i = segmentAt(pace, t); i < pace.length && wall > 0; i++) {
      const [a, b, rate] = pace[i];
      const from = Math.max(a, t);
      const need = (b - from) / (rate * userRate);
      if (wall < need) return from + wall * rate * userRate;
      wall -= need;
      t = b;
    }
    return Math.min(t, this.end);
  }

  wallBetween(from, to) {
    if (to <= from) return 0;
    const pace = this.pace();
    const userRate = Math.max(this.userRate, 0.01);
    let total = 0;
    for (let i = segmentAt(pace, from); i < pace.length && pace[i][0] < to; i++) {
      const [a, b, rate] = pace[i];
      total += (Math.min(b, to) - Math.max(a, from)) / (rate * userRate);
    }
    return total;
  }

  rateAt(t) { return rateAt(this.pace(), t); }

  /** The shared pace clipped to one round, so captions schedule against the time the viewer sees. */
  paceFor(round) {
    const pace = this.pace();
    const cached = this.rounds.get(round);
    if (cached?.merged === pace) return cached.pace;
    const clipped = [];
    for (let i = segmentAt(pace, round.t0); i < pace.length && pace[i][0] < round.t1; i++) {
      const [a, b, rate] = pace[i];
      clipped.push([Math.max(a, round.t0), Math.min(b, round.t1), rate]);
    }
    if (!clipped.length) clipped.push([round.t0, Math.max(round.t1, round.t0 + 1), 1]);
    this.rounds.set(round, { merged: pace, pace: clipped });
    return clipped;
  }

  /** Every timeline's pace merged into [from, to, rate] segments at the slowest rate among them. */
  pace() {
    const timelines = [...this.timelines.values()].filter(timeline => !timeline.empty);
    const key = `${this.autoPace}:${this.epoch}:${timelines.map(timeline => timeline.version).join(',')}`;
    if (key === this.mergedKey) return this.merged;
    const lists = timelines.map(timeline => timeline.rounds.flatMap(round => timeline.paceOf(round, this.autoPace)));
    const cuts = [...new Set(lists.flatMap(list => list.flatMap(s => [s[0], s[1]])))].sort((a, b) => a - b);
    const at = lists.map(() => 0);
    const merged = [];
    for (let k = 0; k + 1 < cuts.length; k++) {
      const a = cuts[k];
      const b = cuts[k + 1];
      const mid = (a + b) / 2;
      let rate = Infinity;
      lists.forEach((list, j) => {
        while (at[j] < list.length && list[at[j]][1] <= mid) at[j]++;
        const s = list[at[j]];
        if (s && s[0] <= mid) rate = Math.min(rate, s[2]);
      });
      if (!Number.isFinite(rate)) rate = 1;
      const last = merged[merged.length - 1];
      if (last && last[2] === rate && last[1] === a) last[1] = b;
      else merged.push([a, b, rate]);
    }
    this.mergedKey = key;
    this.merged = merged;
    return merged;
  }
}

function segmentAt(pace, t) {
  let lo = 0;
  let hi = pace.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (pace[mid][1] <= t) lo = mid + 1;
    else hi = mid;
  }
  return lo;
}

/** Owns time locally, for replaying a recorded run. */
export class ReplayClock {
  constructor(timeline) {
    this.timeline = timeline;
    this.t = timeline.start;
    this.playing = false;
    this.userRate = 1;
    this.autoPace = true;
    this.last = 0;
  }

  get paused() { return !this.playing; }
  get batch() { return false; }

  play() {
    if (this.t >= this.timeline.end - 1e-6) this.t = this.timeline.start;
    this.playing = true;
    this.last = performance.now();
  }

  pause() { this.playing = false; }

  seek(t) {
    this.t = Math.min(Math.max(t, this.timeline.start), this.timeline.end);
    this.last = performance.now();
  }

  time() {
    if (this.playing) {
      const now = performance.now();
      this.t = this.timeline.advance(this.t, now - this.last, this.userRate, this.autoPace);
      this.last = now;
      if (this.t >= this.timeline.end - 1e-6) {
        this.t = this.timeline.end;
        this.playing = false;
      }
    }
    return this.t;
  }
}
