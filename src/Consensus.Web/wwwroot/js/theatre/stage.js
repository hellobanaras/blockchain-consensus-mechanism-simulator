import { arcPath, attr, clamp, easeOut, easeTravel, fmtMs, glyphPath, html, legendGlyph, pct, PHASE_GLYPH, svg, text, toggle } from './util.js';
import { nodeName } from './model.js';

const W = 1000;
const H = 600;
const TOP = 70;
const BOTTOM = 96;
const SPAN_X = 700;
const MAX_STATIC_LINKS = 320;
const PULSE_WALL = 520;
const FLARE_WALL = 900;
const CHIP_WALL = 2600;
const SPOT_WALL = 1800;
const SHATTER_WALL = 600;
const LEGEND_PX = 30;
const NOTE_PX = 22;
const NOTE_MIN_PX = 220;

const PBFT_WORD = {
  'pre-prepared': 'pre-prepared',
  prepared: 'prepared ✓',
  committed: 'committed ◆',
  'view-change': 'wants new view'
};

const LEGEND = {
  PBFT: [['solid', 'pre-prepare'], ['ring', 'prepare'], ['diamond', 'commit'], ['triangle', 'view change'], ['drop', 'lost']],
  PoW: [['block', 'block'], ['drop', 'lost']],
  PoS: [['block', 'block'], ['vote', 'attestation'], ['drop', 'lost']],
  DPoS: [['block', 'block'], ['vote', 'vote'], ['drop', 'lost']],
  PoET: [['block', 'block'], ['drop', 'lost']]
};

