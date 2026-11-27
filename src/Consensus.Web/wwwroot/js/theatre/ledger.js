import { html, svg, text, toggle } from './util.js';
import { shortName } from './model.js';

const HEIGHT = 156;
const SHORT_HEIGHT = 122;
const COMPACT_WIDTH = 470;
const BW = 100;
const BH = 44;
const SIDE_H = 34;
const COL = 124;
const LANE_Y = [92, 44, 134];
const RIGHT_PAD = 84;
let ledgers = 0;

/** The chain as a strip of blocks: canonical in the middle, forks above, private below. */
export class Ledger {
  constructor(root, header) {
    this.header = header;
    this.protocol = header.protocol;
    this.el = html('div', 'th-ledger', root);
    this.el.style.height = `${HEIGHT}px`;
    const head = html('div', 'lg-head', this.el);
    html('span', null, head, 'Ledger');
    this.stats = html('span', 'stat', head);
    this.svg = svg('svg', { 'aria-hidden': 'true' }, this.el);
    const defs = svg('defs', null, this.svg);
    const hatchId = `lg-hatch-${++ledgers}`;
    this.el.style.setProperty('--lg-hatch', `url(#${hatchId})`);
    const hatch = svg('pattern', { id: hatchId, width: 6, height: 6, patternUnits: 'userSpaceOnUse', patternTransform: 'rotate(45)' }, defs);
    svg('rect', { width: 6, height: 6, style: 'fill: var(--node-fill)' }, hatch);
    svg('line', { x1: 0, y1: 0, x2: 0, y2: 6, style: 'stroke: color-mix(in srgb, var(--alert) 30%, transparent); stroke-width: 3' }, hatch);
    this.edges = svg('g', null, this.svg);
    this.blocks = svg('g', null, this.svg);
    this.overlay = svg('g', null, this.svg);
    this.finalLine = svg('line', { class: 'lg-final-line', x1: 0, x2: 0, y1: 18, y2: 122, opacity: 0 }, this.overlay);
    this.finalLabel = svg('text', { class: 'lg-final-label', x: 0, y: 13, 'text-anchor': 'middle', opacity: 0 }, this.overlay);
    this.forkLabel = svg('text', { class: 'lg-lane-label', x: 14, y: LANE_Y[1] + 4, opacity: 0 }, this.overlay);
    this.forkLabel.textContent = 'fork';
    this.privateLabel = svg('text', { class: 'lg-lane-label', x: 14, y: LANE_Y[2] + 4, opacity: 0 }, this.overlay);
    this.privateLabel.textContent = 'private';
    this.mainLabel = svg('text', { class: 'lg-lane-label', x: 14, y: LANE_Y[0] + 4 }, this.overlay);
    this.mainLabel.textContent = this.protocol === 'PBFT' ? 'decided' : 'chain';
    this.items = new Map();
    this.compact = root.classList.contains('compact');
    this.height = this.compact ? SHORT_HEIGHT : HEIGHT;
    this.el.style.height = `${this.height}px`;
    this.width = 900;
    this.scale = 1;
    this.measured = 0;
    this.key = null;
    this.resize = new ResizeObserver(entries => {
      this.measured = Math.round(entries[0].contentRect.width);
    });
    this.resize.observe(this.el);
  }

  /**
   * Presenter mode scales the strip up with the screen instead of showing more, smaller blocks.
   * A compact strip scales down when narrow so three blocks still clear the lane label, and
   * drops the attacker's private lane until a withheld block appears.
   */
  fit(tall = false) {
    if (this.measured <= 0) return;
    const presenter = this.el.parentElement?.classList.contains('presenter');
    const scale = presenter ? Math.min(1.6, Math.max(1, this.measured / 1440))
      : this.compact ? Math.min(1, this.measured / COMPACT_WIDTH) : 1;
    const height = this.compact && !tall ? SHORT_HEIGHT : HEIGHT;
    const width = Math.round(this.measured / scale);
    if (width === this.width && scale === this.scale && height === this.height) return;
    this.width = width;
    this.scale = scale;
    this.height = height;
    this.el.style.height = `${Math.round(height * scale)}px`;
    this.svg.setAttribute('viewBox', `0 0 ${width} ${height}`);
    this.key = null;
  }

