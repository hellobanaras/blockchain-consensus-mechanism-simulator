import { advance, computePace, wallMs } from './clock.js';

export const KEY_EVENTS = new Set([
  'Fork', 'Reorg', 'Orphan', 'ViewChange', 'NewView', 'Equivocation', 'Slash', 'Flagged', 'SafetyViolation',
  'PrivateRelease', 'Election', 'FaultApplied', 'FaultCleared', 'PolicyChanged', 'SlotMissed', 'Checkpoint'
]);

export const ALERT_EVENTS = new Set([
  'Reorg', 'ViewChange', 'Equivocation', 'Slash', 'Flagged', 'SafetyViolation', 'PrivateRelease',
  'FaultApplied', 'SlotMissed', 'MsgDrop'
]);

/** Forks, orphans and one-block reorgs are ordinary in Nakamoto consensus; only deeper damage is an alert. */
/**
 * Declarative event match used by chapter jumps and lab checkpoints:
 * { kind, minRound, node, phase, data: { key: value | {nonEmpty} | {gte} | {lte} }, outcome: { ok, why } }.
 */
export function matches(e, round, spec) {
  if (spec.kind && e.k !== spec.kind) return false;
  if (spec.minRound != null && round.r < spec.minRound) return false;
  if (spec.node != null && e.n !== spec.node) return false;
  if (spec.phase != null && e.ph !== spec.phase) return false;
  for (const [key, want] of Object.entries(spec.data ?? {})) if (!test(e.d?.[key], want)) return false;
  for (const [key, want] of Object.entries(spec.outcome ?? {})) if (!test(round.out?.[key], want)) return false;
  return true;
}

function test(value, want) {
  if (want !== null && typeof want === 'object' && !Array.isArray(want)) {
    if ('nonEmpty' in want) return (Array.isArray(value) ? value.length > 0 : value != null && value !== '') === !!want.nonEmpty;
    if ('gte' in want) return typeof value === 'number' && value >= want.gte;
    if ('lte' in want) return typeof value === 'number' && value <= want.lte;
    return false;
  }
  return value === want;
}

export function isAlert(e) {
  if (e.k === 'Reorg') return (e.d?.revertedSettled?.length ?? 0) > 0 || (e.d?.depth ?? 1) > 1;
  return ALERT_EVENTS.has(e.k);
}

export function nodeName(header, i) {
  if (i == null || i < 0) return 'nobody';
  const raw = header.nodes[i]?.name ?? `Node_${i + 1}`;
  return raw.replace(/_/g, ' ');
}

export const shortName = i => `N${i + 1}`;

/** Every round received so far, ordered, with derived pacing. */
export class Timeline {
  constructor(header, { live }) {
    this.header = header;
    this.live = live;
    this.rounds = [];
    this.byNumber = new Map();
    this.version = 0;
  }

  add(round) {
    prepare(round);
    const existing = this.byNumber.get(round.r);
    this.byNumber.set(round.r, round);
    if (existing) {
      this.rounds[this.rounds.indexOf(existing)] = round;
    } else if (!this.rounds.length || this.rounds[this.rounds.length - 1].r < round.r) {
      this.rounds.push(round);
    } else {
      this.rounds.push(round);
      this.rounds.sort((a, b) => a.r - b.r);
    }
    this.version++;
  }

  trim(max) {
    if (this.rounds.length <= max) return;
    for (const r of this.rounds.splice(0, this.rounds.length - max)) this.byNumber.delete(r.r);
    this.version++;
  }

  get(r) { return this.byNumber.get(r); }
  get empty() { return this.rounds.length === 0; }
  get start() { return this.rounds.length ? this.rounds[0].t0 : 0; }
  get end() { return this.rounds.length ? this.rounds[this.rounds.length - 1].t1 : 0; }
  get last() { return this.rounds[this.rounds.length - 1]; }