/** The network: nodes, links and every message in flight, drawn for one instant. */
export class Stage {
  constructor(root, header, { onFocus, compact = false }) {
    this.header = header;
    this.protocol = header.protocol;
    const n = this.n = header.nodes.length;
    const R = n <= 7 ? 30 : n <= 10 ? 27 : n <= 16 ? 22 : n <= 24 ? 17 : n <= 36 ? 13 : 10;
    this.R = compact ? Math.round(R * 1.45) : R;
    this.mark = compact ? 1.6 : 1;
    this.detail = n <= 16;
    this.glyph = clamp(this.R * 0.24, 3.4, compact ? 10 : 6.8);

    this.el = html('div', 'th-stage', root);
    const uid = `th${Math.random().toString(36).slice(2, 8)}`;
    this.svg = svg('svg', {
      viewBox: `0 0 ${W} ${H}`,
      preserveAspectRatio: 'xMidYMid meet',
      role: 'img',
      'aria-label': `Network of ${n} nodes running ${header.protocol}`
    }, this.el);
    const defs = svg('defs', null, this.svg);
    const spot = svg('radialGradient', { id: `${uid}-spot` }, defs);
    svg('stop', { offset: '0%', style: 'stop-color: var(--proto); stop-opacity: .30' }, spot);
    svg('stop', { offset: '55%', style: 'stop-color: var(--proto); stop-opacity: .10' }, spot);
    svg('stop', { offset: '100%', style: 'stop-color: var(--proto); stop-opacity: 0' }, spot);

    this.layers = {};
    for (const name of ['hulls', 'links', 'spot', 'flares', 'pulses', 'nodes', 'packets', 'chips']) {
      this.layers[name] = svg('g', { class: `st-${name}` }, this.svg);
    }

    const scaleY = H - TOP - BOTTOM;
    this.pos = header.nodes.map(nd => ({ x: W / 2 + (nd.x - 0.5) * SPAN_X, y: TOP + nd.y * scaleY }));

    this.linkIndex = new Map();
    this.links = [];
    this.showLinks = (header.links?.length ?? 0) <= MAX_STATIC_LINKS;
    for (const [a, b, lat] of header.links ?? []) {
      const link = { a, b, lat, el: null };
      if (this.showLinks) {
        link.el = svg('line', {
          class: 'st-link',
          x1: this.pos[a].x, y1: this.pos[a].y, x2: this.pos[b].x, y2: this.pos[b].y
        }, this.layers.links);
      }
      this.links.push(link);
      this.linkIndex.set(a < b ? `${a}-${b}` : `${b}-${a}`, link);
    }

    this.spot = svg('circle', {
      class: 'st-spot', r: this.R * 3.4, cx: 0, cy: 0, fill: `url(#${uid}-spot)`, opacity: 0
    }, this.layers.spot);

    const labelSize = clamp(this.R * 0.52, 10, 15);
    this.nodes = header.nodes.map((nd, i) => {
      const p = this.pos[i];
      const g = svg('g', { class: 'st-node', transform: `translate(${p.x.toFixed(1)} ${p.y.toFixed(1)})`, tabindex: '-1' }, this.layers.nodes);
      g.addEventListener('click', () => onFocus?.(i));
      const R = this.R;
      const ring = svg('circle', { class: 'ring', r: R + 6, opacity: 0 }, g);
      const arc = svg('path', { class: 'arc', d: '' }, g);
      const timer = svg('path', { class: 'timer', d: '' }, g);
      svg('circle', { class: 'st-focus', r: R + 17 }, g);
      svg('circle', { class: 'byz-ring', r: R + 3.5 }, g);
      const body = svg('circle', { class: 'body', r: R }, g);
      const idx = svg('text', { class: 'idx', 'font-size': (R * 0.78).toFixed(1) }, g);
      idx.textContent = String(i + 1);
      const phase = svg('g', { class: 'phase', transform: `translate(${(R * 0.78).toFixed(1)} ${(-R * 0.78).toFixed(1)})` }, g);
      const phaseGlyph = svg('g', { class: 'pk' }, phase);
      const phasePath = svg('path', { class: 'g', d: '' }, phaseGlyph);
      const badge = svg('g', {
        class: 'st-flag',
        transform: `translate(${(-R * 0.8).toFixed(1)} ${(-R * 0.8).toFixed(1)})${this.mark !== 1 ? ` scale(${this.mark})` : ''}`
      }, g);
      const badgeDisc = svg('circle', { r: 8.5, class: 'st-badge-alert' }, badge);
      const badgeText = svg('text', { class: 'st-badge-text' }, badge);
      const headBadge = svg('text', {
        class: 'st-head-diverge', y: (-R - 6).toFixed(1), 'text-anchor': 'middle', 'font-size': (labelSize * 0.85).toFixed(1), opacity: 0
      }, g);
      const label = svg('text', { class: 'label', y: (R + labelSize + 5).toFixed(1), 'font-size': labelSize.toFixed(1) }, g);
      label.textContent = this.n > 24 ? `${i + 1}` : nodeName(header, i);
      const role = svg('text', { class: 'role', y: (R + labelSize * 2 + 8).toFixed(1), 'font-size': (labelSize * 0.9).toFixed(1) }, g);
      if (this.n > 24) role.setAttribute('opacity', '0');
      return { g, ring, arc, timer, body, phase, phaseGlyph, phasePath, badge, badgeDisc, badgeText, headBadge, role, label };
    });

    this.pulses = header.nodes.map(() => svg('circle', { class: 'st-pulse', r: 0, opacity: 0, 'stroke-width': 2 }, this.layers.pulses));
    this.flares = header.nodes.map(() => svg('circle', { class: 'st-flare', r: 0, opacity: 0 }, this.layers.flares));
    this.chips = header.nodes.map(() => {
      const g = svg('g', { class: 'st-chip', opacity: 0 }, this.layers.chips);
      svg('rect', { x: -26, y: -12, width: 52, height: 24, rx: 7 }, g);
      const t = svg('text', { 'font-size': 12.5 }, g);
      return { g, t };
    });

    this.pool = [];
    this.hulls = [];
    this.curtains = [];
    this.linkHotUntil = new Map();
    this.routeKey = null;

    const legend = this.legend = html('div', 'th-legend', this.el);
    for (const [kind, label] of LEGEND[this.protocol] ?? []) {
      const item = html('span', null, legend);
      item.appendChild(legendGlyph(kind));
      item.append(label);
    }
    this.note = html('div', 'th-stage-note', this.el);
    this.computeRoutes(new Set(), null);
    if (compact) {
      this.resize = new ResizeObserver(([entry]) => this.fitView(entry.contentRect));
      this.resize.observe(this.el);
    }
  }

