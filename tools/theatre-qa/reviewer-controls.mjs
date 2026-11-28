import assert from 'node:assert/strict';
import { BASE, launch, READY } from './lib.mjs';

// Use a provisioned Viewer account. QA_GATEWAY_* supplies optional tunnel basic auth.
const { QA_EMAIL, QA_PASSWORD, QA_GATEWAY_USER, QA_GATEWAY_PASSWORD } = process.env;
assert(QA_EMAIL && QA_PASSWORD, 'Supply QA_EMAIL and QA_PASSWORD for a Viewer account.');
const browser = await launch();
const context = await browser.newContext({
  httpCredentials: QA_GATEWAY_USER ? {
    origin: new URL(BASE).origin, username: QA_GATEWAY_USER, password: QA_GATEWAY_PASSWORD
  } : undefined
});
const page = await context.newPage();
let runId;
async function request(method, path, body) {
  return await page.evaluate(async ({ method, path, body }) => {
    const response = await fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    return { status: response.status, redirected: response.redirected, text: await response.text() };
  }, { method, path, body });
}
async function action(name, body) {
  const result = await request('POST', '/api/simulations/' + runId + '/' + name, body);
  assert.equal(result.status, 202, name);
  console.log('Accepted:', name);
}
try {
  await page.goto(BASE + '/Account/Login');
  const anonymous = await request('POST', '/api/simulations?start=false', {});
  assert(anonymous.status === 401 || anonymous.status === 403 || anonymous.redirected, 'Application login required');
  await page.fill('[name="Input.Email"]', QA_EMAIL);
  await page.fill('[name="Input.Password"]', QA_PASSWORD);
  await page.locator('button[type=submit]').click();
  await page.waitForURL(url => url.pathname === '/');
  await page.goto(BASE + '/simulations');
  const createButton = page.getByRole('button', { name: 'New Simulation', exact: true }).first();
  const dialog = page.getByRole('heading', { name: 'Create New Simulation', exact: true });
  for (let attempt = 0; attempt < 5 && !await dialog.isVisible(); attempt++) {
    await createButton.click();
    await dialog.waitFor({ timeout: 1500 }).catch(() => {});
  }
  assert(await dialog.isVisible(), 'Viewer can open the creation form after hydration');
  const created = await request('POST', '/api/simulations?start=false', {
    name: 'Reviewer access check ' + Date.now(), algorithm: 'PBFT', nodeCount: 7, randomSeed: 29,
    maxRounds: 120, blockTimeMs: 5000, networkLatencyMs: 50, transactionsPerBlock: 10, networkTopology: 'FullMesh'
  });
  assert.equal(created.status, 201);
  runId = JSON.parse(created.text).id;
  await action('pause');
  await action('start');
  await action('faults', { type: 'Crash', nodes: [2] });
  await action('policies', { key: 'maxViewChanges', value: 3 });
  await action('playback', { batch: true });
  await action('step');
  await page.waitForFunction(async id => {
    const r = await fetch('/api/simulations/' + id + '/theatre?rounds=1');
    return r.ok && (await r.json()).rounds.length > 0;
  }, runId);
  await action('playback', { batch: false });
  await action('resume');
  await page.goto(BASE + '/simulation/' + runId);
  const stop = page.getByRole('button', { name: 'Stop', exact: true });
  await stop.waitFor();
  await page.waitForFunction(READY);
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export JSON', exact: true }).click();
  assert((await download).suggestedFilename().includes(runId.replaceAll('-', '')));
  // The download snackbar opens over the header and pauses its timer while hovered.
  await page.mouse.move(20, 160);
  const notice = page.locator('.mud-snackbar').filter({ hasText: 'Downloaded' });
  const dismiss = notice.getByRole('button').first();
  if (await dismiss.isVisible()) await dismiss.click();
  await stop.click();
  await page.getByText('Simulation stopped', { exact: true }).first().waitFor();
  await page.reload();
  const replay = await request('GET', '/api/simulations/' + runId + '/trace');
  assert.equal(replay.status, 200);
  assert(replay.text.includes('"rounds"'), 'Saved trace contains rounds');
  runId = undefined;
  console.log('PASS anonymous control denied; Viewer opened creation, created, paused, started, injected a fault, changed policy and playback, stepped, resumed, exported, stopped and read persisted replay.');
} finally {
  if (runId) await request('POST', '/api/simulations/' + runId + '/stop').catch(() => {});
  await browser.close();
}
