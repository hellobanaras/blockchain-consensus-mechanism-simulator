// Recorded analytics: source fidelity, actual download, evidence switching and phone layout.
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import { BASE, OUT, launch, session, recordRuns } from './lib.mjs';

const checks = [];
const check = (ok, message) => { assert.ok(ok, message); checks.push(message); console.log(`PASS ${message}`); };
const browser = await launch();
const { page, errors } = await session(browser);
page.setDefaultTimeout(15000);
let id;
async function hydrate() {
  for (let attempt = 0; attempt < 3; attempt++) {
    await page.getByRole('button', { name: 'Toggle dark mode', exact: true }).click();
    try {
      await page.waitForFunction(() => localStorage.getItem('consensus.theme.dark') === 'true', null, { timeout: 1800 });
      await page.getByRole('button', { name: 'Toggle dark mode', exact: true }).click();
      await page.waitForFunction(() => localStorage.getItem('consensus.theme.dark') === 'false');
      return;
    } catch {
      if (await page.locator('#blazor-error-ui').isVisible()) break;
    }
  }
  throw new Error('Analytics page did not hydrate');
}
async function chooseSuite(text, count) {
  await page.locator('.mud-select div.mud-input-slot[tabindex="0"]').first().click();
  await page.getByText(text, { exact: true }).click();
  await page.waitForFunction(count => document.querySelectorAll('.mud-main-content table tbody tr').length === count, count);
}
try {
  const legacy = await page.evaluate(async () => Promise.all([
    ['/api/analytics/summary', 'GET'], ['/api/analytics/export?format=json', 'GET'],
    ['/api/analytics/export/chart/performance', 'GET'], ['/api/analytics/realtime', 'GET'],
    ['/api/analytics/report/custom', 'POST']
  ].map(async ([url, method]) => {
    const response = await fetch(url, { method });
    return { url, status: response.status, data: await response.json() };
  })));
  check(legacy.every(r => r.status === 410 && r.data.available === false
    && r.data.recordedAnalyticsUrl === '/specialized-analytics' && r.data.benchmarkEvidenceUrl === '/performance-baselines'),
  'all five retired analytics APIs return explicit unavailable status and recorded-evidence alternatives');
  // Only the expected HTTP410 resource failures belong to this negative API assertion.
  const unexpected = errors.filter(message => !message.includes('status of 410'));
  errors.splice(0, errors.length, ...unexpected);
  ({ pbft: id } = await recordRuns(page, { pbft: { name: 'QA measured analytics export', algorithm: 'PBFT', nodeCount: 7,
    randomSeed: 77, maxRounds: 12, blockTimeMs: 1000, networkLatencyMs: 40, transactionsPerBlock: 10, networkTopology: 'FullMesh' } }));
  const expected = await page.evaluate(id => fetch(`/api/simulations/${id}/theatre`).then(r => r.json()), id);
  check(expected.metrics.blocks > 0 && expected.metrics.successfulRounds > 0, 'known PBFT run supplies actual successful engine observations');
  for (const route of ['/specialized-analytics', '/finality-health']) {
    await page.goto(`${BASE}${route}?simulationId=${id}`);
    await page.getByText('QA measured analytics export', { exact: true }).waitFor();
    await page.locator('.mud-main-content table tbody tr').first().waitFor();
    await hydrate();
    const content = await page.locator('.mud-main-content').innerText();
    check(content.includes('in-memory engine snapshot'), `${route}: source is identified as the live engine`);
    check(content.includes('not physical network measurements') && content.includes('not measured by this simulator'), `${route}: virtual-time and unavailable physical-health boundaries are visible`);
    const virtualDuration = page.getByRole('row').filter({ has: page.getByRole('rowheader', { name: 'Virtual duration', exact: true }) });
    check((await virtualDuration.locator('td').first().innerText()) === `${Number(expected.metrics.virtualSeconds.toFixed(3))} s`, `${route}: rendered virtual duration matches the engine API`);
    const downloadPromise = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Export observed JSON', exact: true }).click();
    const download = await downloadPromise;
    const target = path.join(OUT, `analytics-${route.slice(1)}.json`);
    await download.saveAs(target);
    const exported = JSON.parse(await fs.readFile(target, 'utf8'));
    check(exported.simulationId === id && exported.source === 'in-memory engine snapshot', `${route}: actual JSON download records the selected identity and source`);
    for (const key of ['blocks', 'throughputTps', 'successfulRounds', 'finalityLagP95', 'leaderGini'])
      assert.equal(exported.metrics[key], expected.metrics[key], `${route}: exported ${key}`);
    check(true, `${route}: exported metrics match observed Core values`);
    await page.setViewportSize({ width: 390, height: 844 });
    await page.waitForFunction(() => document.documentElement.scrollWidth <= innerWidth + 1, null, { timeout: 5000 });
    check(true, `${route}: fits a 390px phone without page overflow`);
    await page.screenshot({ path: path.join(OUT, `analytics-${route.slice(1)}-mobile.png`), fullPage: true });
    await page.setViewportSize({ width: 1440, height: 900 });
  }
  await page.goto(`${BASE}/performance-baselines`);
  await page.locator('.mud-main-content table tbody tr').first().waitFor();
  await hydrate();
  check(await page.locator('.mud-main-content table tbody tr').count() === 5, 'S1 displays five measured protocol configurations');
  await chooseSuite('S4 · PBFT fault boundary and PoW example', 6);
  const halted = await page.getByRole('row').filter({ hasText: 'S4-PBFT-f4' }).locator('td').allTextContents();
  check(halted[2].replace(/\s/g, '') === '0.0%' && halted[4].trim() === 'Unavailable', 'S4 f+1 halt is zero success with unavailable finality, not perfect latency');
  await chooseSuite('S7 · Consensus cadence proxy', 3);
  check((await page.locator('.mud-main-content').innerText()).includes('no FL coordination or H5 validation is claimed'), 'S7 prominently limits cadence to a consensus proxy');
  const links = await page.locator('.mud-main-content a[href^="/experiments/S7/"]').evaluateAll(links => links.map(a => a.getAttribute('href')));
  check(links.length === 7, 'all seven actual S7 evidence files are linked');
  const evidence = await page.evaluate(async links => Promise.all(links.map(async url => {
    const response = await fetch(url); return { url, status: response.status, length: (await response.text()).length };
  })), links);
  check(evidence.every(e => e.status === 200 && e.length > 100), 'every evidence link returns a nonempty saved artifact');
  await page.setViewportSize({ width: 390, height: 844 });
  await page.waitForFunction(() => document.documentElement.scrollWidth <= innerWidth + 1, null, { timeout: 5000 });
  check(true, 'benchmark evidence fits a 390px phone without page overflow');
  await page.screenshot({ path: path.join(OUT, 'analytics-evidence-mobile.png'), fullPage: true });
  check(!await page.locator('#blazor-error-ui').isVisible(), 'analytics pages have no circuit error');
  check(errors.length === 0, `analytics pages have no browser errors: ${errors.join(' | ')}`);
} finally {
  await fs.writeFile(path.join(OUT, 'observed-analytics-report.json'), JSON.stringify({ base: BASE, at: new Date().toISOString(), simulationId: id, checks, errors }, null, 2));
  await browser.close();
}
