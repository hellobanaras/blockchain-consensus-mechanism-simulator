import fs from 'node:fs';
import path from 'node:path';
import { launch, session, BASE, OUT } from './lib.mjs';

const routes = [
  ['/', 'Consensus Lab', '.mud-main-content .mud-grid'],
  ['/simulations', 'Consensus Simulations', '.mud-main-content .mud-paper'],
  ['/nodes', 'Simulation nodes', '#nodes-run:enabled'],
  ['/blocks', 'Block Explorer', '.mud-main-content .card'],
  ['/analytics-v3', 'Analytics Dashboard', '.filters-section, .analytics-container h3.text-muted'],
  ['/specialized-analytics', 'Protocol observations', '.mud-main-content .mud-paper'],
  ['/performance-baselines', 'Reproducible benchmark evidence', '.mud-main-content table tbody tr'],
  ['/finality-health', 'Finality & observed failures', '.mud-main-content .mud-paper'],
  ['/statistics', 'Statistics Dashboard', '.mud-main-content .card'],
  ['/suitability', 'Compare protocol trade-offs', '.mud-main-content table tbody tr'],
  ['/learn/evaluate', 'Check what changed', '.eval-item'],
  ['/learn', 'Make blockchain', '.hub-module'],
  ['/labs', 'Labs', '.lh-card'],
  ['/compare', 'Compare protocols', '.cp-setup'],
  ['/playground', 'Playground', '.pg-measured[aria-busy="false"]']
];
const only = process.argv.find(a => a.startsWith('--only='))?.slice(7).split(',');
const selected = only ? routes.filter(([route]) => only.includes(route)) : routes;
const failures = [];
const results = [];
const check = (ok, message) => { if (!ok) failures.push(message); console.log(`${ok ? 'ok  ' : 'FAIL'} ${message}`); };
const browser = await launch();
const { page, errors } = await session(browser, { width: 1440, height: 1000 });
page.setDefaultTimeout(15000);

async function confirmHydration() {
  for (let attempt = 0; attempt < 3; attempt++) {
    await page.getByRole('button', { name: 'Toggle dark mode', exact: true }).click();
    try {
      await page.waitForFunction(() => localStorage.getItem('consensus.theme.dark') === 'true', null, { timeout: 1800 });
      await page.getByRole('button', { name: 'Toggle dark mode', exact: true }).click();
      await page.waitForFunction(() => localStorage.getItem('consensus.theme.dark') === 'false');
      return true;
    } catch {
      if (await page.locator('#blazor-error-ui').isVisible()) return false;
    }
  }
  return false;
}

async function checkRecordedNodes() {
  const choices = await page.locator('#nodes-run option').evaluateAll(options => options.map(option => option.value));
  check(choices.length > 0, 'nodes: recorded simulation choices exist');
  for (const id of choices.slice(0, 2)) {
    await page.locator('#nodes-run').selectOption(id);
    await page.waitForSelector(`#nodes-run:enabled`);
    await page.waitForSelector(`a[href="/simulation/${id}"]`);
    const stored = await page.evaluate(async id => {
      const response = await fetch(`/api/simulations/${id}`);
      if (!response.ok) throw new Error(`Stored simulation HTTP ${response.status}`);
      return response.json();
    }, id);
    check(await page.locator(`a[href="/watch/${id}"]`).count() === 1, `nodes: ${id} opens its own controls and theatre`);
    const names = await page.locator('.mud-main-content table tbody tr td:first-child').allTextContents();
    const cleanNames = names.map(name => name.trim());
    check(stored.nodeCount > 0 && names.length === stored.nodeCount && cleanNames.every(Boolean) && new Set(cleanNames).size === names.length,
      `nodes: ${names.length} distinct named nodes match the persisted selected simulation's configured count`);
  }
}

async function checkRapidSimulationNavigation() {
  let pendingCountLoads = 0;
  await page.getByRole('link', { name: 'Learning Hub', exact: true }).click();
  await page.locator('.hub-module').first().waitFor();
  for (let iteration = 1; iteration <= 3; iteration++) {
    await page.getByRole('link', { name: 'Simulations', exact: true }).click();
    await page.getByRole('heading', { name: 'Consensus Simulations', exact: true }).waitFor();
    if (await page.locator('.simulation-list').getAttribute('aria-busy') === 'true') pendingCountLoads++;
    await page.getByRole('link', { name: 'Learning Hub', exact: true }).click();
    await page.locator('.hub-module').first().waitFor();
    check(!await page.locator('#blazor-error-ui').isVisible(), `simulations: rapid leave ${iteration}/3 keeps the circuit usable`);
  }
  await page.getByRole('link', { name: 'Simulations', exact: true }).click();
  await page.locator('.simulation-list[aria-busy="false"]').waitFor({ timeout: 30000 });
  await page.locator('.mud-main-content table tbody tr').first().waitFor({ timeout: 30000 });
  check(await page.locator('.mud-main-content table tbody tr').count() > 0, 'simulations: returning after rapid navigation restores recorded rows and counts');
  await page.getByRole('button', { name: 'New Simulation', exact: true }).click();
  await page.getByRole('heading', { name: 'Create New Simulation', exact: true }).waitFor();
  await page.getByRole('button', { name: 'Cancel', exact: true }).click();
  await page.getByRole('heading', { name: 'Create New Simulation', exact: true }).waitFor({ state: 'hidden' });
  check(!await page.locator('#blazor-error-ui').isVisible(), 'simulations: creation dialog opens and cancels after rapid navigation');
  console.log(`simulations: ${pendingCountLoads}/3 departures occurred before count rows finished rendering`);
  return { iterations: 3, pendingCountLoads };
}

