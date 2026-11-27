import { html, pct, text, toggle } from '../util.js';
import { nodeName, shortName } from '../model.js';

const ROW = 24;

/** Ballot board (who the stake holders elected), the witness schedule and the irreversibility rule. */
export default class DposInstrument {
  constructor(root, header) {
    this.header = header;
    this.n = header.nodes.length;
    this.k = header.proto.k;
    const h3 = html('h3', null, root, 'Ballot board');
    this.aside = html('span', 'aside', h3);
    html('p', 'th-rule', root, `${header.proto.rule}.`);

    this.board = html('div', null, root);
    this.board.style.position = 'relative';
    this.board.style.height = `${this.n * ROW + 6}px`;
    this.cut = html('div', null, this.board);
    Object.assign(this.cut.style, {
      position: 'absolute', left: 0, right: 0, height: '0', borderTop: '2px dashed var(--proto)',
      transition: 'transform var(--m-hero) var(--ease-spring)'
    });
    this.rows = header.nodes.map((_, i) => {
      const el = html('div', 'in-miner', this.board);
      Object.assign(el.style, {
        position: 'absolute', left: 0, right: 0, top: 0, height: `${ROW - 4}px`,
        transition: 'transform var(--m-hero) var(--ease-spring)'
      });
      const who = html('span', 'who', el, nodeName(header, i));
      const bar = html('div', 'in-bar', el);
      const fill = html('i', null, bar);
      const value = html('span', 'pct', el);
      return { el, who, fill, value, bar };
    });

    html('h3', null, root, 'Witness schedule').style.marginTop = '12px';
    this.schedule = html('div', 'in-slots', root);
    this.lib = html('div', 'in-note', root);
  }

  render(world, t) {
    const tally = world.tally ?? this.header.nodes.map(() => 0);
    const witnesses = new Set(world.witnesses ?? []);
    const max = Math.max(...tally, 1);
    const order = tally.map((v, i) => [v, i]).sort((a, b) => b[0] - a[0] || a[1] - b[1]).map(x => x[1]);
    text(this.aside, `top ${this.k} of ${this.n} produce`);
    order.forEach((i, rank) => {
      const row = this.rows[i];
      row.el.style.transform = `translateY(${rank * ROW}px)`;
      row.fill.style.width = `${(tally[i] / max * 100).toFixed(1)}%`;
      text(row.value, String(Math.round(tally[i])));
      toggle(row.el, 'win', witnesses.has(i));
      toggle(row.el, 'down', world.down.has(i));
      toggle(row.el, 'byz', world.byz.has(i));
      toggle(row.bar, 'final', witnesses.has(i));
    });
    this.cut.style.transform = `translateY(${this.k * ROW - 2}px)`;

    const schedule = world.schedule ?? [];
    const produced = new Set();
    for (const e of world.round.ev) {
      if (e.t > t) break;
      if (e.k === 'BlockFound' && e.d?.turn != null) produced.add(e.d.turn);
    }
    const key = `${schedule.join(',')}|${world.turn}|${[...produced].join(',')}|${[...(world.missed ?? [])].join(',')}`;
    if (this.schedule._key !== key) {
      this.schedule._key = key;
      this.schedule.replaceChildren(...schedule.map((node, turn) => {
        const el = html('span', 'in-slot', null, shortName(node));
        el.title = `Turn ${turn + 1}: ${nodeName(this.header, node)}${world.reliability ? ` · reliability ${pct(world.reliability[node] ?? 1)}` : ''}`;
        if (produced.has(turn)) el.classList.add('done');
        if (world.missed?.has(turn)) el.classList.add('miss');
        if (turn === world.turn) el.classList.add('now');
        return el;
      }));
    }

    const lib = world.finalHeight();
    const need = this.header.proto.libThreshold;
    const markup = `Irreversible up to <b>#${lib}</b>: a block is final once ${need} different witnesses (⌊2K/3⌋ + 1) have built on it.`;
    if (this.lib._html !== markup) {
      this.lib._html = markup;
      this.lib.innerHTML = markup;
    }
  }
}
