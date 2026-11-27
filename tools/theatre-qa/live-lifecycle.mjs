import assert from 'node:assert/strict';
import path from 'node:path';
import { BASE, OUT, launch, session, open } from './lib.mjs';

const browser = await launch();
let page, errors, id;
const report = message => console.log(`PASS ${message}`);

async function post(action, body = undefined) {
  const status = await page.evaluate(async ({ id, action, body }) => {
    const response = await fetch(`/api/simulations/${id}/${action}`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      ...(body === undefined ? {} : { body: JSON.stringify(body) })
    });
    if (!response.ok) throw new Error(`${action}: ${response.status} ${await response.text()}`);
    return response.status;
  }, { id, action, body });
  assert.equal(status, 202);
}

const snapshot = () => page.evaluate(id => fetch(`/api/simulations/${id}/theatre?rounds=60`).then(r => r.json()), id);

async function waitForRound(round) {
  await page.waitForFunction(async ({ id, round }) => {
    const data = await fetch(`/api/simulations/${id}/theatre?rounds=1`).then(r => r.json());
    return data.rounds.at(-1)?.r >= round;
  }, { id, round }, { timeout: 20000 });
}

try {
  ({ page, errors } = await session(browser));
  id = await page.evaluate(async () => {
    const response = await fetch('/api/simulations?start=false', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({
        name: 'QA live lifecycle and late rejoin', algorithm: 'PBFT', nodeCount: 7,
        randomSeed: 29, maxRounds: 100, blockTimeMs: 2000, networkLatencyMs: 50,
        transactionsPerBlock: 10, networkTopology: 'FullMesh'
      })
    });
    if (!response.ok) throw new Error(`Create failed: ${response.status}`);
    return (await response.json()).id;
  });
  await post('pause');
  await post('playback', { batch: true });
  await post('start');
  await post('step');
  await waitForRound(1);
  await post('step');
  await waitForRound(2);
  await open(page, `/simulation/${id}`);
  await page.waitForFunction(() => document.querySelector('.theatre').__theatre.now().round === 2);
  report('late dashboard attachment hydrates existing rounds and the paused clock');

  const next = page.getByRole('button', { name: 'Next event (→); next round when live', exact: true });
  await next.click();
  await waitForRound(3);
  await page.waitForFunction(() => document.querySelector('.theatre').__theatre.now().round === 3);
  assert.equal((await snapshot()).status, 'Paused');
  report('visible Step advances exactly one round and stays paused');

  await page.locator('.theatre .st-node').nth(2).click();
  await page.getByRole('button', { name: 'Make Byzantine', exact: true }).click();
  await next.click();
  await waitForRound(4);
  await page.waitForFunction(() => document.querySelectorAll('.theatre .st-node')[2]?.classList.contains('byz'));
  let state = await snapshot();
  assert.ok(state.rounds.at(-1).ev.some(e => e.k === 'FaultApplied' && e.d.type === 'Byzantine' && e.d.nodes.includes(2)));
  assert.match(await page.locator('.th-side').innerText(), /silent/);
  report('visible fault control changes the selected node and records the matching engine event');

  await page.getByRole('button', { name: 'Clear all', exact: true }).click();
  await next.click();
  await waitForRound(5);
  await page.waitForFunction(() => !document.querySelector('.theatre .st-node.byz') && !document.querySelector('.theatre .st-node.down'));
  state = await snapshot();
  assert.ok(state.rounds.at(-1).ev.some(e => e.k === 'FaultCleared' && e.d.type === 'ClearAll'));
  report('Clear all restores the visible honest network and persists the reset event');

  await post('playback', { batch: false, rate: 1, autoPace: false });
  await page.getByRole('button', { name: 'Play or pause (Space)', exact: true }).click();
  await waitForRound(6);
  await page.waitForFunction(() => !document.querySelector('.theatre').__theatre.now().paused);
  await page.getByRole('button', { name: 'Play or pause (Space)', exact: true }).click();
  await page.waitForFunction(async id => (await (await fetch(`/api/simulations/${id}/theatre?rounds=1`)).json()).status === 'Paused', id);
  report('visible Play and Pause control the running simulation');

  await page.goto(`${BASE}/simulations`, { waitUntil: 'domcontentloaded' });
  await post('playback', { batch: true });
  // Complete a possibly paused in-flight round, then wait out any outstanding step.
  const before = (await snapshot()).rounds.at(-1).r;
  await post('step');
  await page.waitForFunction(async ({ id, before }) => {
    const data = await fetch(`/api/simulations/${id}/theatre?rounds=1`).then(r => r.json());
    return data.clock.paused && data.clock.t >= data.rounds.at(-1).t1 && data.rounds.at(-1).r >= before;
  }, { id, before });

  await page.evaluate(async id => {
    let last = (await (await fetch(`/api/simulations/${id}/theatre?rounds=1`)).json()).rounds.at(-1).r;
    for (let step = 0; step < 65; step++) {
      const response = await fetch(`/api/simulations/${id}/step`, { method: 'POST' });
      if (!response.ok) throw new Error(`Detached step failed ${response.status}`);
      const deadline = Date.now() + 10000;
      while (true) {
        const data = await (await fetch(`/api/simulations/${id}/theatre?rounds=1`)).json();
        if (data.rounds.at(-1)?.r > last && data.clock.paused && data.clock.t >= data.rounds.at(-1).t1) {
          last = data.rounds.at(-1).r;
          break;
        }
        if (Date.now() > deadline) throw new Error('Detached step did not finish');
        await new Promise(resolve => setTimeout(resolve, 15));
      }
    }
  }, id);
  state = await snapshot();
  const latest = state.rounds.at(-1).r;
  assert.ok(latest > 60);
  assert.equal(state.rounds.length, 60);
  await open(page, `/simulation/${id}`);
  await page.waitForFunction(latest => document.querySelector('.theatre').__theatre.now().round === latest, latest);
  assert.equal(await page.locator('.theatre .st-node.byz').count(), 0);
  report(`rejoin after 65 missed rounds recovers round ${latest} from the bounded snapshot`);

  await post('stop');
  await page.waitForFunction(async id => (await (await fetch(`/api/simulations/${id}/theatre?rounds=1`)).json()).status === 'Stopped', id);
  await open(page, `/replay/${id}`);
  await page.waitForFunction(latest => document.querySelector('.theatre').__theatre.now().rounds === latest, latest);
  await page.reload({ waitUntil: 'domcontentloaded' });
  await page.waitForFunction(latest => document.querySelector('.theatre')?.__theatre?.now().rounds === latest, latest, { timeout: 30000 });
  assert.equal(await page.locator('#blazor-error-ui').isVisible(), false);
  assert.deepEqual(errors, []);
  await page.screenshot({ path: path.join(OUT, 'live-lifecycle-replay.png'), fullPage: true });
  report('stop persists every round; replay survives reload with no browser or circuit errors');
} finally {
  if (page && id) {
    await page.evaluate(id => fetch(`/api/simulations/${id}/stop`, { method: 'POST' }).catch(() => {}), id).catch(() => {});
  }
  await browser.close();
}
