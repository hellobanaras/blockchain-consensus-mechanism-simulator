// Playground: the lab bench. Policies come from the engine; every preset measures against its
// reference and shows what its claim names; form changes round-trip through the URL; the
// adversary respects the protocol's bound; pin, save, copy and Run live work. Exits 1 on any failure.
import path from 'node:path';
import { launch, session, open, stopRun, BASE, OUT, READY } from './lib.mjs';

const width = Number(process.env.QA_WIDTH ?? 1440);
const dark = process.env.QA_DARK === '1';

const failures = [];
const check = (ok, what) => { if (!ok) failures.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const shot = async (page, name) => {
  await page.waitForTimeout(400);
  await page.screenshot({ path: path.join(OUT, `playground-${name}${dark ? '-dark' : ''}${width !== 1440 ? `-${width}` : ''}.png`), fullPage: true });
};
const url = key => `/playground?setup=${encodeURIComponent(key)}`;
const keyOf = page => new URL(page.url()).searchParams.get('setup');
const settled = page => page.waitForFunction(() => {
  const bench = document.querySelector('.bench-page');
  const query = new URL(location.href).searchParams;
  // A changed URL precedes the server render. Wait for this exact request to finish;
  // the previous table may still be visible, with aria-busy=false, in the meantime.
  if (bench?.dataset.ready !== 'true' ||
      (bench.dataset.requestedSetup ?? '') !== (query.get('setup') ?? '') ||
      (bench.dataset.requestedReference ?? '') !== (query.get('vs') ?? '')) return false;
  const m = document.querySelector('.pg-measured');
  return (m && m.getAttribute('aria-busy') === 'false' && m.dataset.setup === bench.dataset.setup) || document.querySelector('.pg-errors');
}, null, { timeout: 30000 });
const go = async (page, key) => {
  await page.goto(`${BASE}${url(key)}`, { waitUntil: 'domcontentloaded' });
  await settled(page);
};
const until = (page, test) => page.waitForURL(u => test(new URL(u).searchParams.get('setup') ?? '', new URL(u).searchParams.get('vs')), { timeout: 15000 });
const table = page => page.evaluate(() => Object.fromEntries([...document.querySelectorAll('.pg-table tbody tr:not(.pg-group)')].map(tr => {
  const cells = [...tr.children].map(c => c.textContent.trim());
  return [cells[0], { mine: cells[1], ref: cells[2], change: cells[3], tone: tr.children[3]?.dataset.tone ?? null }];
})));
const num = s => Number.parseFloat(String(s).replace(/[^\d.−-]/g, '').replace('−', '-'));
const setNumber = async (page, selector, value) => {
  await page.fill(selector, String(value));
  await page.press(selector, 'Tab');
};

const browser = await launch();

// Anyone can use the bench; only operators can start a persisted live run.
{
  const ctx = await browser.newContext({ viewport: { width, height: 1000 } });
  const page = await ctx.newPage();
  const res = await page.goto(`${BASE}/playground`, { waitUntil: 'domcontentloaded' });
  await settled(page);
  check(res.ok() && new URL(page.url()).pathname === '/playground', 'a signed-out visitor can open the Playground');
  check(await page.isVisible('.pg-signin') && !(await page.isVisible('.pg-run')), 'a visitor is offered sign-in instead of Run live');
  await ctx.close();
}

const { ctx, page, errors } = await session(browser, { width, height: 1000, dark });
await ctx.grantPermissions(['clipboard-read', 'clipboard-write'], { origin: BASE });

await open(page, '/playground');
await settled(page);
const protocols = await page.$$eval('.pg-protocol', bs => bs.map(b => [b.querySelector('strong').textContent, b.getAttribute('aria-pressed')]));
check(protocols.map(p => p[0]).join() === 'PBFT,PoW,PoS,DPoS,PoET' && protocols[0][1] === 'true', `five protocols, PBFT selected by default (${protocols.map(p => p.join(':'))})`);
check(await page.textContent('.pg-reference') === 'This is the control run: no adversary, no fault and default policies. Change something to measure its effect.',
  'the defaults are their own control run');
check((await page.$$('.pg-table thead th')).length === 2, 'a control run shows one column of measurements');
check(await page.evaluate(READY), 'the theatre replays the measured run');

const expected = {
  PBFT: ['View-change timeout', 'View changes per batch'],
  PoW: ['Puzzle difficulty', 'Retarget window', 'Confirmations', 'Attacker gives up when behind by'],
  PoS: ['Slots per epoch', 'Justification threshold', 'Issuance per slot', 'Slashing penalty'],
  DPoS: ['Elected producers (K)', 'Election every', 'Approvals per voter', "Voter reaction to a missed slot"],
  PoET: ['Compromised timer multiplier', 'z-test threshold', 'z-test minimum wins', 'z-test minimum sample', 'z-test window', 'Confirmations']
};
const intervals = { PBFT: 'Request interval', PoW: 'Target block interval', PoS: 'Slot length', DPoS: 'Slot length', PoET: 'Target block interval' };
for (const [protocol, labels] of Object.entries(expected)) {
  await page.click(`.pg-protocol:has(strong:text-is("${protocol}"))`);
  await until(page, k => k.startsWith(`${protocol}~`));
  await settled(page);
  const seen = await page.$$eval('.pg-policy-head > span', s => s.map(x => x.textContent));
  const interval = await page.textContent('.pg-setup fieldset:first-of-type .pg-field:nth-child(4) .pg-label');
  check(seen.join('|') === labels.join('|') && interval === intervals[protocol],
    `${protocol} shows its own policies and calls the interval "${interval}" (${seen.join(', ')})`);
}

await page.click('.pg-protocol:has(strong:text-is("PBFT"))');
await until(page, k => k.startsWith('PBFT~'));
await settled(page);
const presets = await page.$$eval('.pg-preset strong', s => s.map(x => x.textContent));
check(presets.join('|') === 'Two lying replicas|One liar too many|An impatient view timer', `PBFT offers its three experiments (${presets})`);

await page.click('.pg-preset:has-text("An impatient view timer")');
await until(page, k => k.includes('viewTimeoutMs=100'));
await settled(page);
await page.waitForFunction(READY, null, { timeout: 30000 });
let rows = await table(page);
check(await page.isVisible('.pg-lookfor') && (await page.textContent('.pg-lookfor')).includes('The view timer fires before a commit'), 'the preset says what to look for');
check(await page.getAttribute('.pg-preset:has-text("An impatient view timer")', 'aria-pressed') === 'true', 'the loaded preset is marked');
check((await page.$$('.pg-table thead th')).length === 4, 'a changed run is measured next to its reference');
check(num(rows['View changes'].mine) > 0 && rows['View changes'].ref === '0' && rows['View changes'].tone === 'worse',
  `view changes on a healthy network: ${rows['View changes'].mine} vs ${rows['View changes'].ref}, marked worse`);
check(rows['Messages per block'].tone === 'worse' && rows['Messages per block'].change.startsWith('+'), `messages per block rise (${rows['Messages per block'].change})`);
check(rows['Safety violations'].mine === '0', 'safety holds');
check(/^Reference: the control run, which has View-change timeout \d+ ms \(the default\)\.$/.test(await page.textContent('.pg-reference')),
  `the reference line names the one difference (${await page.textContent('.pg-reference')})`);
const header = await page.evaluate(async key => (await (await fetch(`/playground/traces/${encodeURIComponent(key)}?from=1&count=1`)).json()).header, keyOf(page));
check(header.policies.find(p => p.key === 'viewTimeoutMs')?.value === 100, 'the replayed trace ran with the overridden timeout');
await shot(page, 'pbft-impatient');

const views = 'input[type=number][aria-label="View changes per batch"]';
await setNumber(page, views, 2);
await until(page, k => k.includes('maxViewChanges=2') && k.includes('viewTimeoutMs=100'));
await settled(page);
check(await page.isVisible('.pg-policy[data-changed="true"] .pg-link:has-text("Reset to 4")'), 'an overridden policy offers a reset to its default');
check(!(await page.isVisible('.pg-lookfor')), 'a modified preset no longer claims the preset\'s outcome');
await page.click('.pg-link:has-text("Reset to 4")');
await until(page, k => !k.includes('maxViewChanges') && k.includes('viewTimeoutMs=100'));
await settled(page);
check(true, 'reset removes the override from the setup');
await setNumber(page, views, 4);
await settled(page);
check(!keyOf(page).includes('maxViewChanges'), 'typing a policy\'s default keeps it out of the key');

await page.goto(`${BASE}/playground`, { waitUntil: 'domcontentloaded' });
await settled(page);
await setNumber(page, '.pg-setup >> input >> nth=0', 10);
await until(page, k => k.includes('~n10~'));
await settled(page);
await page.waitForFunction(() => document.querySelectorAll('.theatre .st-node').length === 10, null, { timeout: 30000 }).catch(() => {});
check(await page.$$eval('.theatre .st-node', n => n.length) === 10, 'the theatre rebuilds with the new node count');
const byz = '.pg-setup fieldset:nth-of-type(2) input[type=number]';
check(await page.getAttribute(byz, 'max') === '3', 'PBFT with 10 replicas allows f = 3 Byzantine replicas');
await setNumber(page, byz, 5);
await until(page, k => k.includes('~y3-silent~'));
await settled(page);
check(true, 'asking for more than f clamps to f without lab mode');
await page.check('.pg-check input');
await until(page, k => k.endsWith('~lab'));
await settled(page);
check(await page.getAttribute(byz, 'max') === '9', 'lab mode lifts the bound to n - 1');
await setNumber(page, byz, 5);
await until(page, k => k.includes('~y5-silent~') && k.endsWith('~lab'));
await settled(page);
rows = await table(page);
check(rows['Final height'].mine === '0' && rows['Rounds that added a block'].mine === '0 %', `five silent replicas of ten halt PBFT (final height ${rows['Final height'].mine})`);
await page.uncheck('.pg-check input');
await until(page, k => k.includes('~y3-silent~') && !k.endsWith('~lab'));
await settled(page);
check(true, 'leaving lab mode pulls the adversary back within the bound');

await go(page, 'PBFT~n7~FullMesh~l50~b1000~s7~r40~y3-silent~healthy');
check(await page.isVisible('.pg-errors') && /tolerates f = .*= 2/.test(await page.textContent('.pg-errors')), 'a URL beyond the bound explains why it cannot run');

await go(page, 'PoW~n6~FullMesh~l80~b1000~s12~r80~y1-privateChain-55~healthy');
await page.waitForFunction(READY, null, { timeout: 30000 });
rows = await table(page);
check(await page.isVisible('.pg-lookfor') && num(rows['Settled blocks reverted'].mine) > 0 && rows['Settled blocks reverted'].ref === '0',
  `the 55 % attacker reverts settled blocks (${rows['Settled blocks reverted'].mine} vs ${rows['Settled blocks reverted'].ref})`);
check(await page.inputValue('.pg-setup fieldset:nth-of-type(2) .pg-unit input') === '55', 'the attacker\'s hash power shows in its field');
await shot(page, 'pow-majority');

await go(page, 'PoW~n6~FullMesh~l80~b1000~s12~r80~y1-privateChain-25~healthy');
rows = await table(page);
check(rows['Settled blocks reverted'].mine === '0', 'the 25 % attacker reverts nothing on its seed');
await setNumber(page, '#pg-seed', 2);
await until(page, k => k.includes('~s2~'));
await settled(page);
rows = await table(page);
check((await page.textContent('.pg-lookfor .pg-note')).includes('Written for seed 12'), 'a re-seeded preset says which seed its claim was written for');
check(num(rows['Settled blocks reverted'].mine) > 0, `on seed 2 the lucky attacker reverts settled blocks (${rows['Settled blocks reverted'].mine})`);

await go(page, 'PoW~n8~FullMesh~l250~b500~s7~r40~y0~healthy');
check(/^Reference: the experiment's reference, which has a 2(?:\.0)? s interval\.$/.test(await page.textContent('.pg-reference')), `a preset can bring its own reference (${await page.textContent('.pg-reference')})`);
rows = await table(page);
check(rows['Orphaned blocks'].tone === 'worse', `fast blocks orphan more (${rows['Orphaned blocks'].mine} vs ${rows['Orphaned blocks'].ref})`);

const claims = [
  ['PBFT~n7~FullMesh~l50~b1000~s1~r40~y2-equivocate~healthy', 'Safety violations', (r, all) => r.mine === '0' && num(all.Equivocations?.mine) > 0],
  ['PBFT~n4~FullMesh~l50~b1000~s7~r40~y2-equivocate~healthy~lab', 'Safety violations', r => num(r.mine) > 0],
  ['PoS~n7~FullMesh~l50~b1000~s7~r40~y1-equivocate~healthy', 'Validators slashed', r => num(r.mine) > 0],
  ['PoS~n7~FullMesh~l50~b1000~s7~r40~y0~crash-f1', 'Time to finality, 95th percentile', r => r.tone === 'worse'],
  ['PoS~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~slotsPerEpoch=2', 'Time to finality, median', r => r.tone === 'better'],
  ['DPoS~n12~FullMesh~l50~b1000~s7~r40~y1-skip~healthy', 'Faulty producer voted out', r => r.mine.startsWith('round')],
  ['DPoS~n12~FullMesh~l50~b1000~s7~r40~y1-doubleSign~healthy', 'Faulty producer voted out', r => r.mine.startsWith('round')],
  ['DPoS~n12~FullMesh~l50~b1000~s7~r40~y0~healthy~witnessCount=3', 'Leader Gini', r => r.tone === 'worse'],
  ['PoET~n8~FullMesh~l50~b1000~s7~r40~y1-fastTimer~healthy', 'Cheater flagged by the z-test', r => r.mine.startsWith('round')],
  ['PoET~n8~FullMesh~l50~b1000~s7~r40~y1-fastTimer~healthy~cheatFactor=0.5', 'Cheater flagged by the z-test', r => r.mine === 'never']
];
for (const [key, metric, test] of claims) {
  await go(page, key);
  const ok = await page.isVisible('.pg-lookfor') && !(await page.isVisible('.pg-errors')) && (await page.$$('.pg-table thead th')).length === 4;
  rows = await table(page);
  check(ok && rows[metric] && test(rows[metric], rows), `${key.split('~')[0]} ${key.split('~').slice(7).join('~')}: ${metric} = ${rows[metric]?.mine} (reference ${rows[metric]?.ref})`);
}

await go(page, 'PoS~n7~FullMesh~l50~b1000~s7~r40~y1-equivocate~healthy');
await page.click('.pg-measured-head .pg-button:has-text("Pin this run")');
await page.waitForURL(u => new URL(u).searchParams.get('vs') === new URL(u).searchParams.get('setup'), { timeout: 10000 });
await settled(page);
check((await page.textContent('.pg-reference')).startsWith('This run is your pinned reference'), 'pinning makes the current run the reference');
await setNumber(page, '.pg-setup >> input >> nth=0', 10);
await until(page, (k, vs) => k.includes('~n10~') && vs?.includes('~n7~'));
await settled(page);
check((await page.textContent('.pg-reference')).startsWith('Reference: your pinned run, which has 7 nodes'), `changes are measured against the pinned run (${await page.textContent('.pg-reference')})`);
await page.click('.pg-measured-head .pg-button:has-text("Unpin")');
await page.waitForURL(u => !new URL(u).searchParams.has('vs'), { timeout: 10000 });
await settled(page);
check((await page.textContent('.pg-reference')).startsWith('Reference: the control run'), 'unpinning goes back to the control run');

await page.click('.pg-share .pg-button:has-text("Copy link")');
await page.waitForSelector('.pg-share .pg-button:has-text("Link copied")', { timeout: 5000 }).catch(() => {});
const copied = await page.evaluate(() => navigator.clipboard.readText()).catch(() => '');
check(copied === `${BASE}${url(keyOf(page))}`, `Copy link puts the setup's URL on the clipboard (${copied})`);

await page.fill('.pg-save input', 'Slashing on ten');
await page.click('.pg-save .pg-button');
await page.waitForSelector('.pg-saved-item:has-text("Slashing on ten")', { timeout: 5000 }).catch(() => {});
await page.goto(`${BASE}/playground`, { waitUntil: 'domcontentloaded' });
await settled(page);
await page.waitForSelector('.pg-saved-item:has-text("Slashing on ten")', { timeout: 5000 }).catch(() => {});
check(await page.isVisible('.pg-saved-item:has-text("Slashing on ten")'), 'a saved setup survives a reload');
await page.click('.pg-saved-item a:has-text("Slashing on ten")');
await until(page, k => k.startsWith('PoS~n10~'));
await settled(page);
check(true, 'a saved setup opens again');
await page.click('.pg-saved-item button[aria-label="Forget Slashing on ten"]');
await page.waitForTimeout(400);
check(!(await page.isVisible('.pg-saved-item')) && await page.evaluate(() => localStorage.getItem('consensus-lab.playground')) === '[]', 'Forget removes it');

await go(page, 'PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~viewTimeoutMs=100');
const layout = await page.evaluate(() => {
  const form = document.querySelector('.pg-setup').getBoundingClientRect();
  const results = document.querySelector('.pg-results').getBoundingClientRect();
  const wrap = document.querySelector('.pg-table-wrap');
  return {
    side: form.right <= results.left && Math.abs(form.top - results.top) < 2,
    page: document.scrollingElement.scrollWidth <= innerWidth,
    table: wrap.scrollWidth <= wrap.clientWidth + 1
  };
});
check(layout.side || width < 1100, 'the setup sits beside the results');
check(layout.page, 'nothing overflows the page sideways');
check(layout.table, 'the measured table fits its card');

await page.click('.pg-run');
await page.waitForURL(u => /\/simulation\/[0-9a-f-]{36}$/.test(new URL(u).pathname), { timeout: 20000 });
const id = new URL(page.url()).pathname.split('/').pop();
try {
  // URL changes precede Blazor's page replacement; the old bench also has a ready theatre.
  await page.waitForFunction(id => !document.querySelector('.bench-page') &&
    document.querySelector(`a[href="/present/${id}"]`) &&
    document.querySelector('.theatre')?.__theatre?.now()?.rounds > 0, id, { timeout: 30000 });
  const live = await page.evaluate(() => document.querySelector('.theatre').__theatre.now());
  check(live.rounds > 0, `Run live starts a persisted run and opens its live theatre (${id})`);
} finally {
  await stopRun(page, id);
}

check(errors.length === 0, `no console errors${errors.length ? `: ${errors.join(' | ')}` : ''}`);
await browser.close();
console.log(failures.length ? `\n${failures.length} FAILED` : '\nall passed');
process.exit(failures.length ? 1 : 0);
