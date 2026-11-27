// L0 "Build a hash chain": walked end to end without signing in. Checks the avalanche count,
// mining (nonce climbs, hash meets the target), the chain links (each Prev is the previous
// hash), the tamper cascade across all three blocks, re-mining, the score and saved progress,
// and free play at a harder target. The tamper prediction is wrong on purpose. Exits 1 on any
// failure.
import path from 'node:path';
import { launch, BASE, OUT } from './lib.mjs';

const width = Number(process.env.QA_WIDTH ?? 1440);
const dark = process.env.QA_DARK === '1';
const reduced = process.env.QA_REDUCED === '1';
const suffix = `${dark ? '-dark' : ''}${reduced ? '-reduced' : ''}`;

const failures = [];
const check = (ok, what) => { if (!ok) failures.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const shot = (page, name) => page.screenshot({ path: path.join(OUT, `hash-chain-${name}${suffix}.png`) });

const browser = await launch();
const ctx = await browser.newContext({ viewport: { width, height: 900 }, reducedMotion: reduced ? 'reduce' : 'no-preference' });
const page = await ctx.newPage();
const errors = [];
page.on('pageerror', e => errors.push(e.message));
page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });

const chain = () => page.evaluate(() => [...document.querySelectorAll('.hc-block')].map(b => ({
  data: b.querySelector('.hc-input').value,
  editable: !b.querySelector('.hc-input').disabled,
  nonce: Number(b.querySelector('.hc-nonce').innerText.replace(/\D/g, '')),
  prev: b.querySelector('.hc-prev').innerText.replace(/\s+/g, ''),
  hash: b.querySelector('.hc-hex:not(.hc-prev)').innerText.replace(/\s+/g, ''),
  overflow: [...b.querySelectorAll('.hc-row')].some(r => r.scrollWidth > r.closest('.hc-field').clientWidth + 0.5),
  state: b.querySelector('.hc-state')?.innerText.trim().toLowerCase() ?? null,
  css: b.className
})));
const coach = () => page.evaluate(() => {
  const c = document.querySelector('.lab-coach');
  const text = s => c.querySelector(s)?.innerText.replace(/\s+/g, ' ').trim() ?? null;
  return { type: c.dataset.type, kicker: text('.lc-kicker'), explain: text('.lc-explain'), verdict: text('.lc-verdict'), body: text('.lc-body') };
});
const next = async label => {
  const before = (await coach()).kicker;
  await page.locator('.lab-coach .lc-actions button', { hasText: label }).click();
  await page.waitForFunction(k => document.querySelector('.lab-coach .lc-kicker')?.innerText.replace(/\s+/g, ' ').trim() !== k, before);
};
const answer = async (option, label) => {
  await page.locator('.lab-coach .lc-option').nth(option).click();
  if (label === 'Lock in my prediction') return next(label);
  await page.locator('.lab-coach .lc-actions button', { hasText: label }).click();
  await page.waitForSelector('.lab-coach .lc-verdict');
};
const mine = async n => {
  await page.locator('.hc-block').nth(n).locator('.hc-foot button').click();
  await page.waitForSelector('.hc-block.mining', { timeout: 10000 });
  await page.waitForSelector('.hc-block.mining', { state: 'detached', timeout: 20000 });
};
const linked = c => c.every((b, i) => b.prev === (i === 0 ? '0'.repeat(64) : c[i - 1].hash));

await page.goto(`${BASE}/labs`, { waitUntil: 'domcontentloaded' });
await page.evaluate(d => { localStorage.setItem('consensus.theme.dark', String(d)); localStorage.removeItem('consensus.labs'); }, dark);
await page.goto(`${BASE}/labs/hash-chain`, { waitUntil: 'domcontentloaded' });
await page.waitForSelector('.lab-intro', { timeout: 30000 });
check(new URL(page.url()).pathname === '/labs/hash-chain', 'opens without signing in');
await shot(page, 'intro');
await page.getByRole('button', { name: 'Start the lab' }).click();
await page.waitForSelector('.hc-block');

let c = await chain();
check(c.length === 1 && c[0].editable && c[0].state === null && /^[0-9a-f]{64}$/.test(c[0].hash), 'step 1 shows one editable block with a 64-character hash');
const original = c[0].hash;
await page.locator('.hc-block .hc-input').first().press('End');
await page.locator('.hc-block .hc-input').first().pressSequentially('0');
await page.waitForSelector('.lab-coach .lc-explain');
c = await chain();
const changed = [...original].filter((ch, i) => ch !== c[0].hash[i]).length;
const said = Number((await coach()).explain.match(/changed (\d+) of the 64/)?.[1]);
check(said === changed && changed > 40, `one character changed ${changed} of 64 hash characters (coach says ${said})`);
check(await page.locator('.hc-hex [class*="chg-"]').count() === changed, 'the changed characters are highlighted');
await shot(page, 'fingerprint');
await next('Continue');

c = await chain();
check(c[0].data === 'Alice pays Bob 5' && c[0].state === 'invalid' && !c[0].editable, 'p-tries: block 1 restored, shown invalid against the 000 target');
await answer(1, 'Lock in my prediction');