  /**
   * A compact cell crops the drawing to the nodes. The note and legend overlays go in strips
   * above and below it, or beside it when the cell is wide enough for that to draw it larger.
   */
  fitView({ width, height }) {
    if (width < 1 || height < 1) return;
    const xs = this.pos.map(p => p.x);
    const ys = this.pos.map(p => p.y);
    const side = this.R + 30;
    let x0 = Math.min(...xs) - side;
    let w = Math.max(...xs) + side - x0;
    let y0 = Math.min(...ys) - this.R - 56;
    let h = Math.max(...ys) + this.R + 28 - y0;
    const legend = this.legend.getBoundingClientRect();
    const below = Math.max(legend.height + 16, LEGEND_PX);
    const margin = Math.max(legend.width, NOTE_MIN_PX) + 24;
    const stacked = Math.min(width / w, Math.max(height - below - NOTE_PX, 1) / h);
    const beside = Math.min(Math.max(width - 2 * margin, 1) / w, height / h);
    if (stacked >= beside) {
      y0 -= NOTE_PX / stacked;
      h += (below + NOTE_PX) / stacked;
    }
    if (w / h < width / height) {
      const grown = h * width / height;
      x0 -= (grown - w) / 2;
      w = grown;
    } else {
      const grown = w * height / width;
      y0 -= (grown - h) / 2;
      h = grown;
    }
    this.svg.setAttribute('viewBox', `${x0.toFixed(1)} ${y0.toFixed(1)} ${w.toFixed(1)} ${h.toFixed(1)}`);
  }

  computeRoutes(down, groups) {
    const n = this.n;
    const groupOf = new Int32Array(n);
    if (groups) {
      groupOf.fill(-1);
      groups.forEach((g, gi) => { for (const x of g) if (x >= 0 && x < n) groupOf[x] = gi; });
      for (let i = 0; i < n; i++) if (groupOf[i] < 0) groupOf[i] = 0;
    }
    const separated = (a, b) => groups != null && groupOf[a] !== groupOf[b];
    const dist = Array.from({ length: n }, (_, i) => Array.from({ length: n }, (_, j) => (i === j ? 0 : Infinity)));
    const next = Array.from({ length: n }, () => new Int32Array(n).fill(-1));
    for (const { a, b, lat } of this.links) {
      if (separated(a, b)) continue;
      dist[a][b] = dist[b][a] = lat;
      next[a][b] = b;
      next[b][a] = a;
    }
    for (let k = 0; k < n; k++) {
      if (down.has(k)) continue;
      for (let i = 0; i < n; i++) {
        if (dist[i][k] === Infinity) continue;
        for (let j = 0; j < n; j++) {
          const through = dist[i][k] + dist[k][j];
          if (through < dist[i][j]) {
            dist[i][j] = through;
            next[i][j] = next[i][k];
          }
        }
      }
    }
    this.next = next;
    this.routes = new Map();
    this.separatedFn = separated;
  }

  route(a, b) {
    const key = a * 4096 + b;
    let route = this.routes.get(key);
    if (route) return route;
    const hops = [a];
    let node = a;
    let guard = 0;
    while (node !== b && guard++ <= this.n) {
      const nx = this.next[node][b];
      if (nx < 0) break;
      hops.push(nx);
      node = nx;
    }
    if (node !== b) hops.splice(1, hops.length, b);
    const pts = hops.map(i => this.pos[i]);
    const cum = [0];
    for (let i = 1; i < pts.length; i++) cum.push(cum[i - 1] + Math.hypot(pts[i].x - pts[i - 1].x, pts[i].y - pts[i - 1].y));
    route = { pts, cum, length: cum[cum.length - 1] };
    this.routes.set(key, route);
    return route;
  }

  pointAt(route, f) {
    const inset = route.length > this.R * 2.4 ? this.R : 0;
    const d = inset + clamp(f, 0, 1) * (route.length - 2 * inset);
    const { pts, cum } = route;
    let i = 1;
    while (i < cum.length - 1 && cum[i] < d) i++;
    const seg = cum[i] - cum[i - 1] || 1;
    const u = (d - cum[i - 1]) / seg;
    return { x: pts[i - 1].x + (pts[i].x - pts[i - 1].x) * u, y: pts[i - 1].y + (pts[i].y - pts[i - 1].y) * u };
  }

  render(world, t, view) {
    const key = `${[...world.down].sort((a, b) => a - b).join(',')}|${world.groups ? JSON.stringify(world.groups) : ''}`;
    if (key !== this.routeKey) {
      this.routeKey = key;
      this.computeRoutes(world.down, world.groups);
      this.renderStatic(world);
    }
    const seen = this.renderPackets(world, t, view);
    this.renderNodes(world, t, view, seen);
    this.renderSpot(world, t, view);
    this.renderEffects(world, t, view, seen);
    this.renderNote(world, view);
  }

