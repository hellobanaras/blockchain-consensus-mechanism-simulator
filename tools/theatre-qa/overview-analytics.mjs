// Overview acceptance: recorded-data semantics, real filters, empty state and actual downloads.
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import { BASE, OUT, launch, session, recordRuns } from './lib.mjs';

const checks = [];
const check = (ok, message) => { assert.ok(ok, message); checks.push(message); console.log(`PASS ${message}`); };
const browser = await launch();
const { page, errors } = await session(browser, { width: 1440, height: 1000 });
page.setDefaultTimeout(20000);
let fixtureIds, failed;
const algorithmTable = () => page.locator('.stats-table-card').filter({ has: page.getByRole('heading', { name: 'Recorded Algorithm Summary', exact: true }) });
const nodeTable = () => page.locator('.stats-table-card').filter({ has: page.getByRole('heading', { name: 'Recorded Node Block Counts', exact: true }) });
const simulationCount = () => page.locator('.stats-card').filter({ hasText: 'Total Simulations' }).locator('.stats-value');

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
  throw new Error('Overview did not hydrate');
}
async function download(format) {
  const [file] = await Promise.all([
    page.waitForEvent('download'),
    page.getByRole('button', { name: `Export ${format.toUpperCase()}`, exact: true }).click()
  ]);
  check(new RegExp(`^analytics-export-.*\\.${format}$`).test(file.suggestedFilename()), `overview: ${format.toUpperCase()} action produces a named download`);
  const target = path.join(OUT, `overview-analytics.${format}`);
  await file.saveAs(target);
  return fs.readFile(target, 'utf8');
}

