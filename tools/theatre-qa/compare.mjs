// Compare: several compact theatres on one shared clock. Every theatre reads the same t; the
// metrics table follows the playhead; the crash-f+1 story (PBFT halts, PoW keeps going) shows
// in the table; keyboard, speed, setup changes and presenting work. Exits 1 on any failure.
import path from 'node:path';
import { launch, session, BASE, OUT } from './lib.mjs';

const width = Number(process.env.QA_WIDTH ?? 1440);
const dark = process.env.QA_DARK === '1';
const KEY = 'PBFT-PoW-PoS.n7.l50.b1000.s7.d20.crash-f1';

const failures = [];
const check = (ok, what) => { if (!ok) failures.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const shot = async (page, name, el = null) => {
  await page.waitForTimeout(300);
  const file = path.join(OUT, `compare-${name}${dark ? '-dark' : ''}${width !== 1440 ? `-${width}` : ''}.png`);
  if (el) await page.locator(el).screenshot({ path: file });
  else await page.screenshot({ path: file, fullPage: true });
};

const browser = await launch();
const { page, errors } = await session(browser, { width, height: 1000, dark });

const state = () => page.evaluate(() => document.querySelector('.cmp')?.__compare?.now() ?? null);
const ready = () => page.waitForFunction(() => document.querySelector('.cmp')?.__compare?.now()?.ready, null, { timeout: 30000 });
const seek = async t => {
  await page.evaluate(t => { const c = document.querySelector('.cmp').__compare; c.pause(); c.seek(t); }, t);
  await page.waitForFunction(t => document.querySelector('#cp-at')?.textContent.includes(`t = ${(t / 1000).toFixed(1).replace(/\.0$/, '')} s`), t, { timeout: 5000 })
    .catch(() => {});
};
const table = () => page.evaluate(() => Object.fromEntries([...document.querySelectorAll('.cp-table tbody tr')].map(tr => {
  const cells = [...tr.children].map(c => c.textContent.trim());
  return [cells[0], {
    status: cells[1], final: Number(cells[2]), since: cells[3], tps: cells[4], mpb: cells[7], gini: cells[8],
    orphans: Number(cells[9]), reorgs: Number(cells[10]), views: cells[11], missed: cells[12],
    reason: tr.querySelector('.cp-status')?.title ?? ''
  }];
})));

await page.goto(`${BASE}/compare?setup=${KEY}`, { waitUntil: 'domcontentloaded' });
await ready();
let s = await state();
check(s.theatres.length === 3 && s.theatres.map(x => x.protocol).join() === 'PBFT,PoW,PoS', `three compact theatres: ${s.theatres.map(x => x.protocol)}`);
const { cols, root } = await page.evaluate(() => ({
  cols: getComputedStyle(document.querySelector('.cmp-grid')).gridTemplateColumns.split(' ').length,
  root: document.querySelector('.cmp').clientWidth
}));
check(cols === Math.min(3, Math.floor((root + 12) / 312)), `grid has ${cols} columns in ${root}px at a ${width}px window`);
check(width < 1280 || cols === 3, 'three runs sit side by side from a 1280px window up');
check(s.end >= 20000, `the shared timeline covers the 20 s run (${s.end} ms)`);

const layout = await page.evaluate(() => {
  const th = document.querySelector('.theatre.compact');
  const names = document.querySelector('.cmp-lane-names').getBoundingClientRect();
  const track = document.querySelector('.cmp-track').getBoundingClientRect();
  const wrap = document.querySelector('.cp-table-wrap');
  return {
    node: th.querySelector('.st-node .body').getBoundingClientRect().width,
    labels: [...th.querySelectorAll('.st-node .label, .st-node .role')].every(x => getComputedStyle(x).display === 'none'),
    lanes: names.right <= track.left + 1 && Math.abs(names.top - track.top) < 4,
    table: wrap.scrollWidth <= wrap.clientWidth + 1,
    titles: [...document.querySelectorAll('.theatre.compact .th-title')].every(x => x.scrollWidth <= x.clientWidth + 1)
  };
});
check(layout.node >= 30, `compact nodes are drawn large enough to read (${layout.node.toFixed(0)} px across)`);
check(layout.labels, 'compact stages hide per-node name and role text');
check(layout.lanes, 'lane names sit beside their lanes');
check(layout.table || width < 1440, 'the metrics table fits without scrolling sideways');
check(layout.titles, 'every compact title fits on its line');

await page.waitForTimeout(1500);
s = await state();
check(!s.paused && s.t > 0, `plays by itself once visible (t = ${s.t?.toFixed(0)} ms)`);
check(s.theatres.every(x => x.t === s.t), `every theatre reads the shared t while playing (${s.theatres.map(x => x.t?.toFixed(1))})`);

await page.evaluate(() => document.querySelector('.cmp').__compare.pause());
const t1 = (await state()).t;
await page.waitForTimeout(500);
s = await state();
check(s.paused && s.t === t1 && s.theatres.every(x => x.t === t1 && x.paused), 'pause holds every theatre at the same instant');

await seek(2000);
check((await page.textContent('.cmp-fault')).includes('3 nodes down at 4 s'), 'fault pill announces the crash before it happens');
await seek(10000);
let rows = await table();
check(rows.PBFT?.status === 'halted' && /No quorum/.test(rows.PBFT.reason), `at 10 s PBFT is halted: ${rows.PBFT?.status} (${rows.PBFT?.reason})`);
check(rows.PoW?.status === 'making blocks', `at 10 s PoW keeps making blocks: ${rows.PoW?.status}`);
check((await page.textContent('.cmp-fault')).includes('until 9 s') === false && (await page.textContent('.cmp-fault')).includes('fault over'), 'fault pill reports the fault over at 10 s');
const pbftHalted = rows.PBFT.final;
const powAt10 = rows.PoW.final;
await seek(6000);
rows = await table();
check(rows.PBFT.final === pbftHalted, `PBFT final height frozen during the crash (${rows.PBFT.final} at 6 s, ${pbftHalted} at 10 s)`);
check(rows.PoW.final < powAt10, `PoW final height grows during the crash (${rows.PoW.final} → ${powAt10})`);
check(rows.PoS.final === 0, `PoS finalizes nothing while a third of the stake is down (${rows.PoS.final})`);
check((await page.textContent('.cmp-fault')).includes('until 9 s'), 'fault pill shows the fault active at 6 s');
check(rows.PBFT.status === 'halted', `PBFT shows halted inside the stalled round (${rows.PBFT.status})`);
await seek(4200);
rows = await table();
check(rows.PBFT.status === 'committing', `PBFT is not called halted before its view timers fire (${rows.PBFT.status} at 4.2 s)`);
await seek(6100);
rows = await table();
check(rows.PoS.status === 'making blocks' && rows.PoS.missed === '0', `a slot is not called missed before it is (${rows.PoS.status}, ${rows.PoS.missed} missed at 6.1 s)`);
await seek(6500);
rows = await table();
check(rows.PoS.status === 'missed slot' && /offline/.test(rows.PoS.reason), `a crashed PoS proposer leaves its slot empty (${rows.PoS.status}: ${rows.PoS.reason})`);
check(rows.PoS.missed === '1', `the missed-slot count rises with the status (${rows.PoS.missed})`);
await seek(12000);
rows = await table();
check(rows.PBFT.status === 'committing' && rows.PBFT.views === '0', `PBFT commits again under a new primary, with no completed view change (${rows.PBFT.status}, ${rows.PBFT.views})`);
await seek(16500);
rows = await table();
check(rows.PBFT.status === 'committing' && rows.PBFT.final > pbftHalted, `PBFT resumed after recovery (${rows.PBFT.status}, height ${rows.PBFT.final})`);
check(rows.PoS.final > 0, `PoS finalizes again after recovery (height ${rows.PoS.final})`);
await shot(page, 'crash-f1');

const blank = [];
for (const at of [1000, 3000, 6000, 9000, 12000, 15000, 19000, 20700]) {
  await page.evaluate(t => { const c = document.querySelector('.cmp').__compare; c.pause(); c.seek(t); }, at);
  await page.waitForTimeout(120);
  const empty = await page.evaluate(() => [...document.querySelectorAll('.theatre.compact')]
    .filter(th => !th.querySelector('.th-caption .text').textContent.trim() && th.querySelector('.th-caption .idle').hidden)
    .map(th => th.dataset.proto));
  if (empty.length) blank.push(`${at} ms: ${empty}`);
}
check(blank.length === 0, `every caption says something at every sampled moment${blank.length ? ` (blank: ${blank.join('; ')})` : ''}`);

const terms = await page.evaluate(() => ({
  notice: [...document.querySelectorAll('.cp-notice .term')].map(t => t.dataset.term),
  head: [...document.querySelectorAll('.cp-table thead .term')].map(t => t.dataset.term)
}));
check(['quorum', 'liveness'].every(id => terms.notice.includes(id)), `notice bullets link glossary terms (${terms.notice})`);
check(['throughput', 'finality', 'gini', 'view-change'].every(id => terms.head.includes(id)), `table headers link glossary terms (${terms.head})`);

await page.focus('.cmp');
await page.keyboard.press('Home');
check((await state()).t === 0, 'Home goes back to the start');
await page.keyboard.press('ArrowRight');
s = await state();
check(s.paused && s.t > 0, `→ steps to the next event in any run (t = ${s.t.toFixed(1)} ms)`);
await page.keyboard.press(' ');
await page.waitForTimeout(300);
check(!(await state()).paused, 'Space plays');
await page.keyboard.press(' ');
check((await state()).paused, 'Space pauses');
await page.keyboard.press(']');
check((await state()).userRate === 2, `] speeds up (${(await state()).userRate}×)`);
await page.click('.cmp .tp-speed button:has-text("0.5×")');
check((await state()).userRate === 0.5, 'speed chip sets 0.5×');
await page.keyboard.press('End');
s = await state();
check(s.t === s.end, 'End jumps to the end');

const lanes = await page.evaluate(() => [...document.querySelectorAll('.cmp-lane-names span')].map(x => x.textContent));
check(lanes.join() === 'PBFT,PoW,PoS', `transport has one lane per run (${lanes})`);
await seek(6000);
await shot(page, 'transport', '.cmp-transport');

await page.click('.cp-chip:has-text("DPoS")');
await page.selectOption('.cp-setup select >> nth=0', 'partition');
await page.click('.cp-run');
await page.waitForURL(u => u.search.includes('DPoS') && u.search.includes('partition'), { timeout: 10000 });
await page.waitForFunction(() => {
  const s = document.querySelector('.cmp')?.__compare?.now();
  return s?.ready && s.theatres.length === 4;
}, null, { timeout: 30000 }).catch(() => {});
s = await state();
check(s.theatres.map(x => x.protocol).join() === 'PBFT,PoW,PoS,DPoS', `Run rebuilds with the new setup (${s.theatres.map(x => x.protocol)})`);
const cols4 = await page.evaluate(() => getComputedStyle(document.querySelector('.cmp-grid')).gridTemplateColumns.split(' ').length);
check(cols4 === 2, `four runs sit in a 2 × 2 grid (${cols4} columns)`);
check((await page.textContent('.cp-scenario h2')) === 'Network partition', 'scenario heading follows the setup');
await seek(5000);
rows = await table();
check(rows.PBFT.status === 'halted' && /reach each other/.test(rows.PBFT.reason), `partition halts PBFT once its view timers fire (${rows.PBFT.status}: ${rows.PBFT.reason})`);
await seek(6500);
rows = await table();
check(rows.PoS.status === 'making blocks' && rows.PoW.status === 'making blocks', `PoS and PoW keep making blocks on both sides (${rows.PoS.status}, ${rows.PoW.status})`);
await seek(20000);
rows = await table();
check(Object.values(rows).every(r => r.status !== 'starting'), 'every row reports a status by the end');
check(rows.PoW.orphans > 0 && rows.PoS.orphans > 0, `the healed partition leaves orphans behind (PoW ${rows.PoW.orphans}, PoS ${rows.PoS.orphans})`);
await shot(page, 'partition');

await page.click('.cmp .tp-right .tp-btn');
await page.waitForTimeout(600);
const presenting = await page.evaluate(() => document.fullscreenElement?.classList.contains('cmp') && document.querySelector('.cmp').classList.contains('presenting'));
if (presenting) {
  const fits = await page.evaluate(() => {
    const transport = document.querySelector('.cmp-transport').getBoundingClientRect();
    return transport.bottom <= innerHeight + 1 && [...document.querySelectorAll('.theatre.compact .th-caption')]
      .every(c => c.getBoundingClientRect().bottom <= transport.top + 1);
  });
  check(fits, 'presenting fits every theatre, caption included, above the transport');
  await page.screenshot({ path: path.join(OUT, `compare-present${dark ? '-dark' : ''}.png`) });
  await page.keyboard.press('p');
  await page.waitForTimeout(400);
  check(await page.evaluate(() => !document.fullscreenElement && !document.querySelector('.cmp').classList.contains('presenting')), 'P leaves full screen');
} else {
  console.log('note headless Chrome refused full screen; presenting not checked');
}

check(errors.length === 0, `no console errors${errors.length ? `: ${errors.join(' | ')}` : ''}`);
await browser.close();
console.log(failures.length ? `\n${failures.length} FAILED` : '\nall passed');
process.exit(failures.length ? 1 : 0);