  renderStatic(world) {
    for (const link of this.links) {
      if (!link.el) continue;
      const cut = this.separatedFn(link.a, link.b);
      toggle(link.el, 'cut', cut);
      attr(link.el, 'opacity', world.down.has(link.a) || world.down.has(link.b) ? '.35' : '1');
    }
    for (const el of this.hulls) el.remove();
    for (const el of this.curtains) el.remove();
    this.hulls = [];
    this.curtains = [];
    if (!world.groups) return;
    const letters = 'ABCDEFGH';
    world.groups.forEach((group, gi) => {
      const pts = group.filter(i => i >= 0 && i < this.n).map(i => this.pos[i]);
      if (!pts.length) return;
      const hull = convexHull(pts);
      const d = hull.length === 1
        ? `M${hull[0].x} ${hull[0].y}l0.01 0`
        : `M${hull.map(p => `${p.x.toFixed(1)} ${p.y.toFixed(1)}`).join('L')}Z`;
      const pad = this.R * 2 + 26;
      const shape = svg('path', {
        class: 'st-hull', d, 'stroke-width': pad, 'stroke-linejoin': 'round', 'stroke-linecap': 'round',
        style: 'stroke: color-mix(in srgb, var(--alert) 9%, transparent); stroke-dasharray: none; fill: color-mix(in srgb, var(--alert) 9%, transparent)'
      }, this.layers.hulls);
      const top = pts.reduce((a, b) => (b.y < a.y ? b : a));
      const label = svg('text', { class: 'st-hull-label', x: top.x, y: top.y - this.R - 22, 'text-anchor': 'middle' }, this.layers.hulls);
      label.textContent = `Partition ${letters[gi] ?? gi + 1}`;
      this.hulls.push(shape, label);
    });
    if (world.groups?.length === 2) {
      const c0 = world.groups[0].filter(i => i >= 0 && i < this.n).map(i => this.pos[i]);
      const c1 = world.groups[1].filter(i => i >= 0 && i < this.n).map(i => this.pos[i]);
      if (c0.length && c1.length) {
        const m0 = c0.reduce((a, p) => ({ x: a.x + p.x, y: a.y + p.y }), { x: 0, y: 0 });
        m0.x /= c0.length; m0.y /= c0.length;
        const m1 = c1.reduce((a, p) => ({ x: a.x + p.x, y: a.y + p.y }), { x: 0, y: 0 });
        m1.x /= c1.length; m1.y /= c1.length;
        const mx = (m0.x + m1.x) / 2;
        const curtain = svg('line', {
          class: 'st-partition-curtain',
          x1: mx, y1: TOP - 8, x2: mx, y2: H - BOTTOM + 8,
          'stroke-width': 4
        }, this.layers.hulls);
        this.curtains.push(curtain);
      }
    }
  }

  collectSends(world, view) {
    const sends = world.round.sends;
    const previous = view.previous;
    if (!previous?.sends?.length) return sends;
    const late = previous.sends.filter(e => (e.a ?? e.t) > world.round.t0);
    return late.length ? late.concat(sends) : sends;
  }