  indexAt(t) {
    const rs = this.rounds;
    let lo = 0;
    let hi = rs.length - 1;
    if (hi < 0) return -1;
    if (t <= rs[0].t0) return 0;
    while (lo < hi) {
      const mid = (lo + hi + 1) >> 1;
      if (rs[mid].t0 <= t) lo = mid;
      else hi = mid - 1;
    }
    if (lo < rs.length - 1 && t >= rs[lo].t1 && t >= rs[lo + 1].t0) return lo + 1;
    return lo;
  }

  roundAt(t) { return this.rounds[this.indexAt(t)]; }

  paceOf(round, autoPace) {
    if (this.live) return round.pace ?? [[round.t0, round.t1, 1]];
    const key = autoPace ? '_auto' : '_flat';
    return round[key] ??= computePace(round, this.header.latencyMs ?? 50, autoPace);
  }

  advance(t, wall, userRate, autoPace) {
    let i = this.indexAt(t);
    while (i >= 0 && i < this.rounds.length && wall > 0) {
      const round = this.rounds[i];
      const pace = this.paceOf(round, autoPace);
      const need = wallMs(pace, t, round.t1, userRate);
      if (wall < need) return advance(pace, t, wall, userRate);
      wall -= need;
      t = round.t1;
      i++;
      if (i < this.rounds.length) t = Math.max(t, this.rounds[i].t0);
    }
    return Math.min(t, this.end);
  }

  /** Wall-clock milliseconds the viewer experiences between two virtual instants. */
  wallBetween(from, to, userRate, autoPace) {
    if (to <= from) return 0;
    let total = 0;
    for (let i = Math.max(this.indexAt(from), 0); i < this.rounds.length; i++) {
      const round = this.rounds[i];
      if (round.t0 >= to) break;
      total += wallMs(this.paceOf(round, autoPace), Math.max(from, round.t0), Math.min(to, round.t1), userRate);
    }
    return total;
  }

  /** Previous or next event instant, for stepping. */
  eventNear(t, direction, filter = () => true) {
    let i = Math.max(this.indexAt(t), 0);
    while (i >= 0 && i < this.rounds.length) {
      const ev = this.rounds[i].ev;
      if (direction > 0) {
        for (const e of ev) if (e.t > t + 1e-6 && filter(e)) return e;
        i++;
      } else {
        for (let j = ev.length - 1; j >= 0; j--) if (ev[j].t < t - 1e-6 && filter(ev[j])) return ev[j];
        i--;
      }
    }
    return null;
  }
}

function prepare(round) {
  round.ev ??= [];
  round.sends = [];
  round.marks = [];
  round.conflict = null;
  let messages = 0;
  for (const e of round.ev) {
    if (e.k === 'MsgSend') {
      round.sends.push(e);
      messages++;
    } else if (KEY_EVENTS.has(e.k)) {
      round.marks.push(e);
      if (e.k === 'Equivocation' && e.d?.blocks?.length > 1) {
        round.conflict ??= new Set();
        for (const b of e.d.blocks.slice(1)) round.conflict.add(b);
      }
    }
  }
  round.messages = messages;
}

/**
 * The world as it stands at virtual time t: the round's opening snapshot with
 * every event up to t applied. Rebuilt from the snapshot when seeking backwards.
 */
export class WorldState {
  constructor(header) {
    this.header = header;
    this.n = header.nodes.length;
    this.protocol = header.protocol;
    this.round = null;
    this.version = 0;
    this.chainRev = 0;
  }

  at(timeline, t) {
    const round = timeline.roundAt(t);
    if (!round) return null;
    if (round !== this.round || t < this.t - 1e-6) this.reset(round);
    this.advanceTo(t);
    return this;
  }

