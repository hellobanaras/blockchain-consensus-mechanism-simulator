import { fmtCount, html, pct, prng, text, toggle } from '../util.js';
import { nodeName } from '../model.js';

const HEX = '0123456789abcdef';

/** Mining race: hash power, the hash lottery, work done, and confirmations. */
export default class PowInstrument {
  constructor(root, header) {
    this.header = header;
    this.seed = header.seed ?? 1;
    const h3 = html('h3', null, root, 'Mining race');
    this.aside = html('span', 'aside', h3);
    html('p', 'th-rule', root, `${header.proto.rule}. Every miner tries nonces until a hash falls below the target; more hash power means more tries per second.`);
    this.attack = html('div', 'in-alert', root);
    this.attack.hidden = true;

    this.list = html('div', 'in-list', root);
    this.rows = header.nodes.map((_, i) => {
      const el = html('div', 'in-miner', this.list);
      const who = html('span', 'who', el, nodeName(header, i));
      const bar = html('div', 'in-bar', el);
      const fill = html('i', null, bar);
      const value = html('span', 'pct', el);
      return { el, who, fill, value };
    });

    this.hash = html('div', 'in-hash', root);
    const meter = html('div', 'in-meter', root);
    html('span', null, meter, 'Hashes tried by the network this round');
    this.work = html('span', 'mono', meter);
    this.confirm = html('dl', 'th-kv', root);
    this.confirm.style.marginTop = '10px';
  }

  render(world, t) {
    const shares = world.p.share ?? this.header.proto.share ?? [];
    const zeros = world.policies.difficultyZeros ?? 3;
    text(this.aside, `target: ${zeros} leading zeros · ×${(world.p.difficulty ?? 1).toFixed(2)}`);
    const max = Math.max(...shares, 0.01);

    let found = null;
    let privateLead = world.p.privateLead ?? null;
    let release = null;
    for (const e of world.round.ev) {
      if (e.t > t) break;
      if (e.k === 'BlockFound') {
        found = e;
        if (e.d?.private) privateLead = e.d.lead;
      } else if (e.k === 'PrivateRelease') {
        release = e;
        privateLead = null;
      }
    }

    const order = shares.map((s, i) => [s, i]).sort((a, b) => b[0] - a[0]).map(x => x[1]);
    order.forEach((i, rank) => {
      const row = this.rows[i];
      row.el.style.order = String(rank);
      row.fill.style.width = `${(shares[i] / max * 100).toFixed(1)}%`;
      text(row.value, pct(shares[i] ?? 0));
      toggle(row.el, 'win', found?.n === i);
      toggle(row.el, 'byz', world.byz.has(i));
      toggle(row.el, 'down', world.down.has(i));
    });

    if (found?.d?.hash) {
      const h = found.d.hash;
      const z = found.d.zeros ?? zeros;
      const markup = `<span class="zeros">${h.slice(0, z)}</span>${h.slice(z)}… ✓ <span class="miss">nonce ${found.d.nonce}</span>`;
      if (this.hash._html !== markup) {
        this.hash._html = markup;
        this.hash.innerHTML = markup;
      }
    } else {
      const rand = prng((this.seed * 7919 + Math.floor(t / 23)) >>> 0);
      let sample = '';
      for (let i = 0; i < 16; i++) sample += HEX[Math.floor(rand() * (i === 0 ? 15 : 16)) + (i === 0 ? 1 : 0)];
      text(this.hash, `${sample}… ✗ trying nonces`);
      this.hash._html = null;
    }

    let power = 0;
    for (let i = 0; i < this.header.nodes.length; i++) if (!world.down.has(i)) power += this.header.nodes[i].power ?? 0;
    text(this.work, fmtCount(Math.max(0, power * 1e12 * (t - world.round.t0) / 1000)));

    const needed = world.policies.confirmations ?? 3;
    const tip = world.tip();
    const lines = [];
    for (let b = tip, depth = 1; b && depth <= 3; b = world.chain.get(b.par), depth++) {
      if (b.h === 0) break;
      lines.push([`#${b.h}`, b.f ? `◆ settled (${needed}/${needed})` : `${Math.min(depth, needed)}/${needed} confirmations`]);
    }
    const key = lines.map(l => l.join(':')).join('|');
    if (this.confirm._key !== key) {
      this.confirm._key = key;
      this.confirm.replaceChildren(...lines.flatMap(([a, b]) => [html('dt', null, null, a), html('dd', null, null, b)]));
    }

    const attacker = [...world.byz][0];
    if (release) {
      this.attack.hidden = false;
      text(this.attack, `⚠ ${nodeName(this.header, release.n)} released ${release.d.blocks} hidden blocks, overtaking blocks that had ${release.d.honestDepth} confirmations.`);
    } else if (privateLead != null && attacker != null) {
      this.attack.hidden = false;
      text(this.attack, `Attacker ${nodeName(this.header, attacker)} (${pct(shares[attacker] ?? 0)} hash) is mining in secret: private chain ${privateLead >= 0 ? '+' : ''}${privateLead} vs public.`);
    } else {
      this.attack.hidden = true;
    }
  }
}