  renderPackets(world, t, view) {
    const lastArrival = new Float64Array(this.n).fill(-Infinity);
    const prePrepared = new Uint8Array(this.n);
    const conflict = world.round.conflict;
    const hotLinks = new Set();
    let used = 0;
    const max = this.detail ? 900 : 420;
    for (const e of this.collectSends(world, view)) {
      if (e.t > t) break;
      const end = e.a ?? e.t;
      const drop = e.d?.drop;
      if (t >= end) {
        if (drop == null) {
          if (e.to != null && end > lastArrival[e.to]) lastArrival[e.to] = end;
          if (e.ph === 'pre-prepare' && e.to != null) prePrepared[e.to] = 1;
          if (view.reduced && e.n != null && e.to != null && view.wallSince(end, t) < 480) {
            hotLinks.add(e.n < e.to ? `${e.n}-${e.to}` : `${e.to}-${e.n}`);
          }
          continue;
        }
        if (used >= max) continue;
        const age = view.wallSince(end, t);
        if (age > SHATTER_WALL) continue;
        const p = this.pointAt(this.route(e.n, e.to), drop);
        const fade = 1 - age / SHATTER_WALL;
        const grow = 1 + age / SHATTER_WALL;
        const shards = [[0, 0], [-6, -4], [6, 4], [-4, 5]];
        for (let si = 0; si < 3; si++) {
          const sh = shards[si + 1];
          this.drawPacket(used++, { x: p.x + sh[0], y: p.y + sh[1] }, 'drop', fade * (1 - si * 0.12), false, grow + si * 0.08);
        }
        continue;
      }
      if (used >= max) continue;
      if (!this.detail && !(e.ph === 'pre-prepare' || e.ph === 'block' || e.ph === 'new-view' || e.n === view.focus || e.to === view.focus)) continue;
      let f = (t - e.t) / Math.max(end - e.t, 1e-6);
      f = view.reduced ? 0.5 : easeTravel(f);
      if (drop != null) f *= drop;
      const p = this.pointAt(this.route(e.n, e.to), f);
      const kind = PHASE_GLYPH[e.ph] ?? 'solid';
      this.drawPacket(used++, p, kind, 1, conflict?.has(e.b), 1);
    }
    for (let i = used; i < this.pool.length; i++) attr(this.pool[i].g, 'visibility', 'hidden');
    for (const link of this.links) {
      if (!link.el) continue;
      const key = link.a < link.b ? `${link.a}-${link.b}` : `${link.b}-${link.a}`;
      toggle(link.el, 'hot', hotLinks.has(key));
    }
    return { lastArrival, prePrepared };
  }

  drawPacket(i, p, kind, opacity, conflict, scale) {
    let pk = this.pool[i];
    if (!pk) {
      const g = svg('g', { class: 'pk' }, this.layers.packets);
      const path = svg('path', { class: 'g' }, g);
      pk = this.pool[i] = { g, path, kind: null, conflict: null, scale: null };
    }
    if (pk.kind !== kind || pk.conflict !== !!conflict) {
      pk.kind = kind;
      pk.conflict = !!conflict;
      pk.g.setAttribute('class', `pk ${kind}${conflict ? ' conflict' : ''}`);
      pk.path.setAttribute('d', glyphPath(kind, this.glyph));
    }
    attr(pk.g, 'visibility', 'visible');
    const s = scale === 1 ? '' : ` scale(${scale.toFixed(2)})`;
    attr(pk.g, 'transform', `translate(${p.x.toFixed(1)} ${p.y.toFixed(1)})${s}`);
    attr(pk.g, 'opacity', opacity >= 1 ? '1' : opacity.toFixed(2));
  }

  renderNodes(world, t, view, seen) {
    const spotOn = world.actor != null && !view.reduced && view.wallSince(world.actorT, t) < SPOT_WALL;
    const total = world.stake.reduce((a, b) => a + b, 0) || 1;
    const tipId = world.tip()?.id;
    for (let i = 0; i < this.n; i++) {
      const nd = this.nodes[i];
      const st = world.nodes[i];
      const down = world.down.has(i);
      const byz = world.byz.has(i);
      toggle(nd.g, 'down', down);
      toggle(nd.g, 'byz', byz);
      toggle(nd.g, 'actor', i === world.actor && !down);
      toggle(nd.g, 'focus', i === view.focus);
      toggle(nd.g, 'dim', spotOn && i !== world.actor);

      let share = 0;
      if (this.protocol === 'PoW') share = (world.p.share ?? this.header.proto?.share ?? [])[i] ?? 0;
      else if (this.protocol === 'PoS') share = world.stake[i] / total;
      else if (this.protocol === 'DPoS' && world.tally) share = world.tally[i] / Math.max(...world.tally, 1) * 0.5;
      attr(nd.ring, 'opacity', share > 0 ? '.6' : '0');
      attr(nd.arc, 'd', share > 0 ? arcPath(this.R + 6, share) : '');

      let timer = '';
      if (st.timer && t < st.timer.end && !down) {
        if (this.protocol === 'PoET') {
          const mean = (world.policies.targetBlockTimeMs ?? 2000) * Math.max(world.p.active ?? this.n, 1);
          timer = arcPath(this.R + 11, (st.timer.end - t) / mean);
        } else {
          timer = arcPath(this.R + 11, (st.timer.end - t) / Math.max(st.timer.end - st.timer.start, 1));
        }
      }
      attr(nd.timer, 'd', timer);

      let phase = null;
      if (this.protocol === 'PBFT') {
        phase = st.phase ?? (seen.prePrepared[i] || (i === world.primary && st.found > -Infinity) ? 'pre-prepared' : null);
        const glyph = { 'pre-prepared': 'solid', prepared: 'ring', committed: 'diamond', 'view-change': 'triangle' }[phase];
        toggle(nd.phase, 'on', !!glyph && !down);
        if (glyph && nd.phaseKind !== glyph) {
          nd.phaseKind = glyph;
          nd.phaseGlyph.setAttribute('class', `pk ${glyph}`);
          nd.phasePath.setAttribute('d', glyphPath(glyph, 6 * this.mark));
        }
      }

      const flag = down ? '✕' : world.slashed.has(i) || world.flagged.has(i) ? '!' : byz ? '!' : '';
      toggle(nd.badge, 'on', !!flag);
      if (flag) text(nd.badgeText, flag);
      attr(nd.badgeDisc, 'class', down ? 'st-badge-ink' : 'st-badge-alert');

      text(nd.role, this.roleText(world, i, t, phase));
      if (world.mempool > 0 && i === world.actor) {
        text(nd.label, this.n > 24 ? `${i + 1} · ${world.mempool} tx` : `${nodeName(this.header, i)} · mempool ${world.mempool}`);
      }

      const localHead = world.heads[i];
      const diverge = localHead && tipId && localHead !== tipId && !down;
      if (diverge) {
        const h = world.chain.get(localHead)?.h;
        text(nd.headBadge, h != null ? `#${h}` : '≠');
        attr(nd.headBadge, 'opacity', '1');
      } else {
        attr(nd.headBadge, 'opacity', '0');
      }
    }
  }