async function checkBlockFilters() {
  const cards = page.locator('.mud-main-content .card.mb-3');
  await cards.first().waitFor();
  const firstNumber = (await cards.first().locator('h6').innerText()).match(/Block #(\d+)/)?.[1];
  const firstHash = (await cards.first().locator('code').first().innerText()).replace(/\.\.\.$/, '');
  check(Boolean(firstNumber && firstHash), 'blocks: populated stored block list has a number and hash');
  const search = page.getByPlaceholder('Search by block hash, number, or proposer name...');
  await search.fill('qa-no-such-block-6a460ce1');
  await search.press('Enter');
  await page.getByRole('heading', { name: 'No Blocks Found', exact: true }).waitFor();
  check(await cards.count() === 0, 'blocks: unmatched search actually filters the result list');
  await search.fill(firstHash);
  await search.press('Enter');
  await page.waitForFunction(hash => {
    const cards = [...document.querySelectorAll('.mud-main-content .card.mb-3')];
    return cards.length > 0 && cards.every(card => card.querySelector('code')?.textContent.startsWith(hash));
  }, firstHash);
  check(true, 'blocks: hash search restores only matching records');
  await page.getByRole('button', { name: 'Clear All', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('input[placeholder^="Search by block hash"]')?.value
    && document.querySelectorAll('.mud-main-content .card.mb-3').length > 0);
  await page.getByRole('button', { name: 'Advanced', exact: true }).click();
  await page.getByLabel('Minimum block number', { exact: true }).fill(firstNumber);
  await page.getByLabel('Maximum block number', { exact: true }).fill(firstNumber);
  await page.getByRole('button', { name: 'Apply Filters', exact: true }).click();
  await page.waitForFunction(number => {
    const headings = [...document.querySelectorAll('.mud-main-content .card.mb-3 h6')];
    return headings.length > 0 && headings.every(heading => heading.textContent.match(/Block #(\d+)/)?.[1] === number);
  }, firstNumber);
  check(true, 'blocks: inclusive block-number range filters every displayed result');
  const loadMore = page.getByRole('button', { name: 'Load More Blocks', exact: true });
  if (await loadMore.count()) {
    const previousCount = await cards.count();
    await loadMore.click();
    await page.waitForFunction(count => document.querySelectorAll('.mud-main-content .card.mb-3').length > count, previousCount);
    check((await cards.locator('h6').allTextContents()).every(text => text.match(/Block #(\d+)/)?.[1] === firstNumber),
      'blocks: loading the next page preserves the active block range');
  }
  await page.getByRole('button', { name: 'Clear All', exact: true }).click();
  await page.getByLabel('Block status', { exact: true }).selectOption('invalid');
  await page.getByRole('button', { name: 'Apply Filters', exact: true }).click();
  await page.waitForFunction(() => {
    const badges = [...document.querySelectorAll('.mud-main-content .card.mb-3 h6 .badge')];
    const empty = [...document.querySelectorAll('h4')].some(el => el.textContent === 'No Blocks Found');
    return empty || (badges.length > 0 && badges.every(badge => badge.textContent.trim() === 'Invalid'));
  });
  check(true, 'blocks: invalid-only filter excludes every valid block');
  await page.getByLabel('Block status', { exact: true }).selectOption('valid');
  await page.getByRole('button', { name: 'Apply Filters', exact: true }).click();
  await page.waitForFunction(() => {
    const badges = [...document.querySelectorAll('.mud-main-content .card.mb-3 h6 .badge')];
    return badges.length > 0 && badges.every(badge => badge.textContent.trim() === 'Valid');
  });
  check(true, 'blocks: valid-only filter restores valid recorded blocks');
  await cards.first().getByRole('button', { name: 'Transactions', exact: true }).click();
  await page.waitForURL(/\/blocks\/[\da-f-]+#transactions$/);
  await page.locator('#transactions').waitFor();
  check((await page.locator('#transactions').innerText()).includes('modeled transactions'),
    'blocks: Transactions opens the actual block detail with the modeled-count limitation');
}

try {
  for (const [route, heading, representative] of selected) {
    const errorStart = errors.length;
    const result = { route, status: null, hydrated: false, contentLength: 0, visibleErrors: [], errors: [] };
    try {
      await page.evaluate(() => localStorage.setItem('consensus.theme.dark', 'false'));
      const response = await page.goto(`${BASE}${route}`, { waitUntil: 'domcontentloaded' });
      result.status = response?.status() ?? null;
      check(response?.ok() === true, `${route}: document responds successfully (${result.status})`);
      await page.locator('.mud-main-content').getByRole('heading').filter({ hasText: heading }).first().waitFor();
      await page.locator(representative).first().waitFor();
      await page.waitForFunction(() => ![...document.querySelectorAll('.mud-main-content .spinner-border, .mud-main-content .loading-container')].some(el => el.getClientRects().length > 0));
      result.hydrated = await confirmHydration();
      check(result.hydrated, `${route}: interactive server handler and browser persistence respond`);
      await page.locator(representative).first().waitFor();
      await page.waitForFunction(() => ![...document.querySelectorAll('.mud-main-content .spinner-border, .mud-main-content .loading-container')].some(el => el.getClientRects().length > 0));
      result.contentLength = (await page.locator('.mud-main-content').innerText()).trim().length;
      check(result.contentLength > 150, `${route}: meaningful content after hydration (${result.contentLength} characters)`);
      check(!await page.locator('#blazor-error-ui').isVisible(), `${route}: no visible Blazor error banner`);
      result.visibleErrors = await page.locator('.mud-main-content .alert-danger:visible, .mud-main-content .mud-alert-filled-error:visible, .mud-main-content .mud-alert-outlined-error:visible').allTextContents();
      check(result.visibleErrors.length === 0, `${route}: no visible data-load error${result.visibleErrors.length ? `: ${result.visibleErrors.join(' | ')}` : ''}`);
      if (route === '/simulations') result.rapidNavigation = await checkRapidSimulationNavigation();
      if (route === '/nodes') await checkRecordedNodes();
      if (route === '/blocks') await checkBlockFilters();
      if (route === '/suitability') {
        check(await page.locator('a[href="/experiments/S1/summary.csv"]').count() === 1, 'suitability: default preset cites S1 evidence');
        check(await page.locator('.mud-main-content table').first().locator('tbody tr').count() === 5, 'suitability: all five protocols have visible results');
        await page.locator('.mud-select div.mud-input-slot[tabindex="0"]').first().click();
        await page.getByText('FL workload: consensus comparison', { exact: true }).click();
        await page.waitForSelector('a[href="/experiments/S7/summary.csv"]');
        check(await page.locator('a[href="/experiments/S7/runs.csv"]').count() === 1, 'suitability: FL preset switches to S7 per-seed evidence');
        const normalized = await page.locator('.mud-main-content table').first().locator('tbody tr').evaluateAll(rows => rows.map(row => row.lastElementChild.textContent.trim()));
        check(normalized.length === 3 && normalized.every(value => value === 'Unavailable'), 'suitability: missing FL axis is unavailable for all three S7 candidates, never scored as zero');
        const flInputs = page.locator('.mud-main-content table').nth(1).locator('tbody tr').filter({ hasText: 'Measured FL coordination' });
        const cells = await flInputs.locator('td').allTextContents();
        check(cells.length === normalized.length + 2 && cells.slice(2).every(value => value.trim() === 'Unavailable'), 'suitability: raw FL values are explicitly unavailable');
        check(cells[1]?.replace(/\s/g, '').startsWith('0.0'), 'suitability: missing FL input has zero effective scoring weight');
        check((await page.locator('.mud-main-content').innerText()).includes('FL suitability remains unvalidated'), 'suitability: the FL evidence limitation is visible');
        await page.screenshot({ path: path.join(OUT, 'academy-suitability-s7.png'), fullPage: true });
      }
      result.errors = errors.slice(errorStart);
      check(result.errors.length === 0, `${route}: no console/runtime errors${result.errors.length ? `: ${result.errors.join(' | ')}` : ''}`);
    } catch (error) {
      result.errors = [...errors.slice(errorStart), error.message];
      check(false, `${route}: ${error.message.split('\n')[0]}`);
      await page.screenshot({ path: path.join(OUT, `route-failure-${route.replaceAll('/', '-') || 'home'}.png`), fullPage: true }).catch(() => {});
    }
    results.push(result);
  }
} finally {
  fs.writeFileSync(path.join(OUT, 'routes-report.json'), JSON.stringify({ base: BASE, at: new Date().toISOString(), results, failures }, null, 2));
  await browser.close();
}
console.log(`Route smoke: ${results.length} pages; ${failures.length} failure(s). This checks rendering and interaction, not the scientific validity of every displayed metric.`);
if (failures.length) process.exit(1);
