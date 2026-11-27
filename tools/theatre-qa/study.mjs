import path from 'node:path';
import { launch, session, BASE, OUT } from './lib.mjs';

const failures = [];
const check = (ok, message) => { if (!ok) failures.push(message); console.log(`${ok ? 'ok  ' : 'FAIL'} ${message}`); };
const browser = await launch();
const { page, errors } = await session(browser, { width: 1440, height: 1000 });
const ready = async route => {
  await page.goto(`${BASE}${route}`, { waitUntil: 'domcontentloaded' });
  await page.waitForFunction(() => {
    const work = document.querySelector('.study-workspace');
    return work && !work.disabled;
  });
};
const stored = () => page.evaluate(() => JSON.parse(localStorage.getItem('consensus-study-guide-v1')));
const overflow = () => page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1);
const waitForResponsiveFit = async () => {
  try {
    await page.waitForFunction(() => document.documentElement.scrollWidth <= innerWidth + 1, null, { timeout: 5000 });
  } catch {
    console.log('Mobile overflow diagnostics:', JSON.stringify(await page.evaluate(() => ({
      viewport: innerWidth, document: document.documentElement.scrollWidth,
      overflowing: [...document.querySelectorAll('body *')].map(el => ({
        tag: el.tagName, className: String(el.className), right: el.getBoundingClientRect().right,
        text: el.textContent?.slice(0, 70)
      })).filter(el => el.right > innerWidth + 1).sort((a, b) => b.right - a.right).slice(0, 8)
    }))));
  }
};