  roleText(world, i, t, phase) {
    if (world.down.has(i)) return 'offline';
    const byz = world.byz.has(i);
    const behaviour = byz ? this.behaviour(i, world) : null;
    switch (this.protocol) {
      case 'PBFT': {
        const base = i === world.primary ? `primary · view ${world.view}` : PBFT_WORD[phase] ?? 'backup';
        return byz ? `${base} · ${behaviour}` : base;
      }
      case 'PoW': {
        const share = (world.p.share ?? this.header.proto?.share ?? [])[i] ?? 0;
        return byz ? `${pct(share)} hash · attacker` : `${pct(share)} hash`;
      }
      case 'PoS': {
        if (world.slashed.has(i)) return 'slashed';
        const total = world.stake.reduce((a, b) => a + b, 0) || 1;
        const base = i === world.actor ? 'proposer' : `${pct(world.stake[i] / total)} stake`;
        return byz ? `${base} · ${behaviour}` : base;
      }
      case 'DPoS': {
        const producer = world.schedule?.[world.turn];
        const base = i === producer ? 'producing' : world.witnesses?.includes(i) ? 'witness' : 'candidate';
        return byz ? `${base} · ${behaviour}` : base;
      }
      case 'PoET': {
        if (world.flagged.has(i)) return 'quarantined';
        const timer = world.nodes[i].timer;
        const base = timer && t < timer.end ? `wait ${fmtMs(timer.end - t)}` : 'idle';
        return byz ? `${base} · cheating` : base;
      }
    }
    return '';
  }

  behaviour(i, world) {
    const b = world?.behaviors[i] ?? this.header.nodes[i]?.behavior;
    return b && b !== 'honest' ? b : this.header.proto?.behaviors?.[0] ?? 'byzantine';
  }

  renderSpot(world, t, view) {
    const actor = world.actor;
    const now = performance.now();
    const dt = Math.min(now - (this.spotAt ?? now), 100);
    this.spotAt = now;
    if (actor == null || world.down.has(actor)) {
      this.spotLevel = Math.max(0, (this.spotLevel ?? 0) - dt / 450);
      attr(this.spot, 'opacity', view.reduced ? '0' : this.spotLevel.toFixed(2));
      if (this.spotLevel === 0) this.spotPos = null;
      return;
    }
    const target = this.pos[actor];
    if (!this.spotPos || view.reduced) {
      this.spotPos = { x: target.x, y: target.y };
    } else {
      const k = 1 - Math.exp(-dt / 160);
      this.spotPos.x += (target.x - this.spotPos.x) * k;
      this.spotPos.y += (target.y - this.spotPos.y) * k;
    }
    this.spotLevel = view.reduced ? 1 : Math.min(1, (this.spotLevel ?? 0) + dt / 300);
    attr(this.spot, 'cx', this.spotPos.x.toFixed(1));
    attr(this.spot, 'cy', this.spotPos.y.toFixed(1));
    attr(this.spot, 'opacity', this.spotLevel.toFixed(2));
  }

