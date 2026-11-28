import assert from 'node:assert/strict';
import { BASE, launch, READY } from './lib.mjs';

// Use an approved reviewer. An optional Viewer login exercises the same run
// with a registered account whose simulation access has not been approved.
const { QA_EMAIL, QA_PASSWORD, QA_VIEWER_EMAIL, QA_VIEWER_PASSWORD } = process.env;
assert(QA_EMAIL && QA_PASSWORD, 'Supply QA_EMAIL and QA_PASSWORD for an approved reviewer.');
const browser = await launch();
const page = await browser.newPage();
let runId;
async function request(method, path, body) {
  const response = await page.request.fetch(BASE + path, { method, data: body });
  return { status: response.status(), text: await response.text() };
}
async function action(name, body) {
  const result = await request('POST', '/api/simulations/' + runId + '/' + name, body);
  assert.equal(result.status, 202, name);
  console.log('Accepted:', name);
}

async function checkReadOnly(reader, deniedStatus) {
  const list = await reader.goto(BASE + '/simulations');
  assert.equal(list.status(), 200);
  await reader.getByText('Read-only access.', { exact: false }).first().waitFor();
  assert(await reader.getByRole('button', { name: 'New Simulation', exact: true }).first().isDisabled());
  for (const path of ['/api/simulations?start=false', ...['start', 'pause', 'resume', 'stop', 'step', 'faults', 'policies', 'playback']
    .map(op => '/api/simulations/' + runId + '/' + op)]) {
    const response = await reader.request.post(BASE + path, { data: {}, maxRedirects: 0 });
    assert.equal(response.status(), deniedStatus, path);
  }
  await reader.goto(BASE + '/labs/partition-pbft');
  await reader.getByText('Administrator approval is required to start this lab.').waitFor();
  assert.equal(await reader.getByRole('button', { name: 'Start the lab' }).count(), 0);
  for (const path of ['/compare', '/playground']) {
    await reader.goto(BASE + path);
    await reader.getByText('Custom experiments require an approved account.', { exact: false }).waitFor();
  }
  await reader.goto(BASE + '/Account/Approvals');
  assert.equal(await reader.getByRole('button', { name: 'Approve simulation access' }).count(), 0);
  assert.equal((await reader.request.get(BASE + '/api/simulations/' + runId + '/theatre?rounds=1')).status(), 200);
}

try {
  await page.goto(BASE + '/Account/Login');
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
  assert(await dialog.isVisible(), 'Approved reviewer can open the creation form after hydration');
  const created = await request('POST', '/api/simulations?start=false', {
    name: 'Reviewer access check ' + Date.now(), algorithm: 'PBFT', nodeCount: 7, randomSeed: 29,
    maxRounds: 120, blockTimeMs: 5000, networkLatencyMs: 50, transactionsPerBlock: 10, networkTopology: 'FullMesh'
  });
  assert.equal(created.status, 201);
  runId = JSON.parse(created.text).id;
  await action('pause');
  await action('start');
  const reader = await browser.newPage();
  await checkReadOnly(reader, 401);
  console.log('Signed-out visitor could read the live snapshot. All eight controls and creation returned 401.');
  if (QA_VIEWER_EMAIL && QA_VIEWER_PASSWORD) {
    await reader.goto(BASE + '/Account/Login');
    await reader.fill('[name="Input.Email"]', QA_VIEWER_EMAIL);
    await reader.fill('[name="Input.Password"]', QA_VIEWER_PASSWORD);
    await reader.locator('button[type=submit]').click();
    await reader.waitForURL(url => url.pathname === '/');
    await checkReadOnly(reader, 403);
    console.log('Unapproved Viewer could read the live snapshot. All eight controls and creation returned 403.');
  }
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
  const guestReplay = await browser.newPage();
  await guestReplay.goto(BASE + '/replay/' + runId);
  await guestReplay.waitForFunction(READY);
  assert.equal((await guestReplay.request.get(BASE + '/api/simulations/' + runId + '/trace')).status(), 200);
  console.log('Signed-out visitor replayed the recorded round.', runId);
  runId = undefined;
  console.log('PASS access verified; approved reviewer opened creation, created, paused, started, injected a fault, changed policy and playback, stepped, resumed, exported, stopped and read persisted replay.');
} finally {
  if (runId) await request('POST', '/api/simulations/' + runId + '/stop').catch(() => {});
  await browser.close();
}
