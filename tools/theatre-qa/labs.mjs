// Labs: every guided lab runs end to end on a live run of its own. Waiting steps pause the
// run on their moment with a filled explanation, acts take effect, predictions are revealed,
// and completion is saved. One prediction and one quiz answer are wrong on purpose so both
// verdict paths are exercised. Exits 1 on any failure.
import path from 'node:path';
import { launch, session, BASE, OUT } from './lib.mjs';

const ids = process.argv.find(a => a.startsWith('--only='))?.slice(7).split(',')
  ?? ['pow-forks', 'pow-51', 'pos-slashing', 'dpos-elections', 'pbft-view-change', 'poet-cheater', 'partition-pbft', 'partition-pow', 'protocol-shootout'];
const width = Number(process.env.QA_WIDTH ?? 1440);
const rate = Number(process.env.QA_RATE ?? 4);
const wrong = new Set(['pow-forks:p-latency', 'pbft-view-change:q-bound']);
const shots = new Set(['pow-forks:p-fork', 'pow-forks:fork', 'pow-51:revert', 'pos-slashing:slash', 'dpos-elections:ousted', 'pbft-view-change:nv', 'pbft-view-change:stall', 'pbft-view-change:q-bound']);
const dark = process.env.QA_DARK === '1';

const failures = [];
const check = (ok, what) => { if (!ok) failures.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };

const card = page => page.evaluate(() => {
  const coach = document.querySelector('.lab-coach');
  if (!coach) return null;
  const text = s => coach.querySelector(s)?.innerText.replace(/\s+/g, ' ').trim() ?? null;
  const now = document.querySelector('.theatre')?.__theatre?.now();
  return {
    type: coach.dataset.type,
    kicker: text('.lc-kicker'),
    waiting: !!coach.querySelector('.lc-wait'),
    explain: text('.lc-explain'),
    verdict: text('.lc-verdict'),
    stranded: coach.innerText.includes('reached its last round'),
    body: text('.lc-body'),
    paused: now?.paused,
    round: now?.round
  };
});

const kickerChange = (page, from, timeout = 90000) => page.waitForFunction(
  k => document.querySelector('.lab-coach .lc-kicker')?.innerText.replace(/\s+/g, ' ').trim() !== k, from, { timeout });

const button = (page, name) => page.locator('.lab-coach .lc-actions button', { hasText: name });

const browser = await launch();
const { page, errors } = await session(browser, { width, height: 900, dark });