  renderEffects(world, t, view, seen) {
    for (let i = 0; i < this.n; i++) {
      const pulse = this.pulses[i];
      const age = seen.lastArrival[i] > -Infinity && !view.reduced ? view.wallSince(seen.lastArrival[i], t) : Infinity;
      if (age < PULSE_WALL) {
        const p = age / PULSE_WALL;
        attr(pulse, 'cx', this.pos[i].x.toFixed(1));
        attr(pulse, 'cy', this.pos[i].y.toFixed(1));
        attr(pulse, 'r', (this.R + 3 + 16 * easeOut(p)).toFixed(1));
        attr(pulse, 'opacity', (0.5 * (1 - p)).toFixed(2));
      } else {
        attr(pulse, 'opacity', '0');
      }

      const st = world.nodes[i];
      const flare = this.flares[i];
      const found = Math.max(st.found, this.protocol === 'PoET' ? st.fired : -Infinity);
      const fAge = found > -Infinity && !view.reduced ? view.wallSince(found, t) : Infinity;
      if (fAge < FLARE_WALL) {
        const p = fAge / FLARE_WALL;
        attr(flare, 'cx', this.pos[i].x.toFixed(1));
        attr(flare, 'cy', this.pos[i].y.toFixed(1));
        attr(flare, 'r', (this.R * (1 + 1.1 * easeOut(p))).toFixed(1));
        attr(flare, 'opacity', (0.38 * (1 - p)).toFixed(2));
      } else {
        attr(flare, 'opacity', '0');
      }

      const chip = this.chips[i];
      const block = st.foundB ? world.chain.get(st.foundB) : null;
      const cAge = st.found > -Infinity ? view.wallSince(st.found, t) : Infinity;
      if (block && cAge < CHIP_WALL) {
        const rise = view.reduced ? 1 : easeOut(Math.min(1, cAge / 420));
        const fade = cAge < 160 ? cAge / 160 : cAge > CHIP_WALL - 500 ? (CHIP_WALL - cAge) / 500 : 1;
        const y = this.pos[i].y - this.R - 24 * this.mark - 10 * rise;
        attr(chip.g, 'transform', `translate(${this.pos[i].x.toFixed(1)} ${y.toFixed(1)})${this.mark !== 1 ? ` scale(${this.mark})` : ''}`);
        attr(chip.g, 'opacity', (view.reduced ? 1 : fade).toFixed(2));
        toggle(chip.g, 'private', !!block.pv);
        text(chip.t, block.pv ? `#${block.h} hidden` : `#${block.h}`);
      } else {
        attr(chip.g, 'opacity', '0');
      }
    }
  }

  renderNote(world, view) {
    const parts = [];
    if (world.groups) parts.push(`Network split into ${world.groups.length} partitions`);
    if (world.latencyScale !== 1) parts.push(`Latency ×${world.latencyScale}`);
    if (!this.showLinks) parts.push('Every node links to every other; links hidden');
    if (!this.detail) parts.push(view.focus != null ? `Showing proposals and ${nodeName(this.header, view.focus)}'s messages` : 'Showing proposals only; pick a node to see its messages');
    text(this.note, parts.join(' · '));
  }

  dispose() {
    this.resize?.disconnect();
    this.el.remove();
  }
}

function convexHull(points) {
  const pts = points.map(p => ({ x: p.x, y: p.y })).sort((a, b) => a.x - b.x || a.y - b.y);
  if (pts.length < 3) return pts;
  const cross = (o, a, b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
  const lower = [];
  for (const p of pts) {
    while (lower.length >= 2 && cross(lower[lower.length - 2], lower[lower.length - 1], p) <= 0) lower.pop();
    lower.push(p);
  }
  const upper = [];
  for (let i = pts.length - 1; i >= 0; i--) {
    const p = pts[i];
    while (upper.length >= 2 && cross(upper[upper.length - 2], upper[upper.length - 1], p) <= 0) upper.pop();
    upper.push(p);
  }
  upper.pop();
  lower.pop();
  return lower.concat(upper);
}
