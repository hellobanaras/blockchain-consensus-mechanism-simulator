// Learn pages: scripted traces load, play when scrolled into view, and every chapter
// chip pauses on a captioned moment. Exits 1 on any failure.
import path from 'node:path';
import { launch, session, open, OUT } from './lib.mjs';

const pages = (process.argv.find(a => a.startsWith('--only='))?.slice(7).split(',')) ?? ['pow', 'pos', 'dpos', 'pbft', 'poet'];
const width = Number(process.env.QA_WIDTH ?? 1440);
const state = page => page.evaluate(() => {
  const s = document.querySelector('.theatre').__theatre.now();
  return { t: Math.round(s.t), round: s.round, paused: s.paused, caption: s.caption };
});

const failures = [];
const check = (ok, what) => { if (!ok) failures.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

const browser = await launch();
const { page, errors } = await session(browser, { width, height: 900 });
for (const p of pages) {
  await open(page, `/learn/${p}`);
  const figure = page.locator('.learn-theatre');
  const before = await state(page);
  await figure.scrollIntoViewIfNeeded();
  await page.waitForTimeout(1200);
  const after = await state(page);
  check(before.paused && before.t === 0, `${p}: waits off-screen (paused=${before.paused}, t=${before.t})`);
  check(!after.paused && after.t > 0, `${p}: plays once visible (t=${after.t})`);

  const box = await figure.boundingBox();
  const main = await page.locator('.mud-main-content').boundingBox();
  check(box.x >= main.x && box.x + box.width <= main.x + main.width + 1,
    `${p}: figure ${Math.round(box.width)}px fits the content area (${Math.round(box.x)}..${Math.round(box.x + box.width)})`);

  const chips = figure.locator('.lt-chip:not(.lt-restart)');
  const count = await chips.count();
  let previous = -1;
  for (let i = 0; i < count; i++) {
    await chips.nth(i).click();
    await page.waitForTimeout(350);
    const s = await state(page);
    const label = (await chips.nth(i).innerText()).replace(/\s+/g, ' ').trim();
    check(s.paused && s.t > previous && !!s.caption && (await chips.nth(i).getAttribute('aria-pressed')) === 'true',
      `${p}: chapter "${label}" -> round ${s.round}, t=${s.t}: ${String(s.caption).slice(0, 90)}`);
    previous = s.t;
    if (i === 1 || i === count - 1) await figure.screenshot({ path: path.join(OUT, `learn-${p}-${i + 1}.png`) });
  }
  await figure.locator('.lt-restart').click();
  await page.waitForTimeout(600);
  const restarted = await state(page);
  check(!restarted.paused && restarted.round <= 1, `${p}: "From the start" replays (round ${restarted.round})`);
}
check(errors.length === 0, `console errors: ${errors.length ? errors.join(' | ') : 'none'}`);
await browser.close();
if (failures.length) {
  console.log(`\n${failures.length} failure(s)`);
  process.exit(1);
}
