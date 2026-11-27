import { fmtMs, html, pct, text, toggle } from '../util.js';
import { nodeName } from '../model.js';

/** Wait timers racing to zero, observed win share against fair share, and the z-test. */
export default class PoetInstrument {
  constructor(root, header) {
    this.header = header;
    this.n = header.nodes.length;
    const h3 = html('h3', null, root, 'Wait timers');
    this.aside = html('span', 'aside', h3);
    html('p', 'th-rule', root, `${header.proto.rule}. Trusted hardware draws each wait at random, so nobody can choose to win.`);
    this.verdict = html('div', 'in-alert', root);
    this.verdict.hidden = true;
    this.timers = header.nodes.map((_, i) => {
      const el = html('div', 'in-timer', root);
      html('span', 'who', el, nodeName(header, i));
      const bar = html('div', 'in-bar', el);
      const fill = html('i', null, bar);
      const left = html('span', 'left', el);
      return { el, bar, fill, left };
    });

    html('h3', null, root, 'Share of recent wins').style.marginTop = '12px';
    this.wins = header.nodes.map((_, i) => {
      const el = html('div', 'in-miner', root);
      html('span', 'who', el, nodeName(header, i));
      const bar = html('div', 'in-bar', el);
      const fill = html('i', null, bar);
      const mark = html('span', 'in-mark', bar);
      const value = html('span', 'pct', el);
      return { el, bar, fill, mark, value };
    });
  }

  render(world, t) {
    const active = Math.max(world.p.active ?? this.n, 1);
    const mean = (world.policies.targetBlockTimeMs ?? 2000) * active;
    text(this.aside, `mean wait ${fmtMs(mean)}`);
    let fired = null;
    let flagged = null;
    for (const e of world.round.ev) {
      if (e.t > t) break;
      if (e.k === 'TimerFire') fired = e.n;
      else if (e.k === 'Flagged') flagged = e;
    }
    this.timers.forEach((row, i) => {
      const timer = world.nodes[i].timer;
      const remaining = timer ? Math.max(0, timer.end - t) : null;
      row.fill.style.width = remaining != null ? `${Math.min(100, remaining / mean * 100).toFixed(1)}%` : '0%';
      text(row.left, world.flagged.has(i) ? 'banned' : world.down.has(i) ? 'offline' : remaining != null ? fmtMs(remaining) : i === fired ? 'won' : '–');
      toggle(row.el, 'fired', i === fired);
      toggle(row.el, 'flagged', world.flagged.has(i));
      toggle(row.bar, 'is-alert', world.byz.has(i));
    });

    const counts = new Array(this.n).fill(0);
    let total = 0;
    for (const b of world.chain.values()) {
      if (!b.c || b.o || b.by == null || b.h === 0 || b.t > t) continue;
      counts[b.by]++;
      total++;
    }
    const fair = 1 / active;
    const scale = Math.max(fair * 2, ...counts.map(c => (total ? c / total : 0)), 0.01);
    this.wins.forEach((row, i) => {
      const share = total ? counts[i] / total : 0;
      row.fill.style.width = `${(share / scale * 100).toFixed(1)}%`;
      row.mark.style.left = `${(fair / scale * 100).toFixed(1)}%`;
      text(row.value, total ? pct(share) : '–');
      toggle(row.bar, 'is-alert', share > fair * 2 && counts[i] >= 3);
    });

    this.verdict.hidden = !flagged && world.flagged.size === 0;
    if (flagged) {
      const d = flagged.d;
      text(this.verdict, `z-test: ${nodeName(this.header, flagged.n)} won ${d.wins} of ${d.window} blocks (expected ${d.expected}). z = ${d.z} > ${d.zMax}: quarantined.`);
    } else if (world.flagged.size) {
      text(this.verdict, `Quarantined: ${[...world.flagged].map(i => nodeName(this.header, i)).join(', ')}`);
    }
  }
}
