import TEMPLATES from './captions.en.js';
import { advance, wallMs } from './clock.js';
import { linkTerms, ready as glossaryReady } from '../glossary.js';
import { isAlert, nodeName } from './model.js';
import { fmtMs, glyphPath, html, pct, PHASE_GLYPH, svg } from './util.js';

const HOLD_WALL = 2600;
const MIN_SHOW_WALL = 1300;
const LOW_MIN_SHOW_WALL = 500;
const STALE_WALL = 5000;
const QUEUE = 3;
const LOG = 8;

const PRIORITY = {
  SafetyViolation: 6,
  Reorg: 5, Slash: 5, Equivocation: 5, ViewChange: 5, PrivateRelease: 5, Flagged: 5, FaultApplied: 5,
  NewView: 4, QuorumReached: 4, Prepared: 4, Commit: 4, Finalized: 4, Election: 4, Checkpoint: 4, SlotMissed: 4,
  PolicyChanged: 4, FaultCleared: 4, Orphan: 4, Fork: 4,
  BlockFound: 3, LeaderElected: 3, TimerFire: 3, Note: 3,
  Reward: 2, Phase: 2,
  RoundStart: 1
};

const ONCE_PER_ROUND = new Set(['Prepared', 'Commit', 'ViewChange', 'Finalized', 'QuorumReached', 'Orphan', 'TimerFire', 'Reward', 'Checkpoint', 'MsgDrop']);
const FINAL_EVENTS = new Set(['Finalized', 'Commit', 'Checkpoint', 'NewView']);

const GLYPH = {
  BlockFound: 'block', Prepared: 'ring', Commit: 'diamond', Finalized: 'diamond', Checkpoint: 'diamond',
  QuorumReached: 'vote', LeaderElected: 'solid', NewView: 'triangle', ViewChange: 'triangle', TimerFire: 'triangle',
  Election: 'triangle', Fork: 'block', Orphan: 'block', Reorg: 'block'
};

/** Narrates the most important thing happening, holding each line long enough to read. */
export class Captions {
  constructor(root, header, logList) {
    this.header = header;
    this.protocol = header.protocol;
    this.el = html('div', 'th-caption', root);
    this.glyph = svg('svg', { class: 'glyph', viewBox: '-11 -11 22 22', 'aria-hidden': 'true' }, this.el);
    this.glyphGroup = svg('g', { class: 'pk solid' }, this.glyph);
    this.glyphPath = svg('path', { class: 'g', d: glyphPath('solid', 7) }, this.glyphGroup);
    this.glyph.style.visibility = 'hidden';
    const body = html('div', null, this.el);
    this.text = html('span', 'text', body);
    this.text.setAttribute('aria-live', 'polite');
    this.idle = html('span', 'idle', body);
    this.idle.hidden = true;
    this.idleLine = null;
    this.why = html('span', 'why', body);
    this.why.hidden = true;
    this.toggle = html('button', 'why-toggle', this.el, 'Why?');
    this.toggle.type = 'button';
    this.toggle.setAttribute('aria-expanded', 'false');
    this.toggle.addEventListener('click', () => this.setWhy(!this.showWhy));
    this.showWhy = false;
    this.logList = logList;
    this.cache = new WeakMap();
    this.current = null;
    this.world = null;
    this.logKey = null;
    glossaryReady.then(() => {
      if (this.current && this.world) this.show(this.current, this.world);
      this.idleLine = null;
    });
  }

  setWhy(on) {
    this.showWhy = on;
    this.toggle.setAttribute('aria-expanded', String(on));
    this.why.hidden = !on || !this.why.textContent;
  }

