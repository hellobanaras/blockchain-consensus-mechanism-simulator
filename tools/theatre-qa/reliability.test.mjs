import test from 'node:test';
import assert from 'node:assert/strict';
import { LiveClock } from '../../src/Consensus.Web/wwwroot/js/theatre/clock.js';
import { Timeline, WorldState } from '../../src/Consensus.Web/wwwroot/js/theatre/model.js';

const header = {
  protocol: 'PBFT', nodes: Array.from({ length: 4 }, (_, i) => ({ i, stake: 100, behavior: 'honest' })),
  proto: {}, latencyMs: 50
};

function timeline(...rounds) {
  const result = new Timeline(header, { live: true });
  for (const round of rounds) result.add(round);
  return result;
}

test('a delayed reconnect snapshot cannot rewind the live clock', () => {
  const clock = new LiveClock();
  const current = { round: 3, t: 2500, paused: true, userRate: 1 };
  clock.sync(current);
  clock.sync({ ...current, round: 2, t: 1999 });
  assert.equal(clock.state, current);
  clock.sync({ ...current, t: 2000 });
  assert.equal(clock.state, current);
  clock.sync({ ...current, paused: false });
  assert.equal(clock.paused, false, 'transport changes at the same instant must still apply');
});

test('clear all removes the same faults from the visual world as from the engine', () => {
  const rounds = timeline({ r: 1, t0: 0, t1: 1000, snap: { down: [0], byz: [1], part: [[0, 1], [2, 3]], p: { latencyScale: 3, behaviors: ['honest', 'silent', 'honest', 'honest'] } },
    ev: [{ k: 'FaultCleared', t: 500, d: { type: 'ClearAll' } }] });
  const world = new WorldState(header).at(rounds, 600);
  assert.equal(world.down.size, 0);
  assert.equal(world.byz.size, 0);
  assert.equal(world.groups, null);
  assert.equal(world.latencyScale, 1);
  assert.ok(world.behaviors.every(b => b === 'honest'));
});

test('Byzantine behavior survives both event playback and a direct seek snapshot', () => {
  const rounds = timeline(
    { r: 1, t0: 0, t1: 1000, snap: {}, ev: [{ k: 'FaultApplied', t: 100, d: { type: 'Byzantine', nodes: [2], behavior: 'silent' } }] },
    { r: 2, t0: 1000, t1: 2000, snap: { byz: [2], p: { behaviors: ['honest', 'honest', 'silent', 'honest'] } }, ev: [] }
  );
  const world = new WorldState(header);
  assert.equal(world.at(rounds, 500).behaviors[2], 'silent');
  assert.equal(new WorldState(header).at(rounds, 1500).behaviors[2], 'silent');
  assert.equal(world.at(rounds, 0).behaviors[2], 'honest', 'backward seeking rebuilds the opening state');
});

test('a rejoined round replaces its duplicate rather than producing duplicate animation events', () => {
  const rounds = timeline({ r: 1, t0: 0, t1: 1000, snap: {}, ev: [] });
  rounds.add({ r: 1, t0: 0, t1: 1000, snap: {}, ev: [{ k: 'Note', t: 1, d: { text: 'current' } }] });
  assert.equal(rounds.rounds.length, 1);
  assert.equal(rounds.get(1).ev.length, 1);
});