await page.locator('.hc-block').first().locator('.hc-foot button').click();
await page.waitForSelector('.hc-block.mining');
await page.waitForTimeout(500);
const sample = (await chain())[0].nonce;
await shot(page, 'mining');
await page.waitForSelector('.hc-block.mining', { state: 'detached', timeout: 20000 });
c = await chain();
let k = await coach();
check(sample > 0 && sample < c[0].nonce, `mining replays the search (nonce ${sample} mid-way, found ${c[0].nonce})`);
check(c[0].hash.startsWith('000') && c[0].state === 'valid', `mined block 1: ${c[0].hash.slice(0, 12)}…`);
check(k.explain?.includes(`Found nonce ${c[0].nonce.toLocaleString('en-US')} after ${(c[0].nonce + 1).toLocaleString('en-US')} tries`), `mine: "${k.explain?.slice(0, 60)}"`);
check(k.verdict?.startsWith('Your prediction held.'), `mine: reveal "${k.verdict?.slice(0, 40)}"`);
await page.waitForTimeout(900);
await shot(page, 'mined');
await next('Continue');

await page.waitForFunction(() => document.querySelectorAll('.hc-block').length === 3);
c = await chain();
check(c[1].state === 'invalid' && c[2].state === 'invalid' && linked(c), 'link: blocks 2 and 3 appear unmined, each Prev is the previous hash');
check(c.every(b => !b.overflow) && await page.locator('.hc-row').count() === 12, `link: every hash fits its card in two rows of 32 at ${width}px`);
check(await page.locator('.hc-link.ok').count() === 1 && await page.locator('.hc-link.broken').count() === 1, 'link: 1→2 holds, 2→3 broken until block 2 is mined');
await mine(1);
await mine(2);
c = await chain();
k = await coach();
check(c.every(b => b.state === 'valid') && linked(c) && await page.locator('.hc-link.ok').count() === 2, 'link: all three blocks mined and linked');
check(!!k.explain, `link: "${k.explain?.slice(0, 60)}"`);
await page.waitForTimeout(900);
await shot(page, 'linked');
await next('Continue');

await answer(0, 'Lock in my prediction');

c = await chain();
check(c[0].editable && !c[1].editable && !c[2].editable, 'tamper: only block 1 is editable');
await page.locator('.hc-block .hc-input').first().fill('Alice pays Bob 500');
await page.waitForSelector('.lab-coach .lc-explain');
const broke = await page.locator('.hc-block.broke').count();
await page.waitForTimeout(350);
await shot(page, 'tamper-cascade');
c = await chain();
k = await coach();
check(broke === 3 && c.every(b => b.state === 'invalid') && linked(c), `tamper: all three blocks break (${broke} flashed), prevs follow`);
check(await page.locator('.hc-link.broken').count() === 2, 'tamper: both links snap');
check(k.verdict?.startsWith('Not what you predicted.') && k.verdict.includes('Blocks 1, 2 and 3'), `tamper: reveal "${k.verdict?.slice(0, 90)}"`);
await page.waitForTimeout(1200);
await shot(page, 'tampered');
await next('Continue');

await mine(0);
await mine(1);
await mine(2);
c = await chain();
k = await coach();
const remined = Number(k.explain?.match(/took ([\d,]+) more tries/)?.[1].replace(/,/g, ''));
check(c.every(b => b.state === 'valid' && b.hash.startsWith('000')) && linked(c) && c[0].data === 'Alice pays Bob 500', 'remine: the tampered chain is valid again');
check(remined === c.reduce((s, b) => s + b.nonce + 1, 0), `remine: ${remined} tries reported, matching the three nonces`);
await next('Continue');

await answer(0, 'Check my answer');
check((await coach()).verdict?.startsWith('Correct.'), 'q-why: correct');
await next('Continue');
await answer(1, 'Check my answer');
check((await coach()).verdict?.startsWith('Correct.'), 'q-cost: correct');
await next('Finish the lab');

k = await coach();
check(k.type === 'done' && k.body?.includes('You got 3 of 4'), `done: "${k.body?.slice(0, 40)}"`);
await page.waitForFunction(() => {
  const saved = JSON.parse(localStorage.getItem('consensus.labs') ?? '{}')['hash-chain'];
  return saved?.score === 3 && saved?.of === 4;
}, null, { timeout: 10000 });
const saved = await page.evaluate(() => JSON.parse(localStorage.getItem('consensus.labs') ?? '{}')['hash-chain']);
check(saved?.score === 3 && saved?.of === 4, `progress saved ${JSON.stringify(saved)}`);
c = await chain();
check(c.every(b => b.editable), 'free play: every block is editable');

await page.locator('.hc-difficulty button', { hasText: '4' }).click();
await page.waitForFunction(() => document.querySelector('.hc-target code')?.innerText === '0000');
await mine(0);
c = await chain();
check(c[0].hash.startsWith('0000') && c[0].state === 'valid', `free play: four zeros mined (${c[0].nonce.toLocaleString('en-US')} tries)`);
await page.waitForTimeout(900);
await shot(page, 'done');

await page.goto(`${BASE}/labs`, { waitUntil: 'domcontentloaded' });
await page.waitForSelector('.lh-grid');
await page.waitForTimeout(800);
check(await page.locator('a[href="/labs/hash-chain"]').locator('xpath=ancestor::li').locator('.lh-done').count() === 1, '/labs marks the hash chain as done');

check(errors.length === 0, `console errors: ${errors.length ? errors.join(' | ') : 'none'}`);
await browser.close();
if (failures.length) {
  console.log(`\n${failures.length} failure(s)`);
  process.exit(1);
}