  schedule(round, pace, previous = null) {
    let entry = this.cache.get(round);
    if (entry && entry.pace === pace && entry.previous === previous) return entry;
    const candidates = [];
    const seen = new Set();
    for (const e of previous?.ev ?? []) {
      if (e.t < previous.t1 - 0.5 || seen.has(e.k)) continue;
      const priority = this.tailPriority(e.k);
      const template = priority && this.template(e.k, e);
      if (!template) continue;
      seen.add(e.k);
      candidates.push({ e, kind: e.k, priority, template, w: 0, tail: true });
    }
    seen.clear();
    for (const e of round.ev) {
      let kind = e.k;
      if (kind === 'MsgSend') {
        if (seen.has(`ph:${e.ph}`)) continue;
        seen.add(`ph:${e.ph}`);
        kind = 'Phase';
      } else if (ONCE_PER_ROUND.has(kind)) {
        if (seen.has(kind)) continue;
        seen.add(kind);
      }
      const priority = this.priorityOf(kind);
      if (!priority) continue;
      const template = this.template(kind, e);
      if (!template) continue;
      candidates.push({ e, kind, priority, template, w: wallMs(pace, round.t0, e.t, 1) });
    }

    const shown = [];
    const queue = [];
    let current = null;
    const minShow = c => c.priority <= 2 ? LOW_MIN_SHOW_WALL : MIN_SHOW_WALL;
    const byRank = (a, b) => b.priority - a.priority || a.w - b.w;
    const begin = (c, at) => {
      current = { ...c, ws: at, we: at + HOLD_WALL };
      shown.push(current);
    };
    const next = at => {
      queue.sort(byRank);
      while (queue.length) {
        const c = queue.shift();
        if (at - c.w <= STALE_WALL) return begin(c, at);
      }
      current = null;
    };
    const preemptAt = () => {
      if (!queue.length) return Infinity;
      queue.sort(byRank);
      const best = queue[0];
      if (best.priority <= current.priority) return Infinity;
      return Math.max(best.w, best.priority >= 5 ? current.ws : current.ws + minShow(current));
    };
    const settle = until => {
      while (current) {
        const tp = preemptAt();
        const at = Math.min(tp, current.we);
        if (at > until) return;
        if (tp <= current.we) {
          current.we = tp;
          begin(queue.shift(), tp);
        } else {
          next(current.we);
        }
      }
    };
    for (const c of candidates) {
      settle(c.w);
      if (!current) {
        begin(c, c.w);
      } else if (c.priority > current.priority && (c.priority >= 5 || c.w - current.ws >= minShow(current))) {
        current.we = c.w;
        begin(c, c.w);
      } else {
        queue.push(c);
        if (queue.length > QUEUE) {
          queue.sort((a, b) => b.priority - a.priority || b.w - a.w);
          queue.length = QUEUE;
        }
      }
    }
    settle(Infinity);

    const toVirtual = w => advance(pace, round.t0, w, 1);
    entry = {
      pace,
      previous,
      candidates,
      shown: shown.map(c => ({ ...c, t: Math.max(toVirtual(c.ws), c.e.t), end: Math.min(toVirtual(c.we), round.t1) }))
    };
    this.cache.set(round, entry);
    return entry;
  }

  priorityOf(kind) {
    if (kind === 'Finalized' && (this.protocol === 'PoW' || this.protocol === 'PoET')) return 3;
    return PRIORITY[kind];
  }

  /**
   * Priority of an event from the very end of the previous round, replayed as the next round
   * starts. PoW and PoET settle blocks exactly at round end, so their Finalized must be
   * replayed too, but low enough that the new round's own events take over quickly.
   */
  tailPriority(kind) {
    const priority = this.priorityOf(kind) ?? 0;
    if (priority >= 4) return priority;
    return kind === 'Finalized' ? 2 : 0;
  }

  template(kind, e) {
    const variant = kind === 'Phase' ? e.ph
      : kind === 'Election' && e.d?.removed?.length ? 'changed'
      : e.d?.private ? 'private'
      : e.d?.carried ? 'carried'
      : e.d?.revertedSettled ? 'settled'
      : null;
    const p = this.protocol;
    const keys = variant
      ? [`${p}.${kind}.${variant}`, `${p}.${kind}`, `${kind}.${variant}`, kind]
      : [`${p}.${kind}`, kind];
    for (const key of keys) if (TEMPLATES[key]) return TEMPLATES[key];
    return null;
  }

  render(world, t, view) {
    const round = world.round;
    const { shown, candidates } = this.schedule(round, view.pace(round), view.previous);
    let active = view.paused ? this.latestAt(candidates, round, t, view) : null;
    if (!active) {
      for (const c of shown) {
        if (c.t <= t + 1e-6 && t < c.end) active = c;
        if (c.t > t) break;
      }
    }
    this.world = world;
    if (active?.e !== this.current?.e) {
      this.current = active;
      this.show(active, world);
    }
    this.renderIdle(active ? null : this.idleTemplate(round));
    this.renderLog(world, t, view);
  }

  idleTemplate(round) {
    const stalled = this.protocol === 'PBFT' && round.out?.ok === false;
    return TEMPLATES[`${this.protocol}.Idle${stalled ? '.stalled' : ''}`]?.text ?? null;
  }

  renderIdle(line) {
    if (line === this.idleLine) return;
    this.idleLine = line;
    this.idle.replaceChildren(...(line ? linkTerms(line, this.protocol) : []));
    this.idle.hidden = !line;
  }

  latestAt(candidates, round, t, view) {
    let best = null;
    for (const c of candidates) {
      if (c.e.t > t + 1e-6) break;
      if (!best || c.priority >= best.priority || c.w - best.w > 250) best = c;
    }
    if (!best) return null;
    return wallMs(view.pace(round), best.e.t, t, 1) <= HOLD_WALL ? best : null;
  }