try {
  await page.goto(`${BASE}/learn`);
  check(await page.locator('.hub-module').count() === 8, 'learning hub exposes eight modules');
  check(await page.getByRole('link', { name: 'Start the full study guide' }).count() === 1, 'learning hub has a clear study entry point');
  await page.screenshot({ path: path.join(OUT, 'academy-learning-hub.png'), fullPage: true });

  await ready('/learn/study?module=foundations');
  check(await page.locator('.module-nav button').count() === 8, 'eight-module path is available');
  await page.getByLabel("Edit the middle block's expense").check();
  await page.waitForSelector('.mini-chain .changed');
  check(await page.getByText('Mismatch detected', { exact: true }).count() === 1, 'hash-link example exposes the mismatch');
  await page.getByRole('button', { name: 'Mark module reviewed' }).click();
  await page.waitForFunction(() => JSON.parse(localStorage.getItem('consensus-study-guide-v1'))?.ReviewedModules.includes('foundations'));
  check((await stored()).ReviewedModules.includes('foundations'), 'reviewed module persists in browser storage');
  await page.getByRole('button', { name: 'Step 2: Validate' }).focus();
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => document.querySelector('.motion-track button[aria-current="step"]')?.getAttribute('aria-label') === 'Step 2: Validate');
  check(await page.getByRole('button', { name: 'Step 2: Validate' }).getAttribute('aria-current') === 'step', 'concept stages respond to keyboard activation');

  for (const id of ['pow', 'pos', 'dpos', 'pbft', 'poet', 'security', 'experiments']) {
    await ready(`/learn/study?module=${id}`);
    check(await page.locator('.study-lesson').count() === 1 && await page.locator('.study-sources a').count() >= 2, `${id}: lesson renders with primary sources`);
    check(await page.locator('.model-limits').innerText().then(s => s.length > 80), `${id}: model limits are explicit`);
    if (['pow', 'pos', 'dpos', 'pbft', 'poet'].includes(id)) {
      await page.waitForFunction(() => document.querySelector('.theatre')?.__theatre?.now()?.rounds > 0);
      check(await page.locator('.learn-theatre').count() === 1, `${id}: seeded engine trace loads`);
    }
  }
  await ready('/learn/study?module=pbft');
  for (const n of [1, 2, 3]) await page.getByRole('button', { name: `R${n} Available`, exact: true }).click();
  await page.waitForFunction(() => document.querySelector('.quorum-result')?.textContent.includes('4 available / 5 needed'));
  check((await page.locator('.quorum-result').innerText()).includes('4 available / 5 needed'), 'PBFT calculator counts unavailable replicas');
  check((await page.locator('.quorum-result').innerText()).includes('Progress stalls'), 'PBFT calculator distinguishes quorum loss from a safety violation');
  await page.locator('#replica-count').selectOption('4');
  await page.waitForFunction(() => document.querySelector('.quorum-result')?.textContent.includes('4 available / 3 needed'));
  check((await page.locator('.quorum-result').innerText()).includes('4 available / 3 needed'), 'changing quorum size resets the availability example');

  await ready('/learn/study?module=foundations&view=practice');
  const card = page.locator('.question-card');
  check(await card.locator('input[type=radio]').count() === 4, 'practice exposes four native radio choices');
  check(await page.getByRole('button', { name: 'Check answer & explanations' }).isDisabled(), 'cannot submit an unanswered question');
  await card.locator('input[type=radio]').nth(0).check();
  await page.getByRole('button', { name: 'Check answer & explanations' }).click();
  await page.waitForSelector('.option-rationale');
  check(await card.locator('.option-rationale').count() === 4, 'wrong answer reveals explanations for every option');
  check(await card.locator('[data-answer-state=correct]').count() === 1, 'exactly one correct answer is highlighted');
  check(await card.locator('[data-answer-state=incorrect]').count() === 1, 'chosen wrong answer is labelled as incorrect');
  await page.getByRole('button', { name: 'Try this question again' }).click();
  await card.locator('input[type=radio]').nth(1).check();
  await page.getByRole('button', { name: 'Check answer & explanations' }).click();
  await page.waitForFunction(() => JSON.parse(localStorage.getItem('consensus-study-guide-v1'))?.LatestAnswers['foundations-1'] === 1);
  const retry = await stored();
  check(retry.FirstAnswers['foundations-1'] === 0 && retry.LatestAnswers['foundations-1'] === 1, 'retry preserves first answer while updating latest answer');
  await ready('/learn/study?module=foundations&view=practice');
  check(await page.locator('.option-rationale').count() === 4, 'reload restores answer and all rationales');
  check((await stored()).ReviewedModules.includes('foundations'), 'module progress survives navigation and reload');

  await page.getByLabel('Topic', { exact: true }).selectOption('all');
  await page.waitForFunction(() => document.querySelectorAll('.question-map button').length === 40);
  check(await page.locator('.question-map button').count() === 40, 'topic filter exposes all 40 questions');
  const questionIds = ['foundations', 'pow', 'pos', 'dpos', 'pbft', 'poet', 'security', 'experiments'].flatMap(id => Array.from({ length: 5 }, (_, i) => `${id}-${i + 1}`));
  for (let i = 0; i < 40; i++) {
    await page.locator('.question-map button').nth(i).click();
    await page.waitForFunction(id => document.querySelector('.question-card')?.dataset.questionId === id, questionIds[i]);
    if (await page.getByRole('button', { name: 'Try this question again' }).count()) await page.getByRole('button', { name: 'Try this question again' }).click();
    await card.locator('input[type=radio]').nth(0).check();
    await page.getByRole('button', { name: 'Check answer & explanations' }).click();
    await page.waitForSelector('.option-rationale');
    check(await card.locator('.option-rationale').count() === 4 && await card.locator('[data-answer-state=correct]').count() === 1, `question ${i + 1}: all four rationales and one correct answer`);
  }
  await page.waitForFunction(() => Object.keys(JSON.parse(localStorage.getItem('consensus-study-guide-v1')).FirstAnswers).length === 40);
  check(Object.keys((await stored()).FirstAnswers).length === 40, 'all 40 first submissions are persisted');
  await page.getByLabel('Question set', { exact: true }).selectOption('unanswered');
  await page.waitForSelector('.empty-practice');
  check(await page.locator('.empty-practice').count() === 1, 'unanswered filter gives an explicit completed-state message');
  await page.getByRole('button', { name: 'Show all 40 questions' }).click();
  await page.waitForFunction(() => document.querySelectorAll('.question-map button').length === 40);
  await page.getByLabel('Question set', { exact: true }).selectOption('review');
  await page.waitForFunction(() => document.querySelectorAll('.question-map button').length > 0 && document.querySelectorAll('.question-map button.correct').length === 0);
  check(await page.locator('.question-map button').count() > 0 && await page.locator('.question-map button.correct').count() === 0, 'incorrect-answer review excludes correct latest answers');
  await page.screenshot({ path: path.join(OUT, 'academy-practice-explanations.png'), fullPage: true });

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export progress', exact: true }).click();
  check((await download).suggestedFilename() === 'consensus-study-progress.json', 'progress export downloads a portable JSON artifact');
  await page.getByRole('button', { name: 'Reset progress', exact: true }).click();
  await page.getByRole('button', { name: 'Keep progress', exact: true }).click();
  check(Object.keys((await stored()).FirstAnswers).length === 40, 'cancelled reset preserves progress');
  await page.getByRole('button', { name: 'Reset progress', exact: true }).click();
  await page.getByRole('button', { name: 'Clear my study progress', exact: true }).click();
  await page.waitForFunction(() => Object.keys(JSON.parse(localStorage.getItem('consensus-study-guide-v1')).FirstAnswers).length === 0);
  check((await stored()).ReviewedModules.length === 0, 'confirmed reset clears only study progress');

  await page.setViewportSize({ width: 390, height: 844 });
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.evaluate(() => localStorage.setItem('consensus.theme.dark', 'true'));
  await ready('/learn/study?module=pbft');
  await page.waitForFunction(() => document.querySelector('.theatre')?.__theatre?.now()?.rounds > 0);
  await waitForResponsiveFit();
  check(!await overflow(), 'mobile dark study lesson has no horizontal document overflow');
  await page.getByRole('button', { name: 'Play sequence', exact: true }).click();
  check(await page.locator('.motion-track .active .station').evaluate(el => getComputedStyle(el).animationName) === 'none', 'reduced-motion preference suppresses decorative animation');
  await page.getByRole('button', { name: 'Pause sequence', exact: true }).click();
  await page.screenshot({ path: path.join(OUT, 'academy-study-mobile-dark.png'), fullPage: true });
  await ready('/learn/study?module=security&view=practice');
  await card.locator('input[type=radio]').nth(0).check();
  await page.getByRole('button', { name: 'Check answer & explanations' }).click();
  await page.waitForSelector('.option-rationale');
  await waitForResponsiveFit();
  check(!await overflow(), 'mobile answer explanations fit without horizontal document overflow');
  check(errors.length === 0, `no console/runtime errors: ${errors.length ? errors.join(' | ') : 'none'}`);
} finally { await browser.close(); }
if (failures.length) { console.error(`${failures.length} study guide failure(s)`); process.exit(1); }