  render(world, reduced) {
    this.reduced = reduced;
    if (this.compact) {
      const rev = `${world.version}:${world.chainRev}`;
      if (rev !== this.privateRev) {
        this.privateRev = rev;
        this.hasPrivate = [...world.chain.values()].some(b => b.pv);
      }
    }
    this.fit(this.hasPrivate);
    const key = `${world.version}:${world.chainRev}:${this.width}`;
    if (key === this.key) return;
    this.key = key;

    const chain = world.chain;
    const tip = world.tip();
    if (!tip) return;
    const main = new Set();
    for (let b = tip; b; b = chain.get(b.par)) main.add(b.id);

    const right = this.width - RIGHT_PAD;
    const columns = Math.max(3, Math.floor((right - 70) / COL) + 1);
    const minH = tip.h - columns + 1;
    const x = h => right - (tip.h - h) * COL;

    const visible = [...chain.values()].filter(b => b.h >= minH && b.h > 0 || b.h === 0 && minH <= 0);
    const stacks = new Map();
    const layout = new Map();
    for (const b of visible.sort((a, b) => a.h - b.h || a.t - b.t)) {
      const lane = main.has(b.id) ? 0 : b.pv ? 2 : 1;
      const slot = `${lane}:${b.h}`;
      const depth = stacks.get(slot) ?? 0;
      stacks.set(slot, depth + 1);
      const h = lane === 0 ? BH : SIDE_H;
      layout.set(b.id, { b, lane, x: x(b.h) - BW / 2 + depth * 10, y: LANE_Y[lane] - h / 2 - depth * 6, h });
    }

    for (const [id, item] of this.items) {
      if (!layout.has(id)) {
        item.g.remove();
        this.items.delete(id);
      }
    }

    let forks = 0;
    let privates = 0;
    let orphans = 0;
    let reverted = 0;
    for (const [id, l] of layout) {
      let item = this.items.get(id);
      const fresh = !item;
      if (fresh) item = this.create(l.b);
      const b = l.b;
      toggle(item.g, 'final', !!b.f);
      toggle(item.g, 'reverted', !!b.rv);
      toggle(item.g, 'conflict', !!b.cf && !b.o);
      toggle(item.g, 'orphan', !!b.o && !b.rv);
      toggle(item.g, 'private', !!b.pv);
      toggle(item.g, 'fork', l.lane === 1 && !b.o);
      toggle(item.g, 'forming', l.lane === 0 && !b.c && !b.f);
      if (l.lane === 1) forks++;
      if (l.lane === 2) privates++;
      if (b.rv) reverted++;
      else if (b.o) orphans++;
      item.rect.setAttribute('height', l.h);
      item.by.setAttribute('y', l.h - 8);
      item.id.setAttribute('y', l.h - 8);
      item.strike.setAttribute('y1', l.h / 2);
      item.strike.setAttribute('y2', l.h / 2);
      item.id.style.display = l.lane === 0 ? '' : 'none';
      const target = `translate(${l.x.toFixed(1)}px, ${l.y.toFixed(1)}px)`;
      if (fresh) {
        item.g.style.transition = 'none';
        item.g.style.transform = target;
        if (!this.reduced) {
          if (b.o) item.g.classList.add('lg-shatter');
          item.g.animate(
            [{ opacity: 0, transform: `translate(${l.x.toFixed(1)}px, ${(l.y - 18).toFixed(1)}px)` }, { opacity: 1, transform: target }],
            { duration: 700, easing: 'cubic-bezier(.16, 1, .3, 1)' });
        } else if (b.o) {
          item.g.style.opacity = '0.45';
        }
        item.g.getBoundingClientRect();
        item.g.style.transition = '';
      } else {
        item.g.style.transform = target;
        if (b.o && !this.reduced && !item.g.classList.contains('lg-shatter')) {
          item.g.classList.add('lg-shatter');
        }
      }
    }

    this.edges.replaceChildren();
    for (const l of layout.values()) {
      const parent = layout.get(l.b.par);
      if (!parent) continue;
      const x1 = parent.x + BW;
      const y1 = parent.y + parent.h / 2;
      const x2 = l.x;
      const y2 = l.y + l.h / 2;
      const mx = (x1 + x2) / 2;
      svg('path', {
        class: `lg-edge${l.b.pv ? ' private' : ''}`,
        d: `M${x1.toFixed(1)} ${y1.toFixed(1)}C${mx.toFixed(1)} ${y1.toFixed(1)} ${mx.toFixed(1)} ${y2.toFixed(1)} ${x2.toFixed(1)} ${y2.toFixed(1)}`,
        opacity: l.b.o ? 0.35 : 1
      }, this.edges);
    }

    const finalH = world.finalHeight();
    if (finalH > 0) {
      const fx = Math.max(x(finalH) + BW / 2 + (COL - BW) / 2, 40);
      const atEdge = fx + 44 > this.width;
      this.finalLine.style.transform = `translateX(${fx.toFixed(1)}px)`;
      this.finalLabel.style.transform = `translateX(${(atEdge ? Math.min(fx + 4, this.width - 6) : fx).toFixed(1)}px)`;
      this.finalLabel.setAttribute('text-anchor', atEdge ? 'end' : 'middle');
      this.finalLine.setAttribute('opacity', '1');
      this.finalLabel.setAttribute('opacity', '1');
      text(this.finalLabel, `◆ final ≤ #${finalH}`);
    } else {
      this.finalLine.setAttribute('opacity', '0');
      this.finalLabel.setAttribute('opacity', '0');
    }
    this.forkLabel.setAttribute('opacity', forks ? '1' : '0');
    this.privateLabel.setAttribute('opacity', privates ? '1' : '0');

    const pending = Math.max(0, tip.h - finalH);
    const parts = [`head <b>#${tip.h}</b>`, `final <b>#${finalH}</b>`];
    if (pending) parts.push(`${pending} awaiting finality`);
    if (forks) parts.push(`<b>${forks}</b> on a fork`);
    if (orphans) parts.push(`<b>${orphans}</b> orphaned`);
    if (reverted) parts.push(`<b class="bad">${reverted}</b> settled block${reverted === 1 ? '' : 's'} reverted`);
    if (privates) parts.push(`<b>${privates}</b> withheld by the attacker`);
    const markup = parts.join(' · ');
    if (this.stats._html !== markup) {
      this.stats._html = markup;
      this.stats.innerHTML = markup;
    }
  }