  reset(round) {
    const snap = round.snap ?? {};
    const p = snap.p ?? {};
    this.round = round;
    this.cursor = 0;
    this.t = round.t0;
    this.version++;
    this.down = new Set(snap.down ?? []);
    this.byz = new Set(snap.byz ?? []);
    this.behaviors = p.behaviors ? [...p.behaviors] : this.header.nodes.map(n => n.behavior ?? 'honest');
    this.groups = snap.part?.length ? snap.part.map(g => [...g]) : null;
    this.latencyScale = p.latencyScale ?? 1;
    this.p = p;
    this.policies = { ...(p.pol ?? {}) };
    this.stake = p.stake ? [...p.stake] : this.header.nodes.map(x => x.stake);
    this.heads = snap.heads ? [...snap.heads] : [];
    this.chain = new Map();
    for (const b of snap.chain ?? []) this.chain.set(b.id, { ...b, born: -Infinity });
    this.flagged = new Set(p.flagged ?? []);
    this.slashed = new Set(p.slashed ?? []);
    this.nodes = Array.from({ length: this.n }, () => ({
      phase: null, phaseT: -Infinity, timer: null, fired: -Infinity, accepted: null, view: null,
      found: -Infinity, foundB: null, accepts: -Infinity
    }));
    this.actor = null;
    this.actorT = -Infinity;
    this.focal = null;
    this.messages = 0;
    this.drops = 0;
    this.decided = null;
    this.alerts = [];
    this.mempool = 0;
    this.txBurst = null;

    switch (this.protocol) {
      case 'PBFT':
        this.view = p.view ?? 0;
        this.primary = p.primary ?? 0;
        this.actor = this.primary;
        for (const node of this.nodes) node.view = this.view;
        break;
      case 'PoET':
        (p.timers ?? []).forEach((end, i) => {
          if (end >= 0) this.nodes[i].timer = { start: round.t0, end };
        });
        break;
      case 'DPoS':
        this.witnesses = [...(p.witnesses ?? [])];
        this.schedule = [...(p.schedule ?? [])];
        this.turn = p.turn ?? 0;
        this.tally = p.tally ? [...p.tally] : null;
        this.reliability = p.reliability ? [...p.reliability] : null;
        this.missed = new Set();
        break;
      case 'PoS':
        this.slot = p.slot;
        this.epoch = p.epoch;
        this.slotInEpoch = p.slotInEpoch;
        this.justifiedEpoch = p.justifiedEpoch;
        this.finalizedEpoch = p.finalizedEpoch;
        this.attested = new Map();
        break;
    }
    this.touch();
  }

  advanceTo(t) {
    const ev = this.round.ev;
    while (this.cursor < ev.length && ev[this.cursor].t <= t + 1e-9) this.apply(ev[this.cursor++]);
    this.t = t;
  }