  show(c, world) {
    this.glyph.style.visibility = c ? '' : 'hidden';
    if (!c) {
      this.text.replaceChildren();
      this.why.replaceChildren();
      this.why.hidden = true;
      this.toggle.disabled = true;
      this.el.classList.remove('is-alert', 'final');
      return;
    }
    this.text.replaceChildren(...linkTerms(this.fill(c.template.text, c.e, world), this.protocol));
    this.text.classList.remove('enter');
    void this.text.offsetWidth;
    this.text.classList.add('enter');
    this.why.replaceChildren(...linkTerms(c.template.why ? this.fill(c.template.why, c.e, world) : '', this.protocol));
    this.why.hidden = !this.showWhy || !this.why.textContent;
    this.toggle.disabled = !this.why.textContent;
    const alert = isAlert(c.e) && c.e.k !== 'MsgDrop';
    this.el.classList.toggle('is-alert', alert);
    this.el.classList.toggle('final', !alert && FINAL_EVENTS.has(c.e.k));
    const glyph = alert ? 'drop' : c.kind === 'Phase' ? PHASE_GLYPH[c.e.ph] ?? 'solid' : GLYPH[c.e.k] ?? 'solid';
    this.glyphGroup.setAttribute('class', `pk ${glyph}`);
    this.glyphPath.setAttribute('d', glyphPath(glyph, 7));
  }

  renderLog(world, t, view) {
    if (!this.logList) return;
    const items = [];
    for (const round of view.recentRounds(world.round)) {
      const { candidates } = this.schedule(round, view.pace(round), round === world.round ? view.previous : null);
      for (const c of candidates) {
        if (c.e.t > t) break;
        if (c.tail || c.kind === 'Phase' || c.kind === 'RoundStart') continue;
        items.push({ c, round });
      }
    }
    const recent = items.slice(-LOG).reverse();
    const key = recent.map(x => `${x.round.r}:${x.c.e.s}`).join(',');
    if (key === this.logKey) return;
    this.logKey = key;
    this.logList.replaceChildren(...recent.map(({ c, round }) => {
      const li = html('li');
      if (isAlert(c.e)) li.classList.add('is-alert');
      else if (FINAL_EVENTS.has(c.e.k)) li.classList.add('final');
      html('span', 'when', li, `r${round.r} ${fmtMs(c.e.t - round.t0)}`);
      html('span', 'what', li, this.fill(c.template.text, c.e, world));
      return li;
    }));
  }

  fill(template, e, world) {
    const d = e.d ?? {};
    const h = this.header;
    const vars = this.vars(e, d, world);
    return template.replace(/\{([\w.]+)\}/g, (_, key) => {
      let value;
      if (key.startsWith('d.')) value = d[key.slice(2)];
      else if (key.startsWith('proto.')) value = h.proto?.[key.slice(6)];
      else if (key.startsWith('pol.')) value = world.policies?.[key.slice(4)];
      else value = vars[key];
      if (value == null) return '?';
      if (typeof value === 'number' && !Number.isInteger(value)) return String(Math.round(value * 100) / 100);
      if (Array.isArray(value)) return value.join(', ');
      return String(value);
    });
  }

  vars(e, d, world) {
    const h = this.header;
    const share = () => {
      if (this.protocol === 'PoW') return pct((world.p.share ?? h.proto?.share ?? [])[e.n] ?? 0);
      if (d.share != null) return pct(d.share);
      const total = world.stake.reduce((a, b) => a + b, 0) || 1;
      return e.n != null ? pct(world.stake[e.n] / total) : '?';
    };
    return {
      n: nodeName(h, e.n),
      to: nodeName(h, e.to),
      b: e.b ?? '',
      round: world.round.r,
      get share() { return share(); },
      share2: d.share != null ? pct(d.share) : '?',
      needPct: d.need != null ? pct(d.need) : '?',
      participation: d.participation != null ? pct(d.participation) : '?',
      reporter: nodeName(h, d.reporter),
      witnessCount: d.witnesses?.length ?? '?',
      removedNames: names(h, d.removed) || 'nobody',
      addedNames: names(h, d.added) || 'nobody',
      turn: (d.turn ?? 0) + 1,
      reliability: d.reliability != null ? pct(d.reliability) : '?',
      fault: describeFault(h, d)
    };
  }
}

function names(header, list) {
  return (list ?? []).map(i => nodeName(header, i)).join(', ');
}

function describeFault(header, d) {
  const names = (d.nodes ?? []).map(i => nodeName(header, i)).join(', ');
  switch (d.type) {
    case 'Crash': return `${names} crashed`;
    case 'Recover': return `${names || 'crashed nodes'} back online`;
    case 'NetworkPartition': return `the network splits into ${d.groups?.length ?? 2} partitions`;
    case 'Heal': return 'the partition healed';
    case 'Latency': return d.scale === 1 ? 'latency back to normal' : `network latency ×${d.scale}`;
    case 'Byzantine': return `${names} turns Byzantine (${d.behavior ?? 'misbehaving'})`;
    case 'Honest': return `${names} behaves honestly again`;
    case 'ClearAll': return 'all faults';
    default: return d.type ?? 'fault';
  }
}
