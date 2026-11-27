import { easeOut, html, pct, slicePath, svg, text, toggle } from '../util.js';
import { nodeName } from '../model.js';

const SPIN_WALL = 1600;
const PALETTE = ['#7556D8', '#2D74DA', '#138F87', '#C98A04', '#C93D7E', '#5B8C2A', '#B4562B', '#4A5FC1', '#8E44AD', '#16A085', '#D35400', '#2C3E50'];

/** Stake wheel, attestation gauge and Casper checkpoints. */
export default class PosInstrument {
  constructor(root, header) {
    this.header = header;
    this.n = header.nodes.length;
    const h3 = html('h3', null, root, 'Stake lottery');
    this.aside = html('span', 'aside', h3);
    html('p', 'th-rule', root, `${header.proto.rule}.`);
    this.alert = html('div', 'in-alert', root);
    this.alert.hidden = true;

    this.wheel = svg('svg', { class: 'in-wheel', viewBox: '-90 -96 180 186', role: 'img', 'aria-label': 'Stake wheel' }, root);
    this.spin = svg('g', null, this.wheel);
    this.slices = header.nodes.map((_, i) => {
      const path = svg('path', { class: 'slice', fill: PALETTE[i % PALETTE.length] }, this.spin);
      const label = svg('text', null, this.spin);
      label.textContent = String(i + 1);
      return { path, label };
    });
    svg('path', { class: 'pointer', d: 'M0 -80L-8 -95H8Z' }, this.wheel);
    svg('circle', { r: 20, style: 'fill: var(--panel)' }, this.wheel);
    this.center = svg('text', { style: 'fill: var(--stage-ink); font-size: 12px; font-weight: 800' }, this.wheel);

    this.slots = html('div', 'in-slots', root);
    this.slotEls = Array.from({ length: header.proto.slotsPerEpoch ?? 4 }, (_, i) => html('span', 'in-slot', this.slots, String(i + 1)));

    const meter = html('div', 'in-meter', root);
    html('span', null, meter, 'Stake attesting to this block');
    this.gaugeValue = html('span', 'mono', meter);
    this.gauge = html('div', 'in-bar', meter);
    this.gaugeFill = html('i', null, this.gauge);
    const mark = html('span', 'in-mark', this.gauge);
    mark.style.left = `${((header.proto.threshold ?? 2 / 3) * 100).toFixed(1)}%`;

    this.kv = html('dl', 'th-kv', root);
    this.kv.style.marginTop = '10px';
    this.stakeKey = null;
  }

  layout(stake) {
    const total = stake.reduce((a, b) => a + b, 0) || 1;
    let a = -Math.PI / 2;
    this.centers = [];
    stake.forEach((s, i) => {
      const span = s / total * Math.PI * 2;
      const { path, label } = this.slices[i];
      path.setAttribute('d', span > 0 ? slicePath(0, 0, 78, a, a + span) : '');
      const mid = a + span / 2;
      label.setAttribute('x', (52 * Math.cos(mid)).toFixed(1));
      label.setAttribute('y', (52 * Math.sin(mid)).toFixed(1));
      label.setAttribute('opacity', span > 0.25 ? '1' : '0');
      this.centers[i] = (mid + Math.PI / 2) * 180 / Math.PI;
      a += span;
    });
  }

  render(world, t, view) {
    const stake = world.stake;
    const key = stake.map(s => s.toFixed(1)).join(',');
    if (key !== this.stakeKey) {
      this.stakeKey = key;
      this.layout(stake);
    }
    const total = stake.reduce((a, b) => a + b, 0) || 1;
    const proposer = world.actor;
    text(this.aside, `epoch ${world.epoch ?? 0} · slot ${world.slot ?? '–'}`);

    let rotation = 0;
    if (proposer != null) {
      const target = -this.centers[proposer];
      const p = view.reduced ? 1 : Math.min(1, view.wallSince(world.actorT, t) / SPIN_WALL);
      rotation = target - (1 - easeOut(p)) * 540;
    }
    this.spin.setAttribute('transform', `rotate(${rotation.toFixed(2)})`);
    this.slices.forEach(({ path }, i) => toggle(path, 'out', world.slashed.has(i) || world.down.has(i)));
    text(this.center, proposer != null ? `N${proposer + 1}` : '–');

    this.slotEls.forEach((el, i) => {
      toggle(el, 'done', i < (world.slotInEpoch ?? 0));
      toggle(el, 'now', i === (world.slotInEpoch ?? 0));
    });

    let attesting = proposer != null && !world.down.has(proposer) ? stake[proposer] : 0;
    for (const e of world.round.sends) {
      if (e.t > t) break;
      if (e.ph === 'attest' && e.to === proposer && e.a <= t && e.d?.drop == null) attesting += e.d?.stake ?? 0;
    }
    const quorum = world.quorum && world.quorum.t <= t ? world.quorum : null;
    const share = quorum ? Math.max(quorum.share, attesting / total) : attesting / total;
    this.gaugeFill.style.width = `${Math.min(100, share * 100).toFixed(1)}%`;
    toggle(this.gauge, 'final', !!quorum);
    text(this.gaugeValue, quorum ? `${pct(share)} ✓ justified` : pct(share));

    const rows = [
      ['Justified epoch', world.justifiedEpoch >= 0 ? String(world.justifiedEpoch) : 'none yet'],
      ['Finalized epoch', (world.finalizedEpoch ?? -1) >= 0 ? String(world.finalizedEpoch) : 'none yet'],
      ['Proposer stake', proposer != null ? `${nodeName(this.header, proposer)} · ${pct(stake[proposer] / total)}` : '–']
    ];
    const kvKey = rows.flat().join('|');
    if (this.kv._key !== kvKey) {
      this.kv._key = kvKey;
      this.kv.replaceChildren(...rows.flatMap(([a, b]) => [html('dt', null, null, a), html('dd', null, null, b)]));
    }

    let slash = null;
    for (const e of world.round.ev) {
      if (e.t > t) break;
      if (e.k === 'Slash') slash = e;
    }
    this.alert.hidden = !slash && world.slashed.size === 0;
    if (slash) {
      text(this.alert, `⚖ ${nodeName(this.header, slash.n)} signed two blocks for one slot and lost ${slash.d.burned} stake.`);
    } else if (world.slashed.size) {
      text(this.alert, `Slashed: ${[...world.slashed].map(i => nodeName(this.header, i)).join(', ')}`);
    }
  }
}
