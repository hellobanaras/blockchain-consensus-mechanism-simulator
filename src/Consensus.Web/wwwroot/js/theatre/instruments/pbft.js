import { html, text, toggle } from '../util.js';
import { nodeName, shortName } from '../model.js';

const MAX_SEATS = 16;

function seatRow(root, name, seats, need = null) {
  const el = html('div', 'in-row', root);
  html('span', 'name', el, name);
  const row = { el, seats: [], count: null, total: seats, fillEl: null };
  if (seats > MAX_SEATS) {
    const bar = html('div', 'in-bar', el);
    row.fillEl = html('i', null, bar);
    if (need) html('span', 'in-mark', bar).style.left = `${(need / seats * 100).toFixed(1)}%`;
  } else {
    const box = html('div', 'in-seats', el);
    row.seats = Array.from({ length: seats }, () => html('span', 'in-seat', box));
  }
  row.count = html('span', 'count', el);
  return row;
}

const tally = (count, need) => count > need ? `${need}/${need} +${count - need}` : `${count}/${need}`;

function setBar(row, value) {
  if (row.fillEl) row.fillEl.style.width = `${Math.min(100, value / row.total * 100).toFixed(1)}%`;
}

/**
 * Quorum ladder: PRE-PREPARE, PREPARE and COMMIT seats at one replica, filled as
 * the messages actually arrive there. Counting mirrors PbftProtocol: prepares are
 * matched by block, the primary's prepare never counts, and a replica's own vote does.
 */
export default class PbftInstrument {
  constructor(root, header) {
    this.header = header;
    const n = this.n = header.nodes.length;
    const { f, prepareQuorum, commitQuorum } = header.proto;
    this.prepareQuorum = prepareQuorum;
    this.commitQuorum = commitQuorum;
    const h3 = html('h3', null, root, 'Quorum ladder');
    this.aside = html('span', 'aside', h3);
    html('p', 'th-rule', root,
      `${n} replicas tolerate f = ${f} faulty ones (n ≥ 3f + 1). PREPARE needs 2f = ${prepareQuorum} matching votes; COMMIT needs 2f + 1 = ${commitQuorum}.`);
    this.pre = seatRow(root, 'Pre-prepare', 1);
    this.prepare = seatRow(root, 'Prepare', n, prepareQuorum);
    this.commit = seatRow(root, 'Commit', n, commitQuorum);
    this.vc = seatRow(root, 'View change', n, commitQuorum);
    this.vc.el.hidden = true;

    const meter = html('div', 'in-meter', root);
    this.meterText = html('span', null, meter);
    this.meterValue = html('span', 'mono', meter);
    const bar = html('div', 'in-bar', meter);
    this.meterFill = html('i', null, bar);
    this.status = html('div', 'in-final', root);
    this.status.hidden = true;
  }

  render(world, t, view) {
    const n = this.n;
    const currentView = world.view;
    const primary = world.primary;
    let focus = view.focus;
    if (focus == null || focus === primary) {
      focus = [...Array(n).keys()].find(i => i !== primary && !world.down.has(i) && !world.byz.has(i)) ?? 0;
    }
    text(this.aside, `at ${nodeName(this.header, focus)}`);

    let accepted = null;
    let prePrepared = focus === primary && world.nodes[primary].found > -Infinity;
    const prepares = new Array(n).fill(null);
    const commits = new Array(n).fill(null);
    const vcVotes = new Set();
    let vcTarget = null;
    for (const e of world.round.ev) {
      if (e.t > t) break;
      if (e.k === 'ViewChange') vcTarget = e.d?.to ?? vcTarget;
    }
    const newPrimary = vcTarget != null ? vcTarget % n : null;

    for (const e of world.round.sends) {
      if (e.t > t) break;
      const arrived = e.a != null && e.a <= t && e.d?.drop == null;
      const msgView = e.d?.view;
      if (e.ph === 'view-change') {
        if (msgView === vcTarget && (e.n === newPrimary || e.to === newPrimary && arrived)) vcVotes.add(e.n);
        continue;
      }
      if (msgView !== currentView) continue;
      if (e.ph === 'pre-prepare') {
        if (e.to === focus && arrived && accepted == null) {
          accepted = e.b;
          prePrepared = true;
        }
      } else if (e.ph === 'prepare') {
        if (e.n === focus || e.to === focus && arrived) prepares[e.n] ??= e.b;
      } else if (e.ph === 'commit') {
        if (e.n === focus || e.to === focus && arrived) commits[e.n] ??= e.b;
      }
    }
    if (focus === primary) accepted = world.nodes[primary].foundB;

    toggle(this.pre.seats[0], 'on', prePrepared);
    text(this.pre.count, prePrepared ? '1/1' : '0/1');
    toggle(this.pre.el, 'met', prePrepared);

    const phase = world.nodes[focus].phase;
    const prepared = this.fill(this.prepare, prepares, accepted, focus, primary, true);
    text(this.prepare.count, tally(prepared, this.prepareQuorum));
    toggle(this.prepare.el, 'met', phase === 'prepared' || phase === 'committed');

    const committed = this.fill(this.commit, commits, accepted, focus, primary, false);
    text(this.commit.count, tally(committed, this.commitQuorum));
    toggle(this.commit.el, 'met', phase === 'committed');

    this.vc.el.hidden = vcTarget == null;
    if (vcTarget != null) {
      this.vc.seats.forEach((seat, i) => {
        toggle(seat, 'on', vcVotes.has(i));
        toggle(seat, 'self', i === newPrimary);
        toggle(seat, 'gone', world.down.has(i));
        seat.title = `${nodeName(this.header, i)}${i === newPrimary ? ' (next primary)' : ''}`;
      });
      setBar(this.vc, vcVotes.size);
      text(this.vc.count, tally(vcVotes.size, this.commitQuorum));
      toggle(this.vc.el, 'met', vcVotes.size >= this.commitQuorum);
    }

    const normal = 2 * n * (n - 1);
    text(this.meterText, `Messages this round (normal case 2n(n−1) = ${normal})`);
    text(this.meterValue, String(world.messages));
    this.meterFill.style.width = `${Math.min(100, world.messages / normal * 100).toFixed(1)}%`;

    const decided = world.decided;
    this.status.hidden = !decided;
    if (decided) {
      const height = world.chain.get(decided)?.h;
      text(this.status, `◆ Block #${height ?? '?'} committed. Final immediately; it can never fork.`);
    }
  }

  fill(row, votes, accepted, focus, primary, skipPrimary) {
    let count = 0;
    let conflicting = 0;
    for (let i = 0; i < votes.length; i++) {
      const gone = skipPrimary && i === primary;
      const b = votes[i];
      const ok = !gone && b != null && (accepted == null || b === accepted);
      const bad = !gone && b != null && accepted != null && b !== accepted;
      if (ok && accepted != null) count++;
      if (bad) conflicting++;
      const seat = row.seats[i];
      if (!seat) continue;
      toggle(seat, 'on', ok);
      toggle(seat, 'bad', bad);
      toggle(seat, 'gone', gone);
      toggle(seat, 'self', i === focus);
      seat.title = `${shortName(i)}${gone ? ' (primary: sends no PREPARE)' : i === focus ? ' (this replica)' : ''}${bad ? ': different block' : ''}`;
    }
    setBar(row, count);
    if (row.fillEl) toggle(row.fillEl.parentElement, 'is-alert', conflicting > 0);
    return count;
  }
}