  apply(e) {
    const node = e.n != null ? this.nodes[e.n] : null;
    const d = e.d ?? {};
    switch (e.k) {
      case 'MsgSend':
        this.messages++;
        if (d.drop != null) this.drops++;
        break;
      case 'LeaderElected':
        this.setActor(e.n, e.t);
        if (this.protocol === 'PBFT') {
          this.view = d.view ?? this.view;
          this.primary = d.primary ?? e.n;
        } else if (this.protocol === 'DPoS') {
          this.turn = d.turn ?? this.turn;
          if (d.schedule) this.schedule = [...d.schedule];
        } else if (this.protocol === 'PoS') {
          this.slot = d.slot ?? this.slot;
          this.epoch = d.epoch ?? this.epoch;
          this.slotInEpoch = this.slot != null && this.header.proto?.slotsPerEpoch
            ? (this.slot - 1) % this.header.proto.slotsPerEpoch : this.slotInEpoch;
        }
        break;
      case 'TxArrive':
        this.mempool = d.pending ?? 0;
        if (e.n != null) this.txBurst = { node: e.n, t: e.t, n: d.n, total: d.total };
        break;
      case 'BlockFound': {
        this.mempool = 0;
        this.addBlock(e, d);
        if (node) {
          node.found = e.t;
          node.foundB = e.b;
        }
        if (e.n != null && this.protocol !== 'PBFT' && !d.private) this.heads[e.n] = e.b;
        if (this.protocol !== 'PBFT') this.setActor(e.n, e.t);
        break;
      }
      case 'BlockAccepted':
        if (e.n != null) this.heads[e.n] = e.b;
        if (node) node.accepts = e.t;
        break;
      case 'Fork':
        this.mark(e.b, 'fork', true);
        break;
      case 'Reorg': {
        for (const id of d.dropped ?? []) this.mark(id, 'c', false);
        for (const id of d.revertedSettled ?? []) {
          this.mark(id, 'f', false);
          this.mark(id, 'rv', true);
        }
        this.makeCanonical(e.b);
        this.alerts.push(e);
        break;
      }
      case 'Orphan':
        this.mark(e.b, 'o', true);
        this.mark(e.b, 'c', false);
        break;
      case 'Finalized':
        this.finalize(e.b);
        if (this.protocol === 'PBFT') this.decided = e.b;
        if (d.epoch != null) this.finalizedEpoch = Math.max(this.finalizedEpoch ?? -1, d.epoch);
        break;
      case 'PrivateRelease':
        for (const b of this.chain.values()) if (b.pv) b.pv = false;
        this.touch();
        this.setActor(e.n, e.t);
        this.alerts.push(e);
        break;
      case 'Prepared':
        if (node) { node.phase = 'prepared'; node.phaseT = e.t; }
        break;
      case 'Commit':
        if (node) { node.phase = 'committed'; node.phaseT = e.t; node.timer = null; }
        break;
      case 'TimerStart':
        if (node) node.timer = { start: e.t, end: e.t + (d.ms ?? 0), view: d.view };
        break;
      case 'TimerFire':
        if (node) { node.fired = e.t; node.timer = null; }
        if (this.protocol === 'PoET') this.setActor(e.n, e.t);
        break;
      case 'ViewChange':
        if (node) { node.phase = 'view-change'; node.phaseT = e.t; node.view = d.to; }
        if (this.actor === this.primary) this.setActor(null, e.t);
        break;
      case 'NewView':
        this.view = d.view ?? this.view;
        this.primary = e.n;
        for (const x of this.nodes) if (x.phase === 'view-change') x.phase = null;
        this.setActor(e.n, e.t);
        break;
      case 'QuorumReached':
        if (this.protocol === 'PoS') this.quorum = { t: e.t, share: d.share, need: d.need, b: e.b };
        break;
      case 'Checkpoint':
        if (d.justified) this.justifiedEpoch = Math.max(this.justifiedEpoch ?? -1, d.epoch);
        break;
      case 'Equivocation': {
        const ids = (d.blocks ?? []).filter(id => !this.chain.has(id));
        const tip = this.tip();
        for (const id of ids) this.addBlock({ ...e, b: id }, { parent: tip?.id, h: (tip?.h ?? 0) + 1 });
        for (const id of d.blocks ?? []) this.mark(id, 'cf', true);
        this.setActor(e.n, e.t);
        this.alerts.push(e);
        break;
      }
      case 'Slash':
        if (e.n != null) this.slashed.add(e.n);
        if (e.n != null && d.burned != null) this.stake[e.n] = Math.max(0, this.stake[e.n] - d.burned);
        this.alerts.push(e);
        break;
      case 'Flagged':
        if (e.n != null) this.flagged.add(e.n);
        if (node) node.timer = null;
        this.alerts.push(e);
        break;
      case 'SlotMissed':
        if (this.missed && d.turn != null) this.missed.add(d.turn);
        this.alerts.push(e);
        break;
      case 'Election':
        if (d.witnesses) this.witnesses = [...d.witnesses];
        if (d.tally) this.tally = [...d.tally];
        this.lastElection = e;
        break;
      case 'FaultApplied':
        this.applyFault(d);
        this.alerts.push(e);
        break;
      case 'FaultCleared':
        this.applyFault(d);
        break;
      case 'PolicyChanged':
        if (d.key) this.policies[d.key] = d.to;
        break;
      case 'SafetyViolation':
        this.alerts.push(e);
        break;
    }
  }