for (const id of ids) {
  const lab = await page.evaluate(id => fetch(`/labs/${id}.json`).then(r => r.json()), id);
  await page.goto(`${BASE}/labs/${id}`, { waitUntil: 'domcontentloaded' });
  await page.waitForSelector('.lab-intro', { timeout: 30000 });
  await page.waitForSelector('.lab-run[data-ready="true"]', { timeout: 30000 });
  if (id === ids[0]) await page.screenshot({ path: path.join(OUT, `lab-${id}-intro.png`) });

  await page.getByRole('button', { name: 'Start the lab' }).click();
  await page.waitForFunction(() => document.querySelector('.theatre')?.__theatre && document.querySelector('.lab-coach'), null, { timeout: 30000 });
  await page.evaluate(r => document.querySelector('.theatre').__theatre.setRate(r), rate);

  const chosen = {};
  let done = false;
  for (let guard = 0; guard < 4 * lab.steps.length && !done; guard++) {
    const c = await card(page);
    if (c.type === 'done') { done = true; break; }
    if (c.stranded) { check(false, `${id}: run ended early at "${c.kicker}"`); break; }
    const number = Number(c.kicker.match(/step (\d+)/i)?.[1]);
    const step = lab.steps[number - 1];
    const tag = `${id}:${step.id}`;

    if (c.waiting) {
      try {
        await page.waitForFunction(() => !document.querySelector('.lab-coach .lc-wait'), null, { timeout: 120000 });
      } catch {
        check(false, `${tag}: still waiting after 120 s (round ${c.round})`);
        break;
      }
      continue;
    }

    switch (step.type) {
      case 'predict':
      case 'quiz': {
        const pick = wrong.has(tag) ? (step.answer + 1) % step.options.length : step.answer;
        chosen[step.id] = pick;
        await page.locator('.lab-coach .lc-option').nth(pick).click();
        if (shots.has(tag) && step.type === 'predict') await page.screenshot({ path: path.join(OUT, `lab-${id}-${step.id}.png`) });
        if (step.type === 'predict') {
          await button(page, 'Lock in my prediction').click();
          await kickerChange(page, c.kicker);
          break;
        }
        await button(page, 'Check my answer').click();
        await page.waitForSelector('.lab-coach .lc-verdict');
        const verdict = (await card(page)).verdict ?? '';
        check(verdict.startsWith(pick === step.answer ? 'Correct.' : 'Not quite.'), `${tag}: quiz verdict "${verdict.slice(0, 60)}"`);
        if (shots.has(tag)) await page.screenshot({ path: path.join(OUT, `lab-${id}-${step.id}.png`) });
        await button(page, number === lab.steps.length ? 'Finish the lab' : 'Continue').click();
        await kickerChange(page, c.kicker);
        break;
      }
      case 'act': {
        await button(page, step.button ?? 'Apply').click();
        try {
          await kickerChange(page, c.kicker);
          check(true, `${tag}: "${step.button}" took effect`);
        } catch {
          check(false, `${tag}: "${step.button}" never took effect`);
          guard = Infinity;
        }
        break;
      }
      default: {
        let paused = false;
        try {
          await page.waitForFunction(() => document.querySelector('.theatre').__theatre.now().paused, null, { timeout: 5000 });
          paused = true;
        } catch { }
        const settled = await card(page);
        const filled = !step.explain || (!!settled.explain && !settled.explain.includes('{'));
        check(paused && filled, `${tag}: paused at round ${settled.round}: ${(settled.explain ?? settled.body ?? '').slice(0, 100)}`);
        if (step.reveal) {
          const predicted = lab.steps.find(s => s.id === step.reveal);
          const held = chosen[step.reveal] === predicted.answer;
          check((settled.verdict ?? '').startsWith(held ? 'Your prediction held.' : 'Not what you predicted.'),
            `${tag}: reveal "${(settled.verdict ?? 'none').slice(0, 70)}"`);
        }
        if (shots.has(tag)) {
          await page.waitForTimeout(900);
          await page.screenshot({ path: path.join(OUT, `lab-${id}-${step.id}.png`) });
        }
        await button(page, number === lab.steps.length ? 'Finish the lab' : 'Continue').click();
        await kickerChange(page, c.kicker);
      }
    }
  }

  check(done, `${id}: reached the completion card`);
  if (done) {
    const summary = (await card(page)).body ?? '';
    const gradable = lab.steps.filter(s => s.type === 'predict' || s.type === 'quiz').length;
    const expected = gradable - lab.steps.filter(s => wrong.has(`${id}:${s.id}`)).length;
    check(summary.includes(`You got ${expected} of ${gradable}`), `${id}: score "${summary.slice(0, 60)}"`);
    await page.waitForFunction(({ id, expected, gradable }) => {
      const saved = JSON.parse(localStorage.getItem('consensus.labs') ?? '{}')[id];
      return saved?.score === expected && saved?.of === gradable;
    }, { id, expected, gradable }, { timeout: 10000 });
    const saved = await page.evaluate(id => JSON.parse(localStorage.getItem('consensus.labs') ?? '{}')[id], id);
    check(saved?.score === expected && saved?.of === gradable, `${id}: progress saved ${JSON.stringify(saved)}`);
    await page.screenshot({ path: path.join(OUT, `lab-${id}-done.png`) });
  }
}

await page.goto(`${BASE}/labs`, { waitUntil: 'domcontentloaded' });
await page.waitForSelector('.lh-grid');
await page.waitForTimeout(800);
const badges = await page.locator('.lh-done').count();
check(badges >= ids.length, `/labs shows ${badges} completed badge(s)`);
await page.screenshot({ path: path.join(OUT, 'labs-index.png'), fullPage: true });

check(errors.length === 0, `console errors: ${errors.length ? errors.join(' | ') : 'none'}`);
await browser.close();
if (failures.length) {
  console.log(`\n${failures.length} failure(s)`);
  process.exit(1);
}