  create(b) {
    const g = svg('g', { class: 'lg-blk' }, this.blocks);
    const rect = svg('rect', { width: BW, height: BH, rx: 8 }, g);
    const h = svg('text', { class: 'h', x: 9, y: 17, 'font-size': 14 }, g);
    h.textContent = b.h === 0 ? 'genesis' : `#${b.h}`;
    const id = svg('text', { class: 'id', x: 9, y: BH - 8 }, g);
    id.textContent = b.id;
    const by = svg('text', { class: 'by', x: BW - 8, y: BH - 8, 'text-anchor': 'end' }, g);
    by.textContent = b.by != null ? shortName(b.by) : '';
    const lock = svg('path', {
      class: 'lock',
      d: `M${BW - 18} 9h10v8h-10z M${BW - 16} 9v-2.5a3 3 0 0 1 6 0V9`,
      style: 'fill: none; stroke: var(--final); stroke-width: 1.8'
    }, g);
    const strike = svg('line', { class: 'strike', x1: 4, x2: BW - 4, y1: BH / 2, y2: BH / 2 }, g);
    const title = svg('title', null, g);
    title.textContent = `Block #${b.h} ${b.id}${b.by != null ? ` by ${shortName(b.by)}` : ''}`;
    const item = { g, rect, h, id, by, lock, strike };
    this.items.set(b.id, item);
    return item;
  }

  dispose() {
    this.resize.disconnect();
    this.el.remove();
  }
}