  setActor(i, t) {
    this.actor = i ?? null;
    this.actorT = t;
  }

  applyFault(d) {
    const nodes = d.nodes ?? [];
    switch (d.type) {
      case 'Crash':
        for (const i of nodes) this.down.add(i);
        break;
      case 'Recover':
        for (const i of nodes) this.down.delete(i);
        break;
      case 'Byzantine':
        for (const i of nodes) {
          this.byz.add(i);
          this.behaviors[i] = d.behavior ?? 'byzantine';
        }
        break;
      case 'Honest':
        for (const i of nodes) {
          this.byz.delete(i);
          this.behaviors[i] = 'honest';
        }
        break;
      case 'NetworkPartition':
        this.groups = d.groups ? d.groups.map(g => [...g]) : null;
        break;
      case 'Heal':
        this.groups = null;
        break;
      case 'Latency':
        this.latencyScale = d.scale ?? 1;
        break;
      case 'ClearAll':
        this.down.clear();
        this.byz.clear();
        this.behaviors.fill('honest');
        this.groups = null;
        this.latencyScale = 1;
        break;
    }
  }

  addBlock(e, d) {
    if (!e.b || this.chain.has(e.b)) {
      const existing = this.chain.get(e.b);
      if (existing && existing.born === -Infinity) existing.born = e.t;
      return;
    }
    const tip = this.tip();
    const parent = d.parent ?? tip?.id ?? null;
    const h = d.h ?? ((this.chain.get(parent)?.h ?? 0) + 1);
    const extendsTip = !d.private && (!tip || parent === tip.id || this.chain.get(parent)?.c);
    this.chain.set(e.b, {
      id: e.b, par: parent, h, by: e.n, t: e.t, tx: d.tx,
      c: this.protocol !== 'PBFT' && extendsTip && !this.hasCanonicalAt(h),
      f: false, o: false, pv: !!d.private, fork: false, born: e.t
    });
    this.touch();
  }

  touch() {
    this.tipCache = null;
    this.chainRev++;
  }

  hasCanonicalAt(h) {
    for (const b of this.chain.values()) if (b.h === h && b.c) return true;
    return false;
  }

  mark(id, key, value) {
    const b = this.chain.get(id);
    if (!b) return;
    b[key] = value;
    this.touch();
  }

  makeCanonical(id) {
    let b = this.chain.get(id);
    while (b && !b.c) {
      b.c = true;
      b.o = false;
      b.pv = false;
      b = this.chain.get(b.par);
    }
    this.touch();
  }

  finalize(id) {
    let b = this.chain.get(id);
    while (b && !b.f) {
      b.f = true;
      b.c = true;
      b = this.chain.get(b.par);
    }
    this.touch();
  }

  tip() {
    if (this.tipCache !== null) return this.tipCache;
    let best = null;
    for (const b of this.chain.values()) {
      if (b.o || b.pv) continue;
      if (!best || b.h > best.h || (b.h === best.h && (b.c && !best.c || b.c === best.c && b.t < best.t))) best = b;
    }
    this.tipCache = best;
    return best;
  }

  finalHeight() {
    let h = 0;
    for (const b of this.chain.values()) if (b.f && b.h > h) h = b.h;
    return h;
  }

  isUp(i) { return !this.down.has(i); }

  /** True when a direct message between a and b must cross a partition. */
  separated(a, b) {
    if (!this.groups) return false;
    const ga = this.groups.findIndex(g => g.includes(a));
    const gb = this.groups.findIndex(g => g.includes(b));
    return ga !== gb;
  }
}