try {
  fixtureIds = await recordRuns(page, {
    pow: { name: 'QA overview recorded PoW', algorithm: 'PoW', nodeCount: 4, randomSeed: 219, maxRounds: 5,
      blockTimeMs: 1000, networkLatencyMs: 40, transactionsPerBlock: 10, networkTopology: 'FullMesh' },
    pbft: { name: 'QA overview recorded PBFT', algorithm: 'PBFT', nodeCount: 4, randomSeed: 220, maxRounds: 5,
      blockTimeMs: 1000, networkLatencyMs: 40, transactionsPerBlock: 10, networkTopology: 'FullMesh' }
  });
  const response = await page.goto(`${BASE}/analytics-v3`, { waitUntil: 'domcontentloaded' });
  check(response.ok(), 'overview: route returns HTTP success');
  await algorithmTable().locator('tbody tr').first().waitFor();
  await hydrate();
  await algorithmTable().locator('tbody tr').first().waitFor();
  const basis = 'Stored canonical block counts; run completion is a lifecycle status, not consensus success.';
  check((await page.locator('.analytics-container').innerText()).includes(basis), 'overview: data-basis notice distinguishes stored counts from consensus success');
  check((await page.locator('.analytics-container').innerText()).includes('Timeline buckets group entire recorded run outcomes by run start'), 'overview: timeline provenance explains run-start grouping');
  check(await page.getByRole('link', { name: 'Protocol observations', exact: true }).count() === 1
    && await page.getByRole('link', { name: 'benchmark evidence', exact: true }).count() === 1,
  'overview: links to measured snapshots and matched benchmark evidence');
  const headers = await algorithmTable().locator('thead th').allTextContents();
  for (const label of ['Playback block rate', 'Run completion', 'Virtual throughput (tx/s)'])
    check(headers.some(value => value.trim() === label), `overview: recorded algorithm table labels ${label}`);
  check(await algorithmTable().locator('tbody tr').count() >= 2, 'overview: the unfiltered cohort contains multiple recorded algorithms');
  const physical = await nodeTable().locator('tbody tr td:nth-child(5)').allTextContents();
  check(physical.length > 0 && physical.every(value => value.trim() === 'Unavailable'), 'overview: physical node uptime is unavailable for every displayed node');

  await page.getByLabel('Algorithm', { exact: true }).selectOption('ProofOfWork');
  await page.getByRole('button', { name: 'Apply Filters', exact: true }).click();
  await page.waitForFunction(() => {
    const card = [...document.querySelectorAll('.stats-table-card')].find(card => card.querySelector('h5')?.textContent === 'Recorded Algorithm Summary');
    const rows = [...(card?.querySelectorAll('tbody tr') ?? [])];
    return rows.length === 1 && rows[0].querySelector('td')?.textContent.trim() === 'ProofOfWork';
  });
  check(true, 'overview: algorithm filter actually narrows the recorded table to PoW');
  const total = Number((await simulationCount().innerText()).replaceAll(',', ''));
  check(Number((await algorithmTable().locator('tbody tr td').nth(1).innerText()).trim()) === total,
    'overview: filtered algorithm count agrees with the cohort summary');
  check((await algorithmTable().locator('tbody tr td').last().innerText()).includes('recorded snapshots'),
    'overview: virtual throughput declares its recorded-snapshot denominator');
  const json = JSON.parse(await download('json'));
  check(json.DataBasis?.includes(basis) && json.TotalSimulations === total,
    'overview: JSON export carries the data basis and current filtered simulation count');
  check(JSON.stringify(Object.keys(json.AlgorithmPerformance)) === JSON.stringify(['ProofOfWork']),
    'overview: JSON export respects the selected algorithm');
  check(Object.values(json.NodeStats).length > 0 && Object.values(json.NodeStats).every(node => node.TotalUptime === null && node.EfficiencyScore === null),
    'overview: JSON preserves unmeasured physical uptime and efficiency as null');
  const csv = await download('csv');
  check(csv.startsWith('DataBasis,') && csv.includes(basis), 'overview: CSV export includes the interpretation and measurement limits');
  check(csv.split(/\r?\n/).includes(`TotalSimulations,${json.TotalSimulations}`)
    && csv.split(/\r?\n/).includes(`TotalBlocks,${json.TotalBlocks}`), 'overview: CSV totals match the filtered JSON export');
  await page.screenshot({ path: path.join(OUT, 'overview-analytics-filtered.png'), fullPage: true });

  await page.getByLabel('Run start from (UTC)', { exact: true }).fill('2098-01-01T00:00');
  await page.getByLabel('Run start through (UTC)', { exact: true }).fill('2098-01-02T00:00');
  await page.getByRole('button', { name: 'Apply Filters', exact: true }).click();
  await page.waitForFunction(() => [...document.querySelectorAll('.stats-card')]
    .find(card => card.textContent.includes('Total Simulations'))?.querySelector('.stats-value')?.textContent.trim() === '0');
  check(await algorithmTable().count() === 0 && await nodeTable().count() === 0, 'overview: an empty cohort removes previous algorithm and node rows');
  for (const message of ['No winners yet — run a simulation.', 'No algorithm data yet.', 'No trend data yet.']) {
    await page.getByText(message, { exact: true }).waitFor();
    check(true, `overview: empty cohort clears chart and shows ${message}`);
  }
  check(await page.locator('.chart-card .mud-chart').count() === 0, 'overview: no chart from the previous cohort survives the empty filter');
  await page.screenshot({ path: path.join(OUT, 'overview-analytics-empty.png'), fullPage: true });
  check(!await page.locator('#blazor-error-ui').isVisible() && await page.locator('.analytics-container .alert-danger').count() === 0,
    'overview: filtering and both exports leave no visible application error');
  check(errors.length === 0, `overview: no browser errors: ${errors.join(' | ')}`);
} catch (error) {
  failed = error.message;
  await page.screenshot({ path: path.join(OUT, 'overview-analytics-failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally {
  await fs.writeFile(path.join(OUT, 'overview-analytics-report.json'), JSON.stringify({ base: BASE, at: new Date().toISOString(), fixtureIds, checks, errors, failed }, null, 2));
  await browser.close();
}
