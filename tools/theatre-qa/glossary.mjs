// Glossary: the browser linker agrees with the server's on the same sentences; the reference
// page counts, searches, filters and deep-links; definitions open on hover, focus and tap for
// terms in tutorials, theatre captions and lab coach text. Exits 1 on any failure.
import fs from 'node:fs';
import path from 'node:path';
import { launch, session, open, moment, here, BASE, OUT } from './lib.mjs';

const width = Number(process.env.QA_WIDTH ?? 1440);
const dark = process.env.QA_DARK === '1';
const glossary = JSON.parse(fs.readFileSync(path.join(here, '../../src/Consensus.Web/wwwroot/learning/glossary.json'), 'utf8'));
const byId = Object.fromEntries(glossary.terms.map(t => [t.id, t]));

const failures = [];
const check = (ok, what) => { if (!ok) failures.push(what); console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); };
const shot = async (page, name) => {
  await page.waitForTimeout(250);
  await page.screenshot({ path: path.join(OUT, `glossary-${name}${dark ? '-dark' : ''}.png`) });
};

const browser = await launch();
const { page, errors } = await session(browser, { width, height: 900, dark });

const tip = () => page.evaluate(() => {
  const el = document.getElementById('gl-tip');
  if (!el || el.hidden) return null;
  const r = el.getBoundingClientRect();
  const bar = document.querySelector('.mud-appbar')?.getBoundingClientRect().bottom ?? 0;
  const more = el.querySelector('.gl-tip-more');
  return {
    term: el.querySelector('.gl-tip-term').textContent, short: el.querySelector('.gl-tip-short').textContent,
    inside: r.left >= 0 && r.top >= bar && r.right <= innerWidth && r.bottom <= innerHeight,
    href: more.getAttribute('href'), target: more.target, side: el.dataset.side
  };
});
const tipShown = async (id, what) => {
  await page.waitForFunction(() => {
    const el = document.getElementById('gl-tip');
    const r = el?.getBoundingClientRect();
    return el && !el.hidden && r.top >= 0 && r.bottom <= innerHeight;
  }, null, { timeout: 2500 }).catch(() => {});
  const t = await tip();
  check(t?.term === byId[id].term && t.short === byId[id].short, `${what}: shows "${byId[id].term}" (${t ? t.term : 'nothing'})`);
  check(!!t?.inside, `${what}: tooltip stays inside the window, clear of the app bar`);
  return t;
};
const tipHidden = async what => {
  await page.waitForFunction(() => document.getElementById('gl-tip')?.hidden ?? true, null, { timeout: 2000 }).catch(() => {});
  check(await tip() === null, what);
};

// Same sentences as GlossaryTests.LinkFindsWholeWordsOnceLongestFirstWithinScope.
await page.goto(`${BASE}/learn/glossary`, { waitUntil: 'domcontentloaded' });
await page.waitForSelector('.gp-entry');
const cases = [
  ['PBFT', 'Backups that accepted the proposal broadcast PREPARE to all replicas.', 'primary,prepare,replica'],
  ['PBFT', 'Node 1 sends PRE-PREPARE to every replica, then PREPARE follows.', 'pre-prepare,replica,prepare'],
  ['PBFT', 'Node 2 commits #4: 5 COMMITs (needs 2f + 1 = 5).', 'commit,quorum'],
  ['PoW', 'The primary view of a fork, then another fork.', 'fork'],
  ['DPoS', 'Election: Node 3 voted out; the witnesses rotate.', 'election,witness'],
  ['PoW', 'Witnesses and stake mean nothing here; hash power does.', 'hash-power'],
  [null, 'A fork, a reorg, an orphan, a nonce, then finality.', 'fork,reorg,orphan,nonce']
];
const linked = await page.evaluate(async cases => {
  const m = await import('./js/glossary.js');
  await m.ready;
  return cases.map(([protocol, text]) => {
    const nodes = m.linkTerms(text, protocol);
    return { ids: nodes.filter(n => n.nodeType === 1).map(n => n.dataset.term).join(','), text: nodes.map(n => n.textContent).join('') };
  });
}, cases);
cases.forEach(([protocol, text, expected], i) =>
  check(linked[i].ids === expected && linked[i].text === text, `linker (${protocol ?? 'any'}) "${text.slice(0, 34)}…" → ${linked[i].ids || 'none'}`));

const entries = () => page.locator('.gp-entry').count();
const count = () => page.locator('.gp-count').innerText();
check(await entries() === glossary.terms.length, `reference lists all ${glossary.terms.length} terms (${await entries()})`);
check(await count() === `${glossary.terms.length} terms`, `count reads "${await count()}"`);
await shot(page, 'page');

await page.fill('.gp-search input', 'quorum');
await page.waitForFunction(n => document.querySelectorAll('.gp-entry').length < n, glossary.terms.length);
const hits = await page.locator('.gp-entry').evaluateAll(els => els.map(e => e.id));
check(hits.includes('quorum') && hits.length <= 8, `search "quorum" finds ${hits.join(', ')}`);
check((await count()).startsWith(`${hits.length} of `), `count follows the search ("${await count()}")`);
await page.fill('.gp-search input', 'zzqx');
await page.waitForSelector('.gp-empty');
check(await entries() === 0, 'a search with no matches says so');
await page.fill('.gp-search input', '');
await page.waitForFunction(n => document.querySelectorAll('.gp-entry').length === n, glossary.terms.length);

await page.locator('.gp-topics button', { hasText: /^PBFT$/ }).click();
const pbft = glossary.terms.filter(t => t.topic === 'PBFT').length;
await page.waitForFunction(n => document.querySelectorAll('.gp-entry').length === n, pbft).catch(() => {});
const groups = await page.locator('.gp-group h2').allInnerTexts();
check(await entries() === pbft && groups.length === 1, `topic PBFT shows its ${pbft} terms only (${await entries()}, groups ${groups.join('/')})`);
check(await page.locator('.gp-topics button.on').innerText() === 'PBFT', 'the chosen topic is marked pressed');
await page.locator('.gp-topics button', { hasText: /^All$/ }).click();
await page.waitForFunction(n => document.querySelectorAll('.gp-entry').length === n, glossary.terms.length);

// Settled once the entry is highlighted and has stopped moving (chip jumps scroll smoothly).
const landed = async id => {
  await page.waitForSelector(`.gp-entry.hit#${id}`, { timeout: 5000 }).catch(() => {});
  let top = null;
  for (let i = 0; i < 20; i++) {
    const now = await page.evaluate(id => Math.round(document.getElementById(id)?.getBoundingClientRect().top ?? -1), id);
    if (now === top) break;
    top = now;
    await page.waitForTimeout(100);
  }
  return page.evaluate(id => {
    const el = document.getElementById(id);
    const hits = document.querySelectorAll('.gp-entry.hit').length;
    const r = el?.getBoundingClientRect();
    return { hash: location.hash, hit: !!el?.classList.contains('hit') && hits === 1, top: r && Math.round(r.top), visible: !!r && r.top >= 0 && r.top < innerHeight - 120 };
  }, id);
};

await page.goto(`${BASE}/learn`, { waitUntil: 'domcontentloaded' });
await page.goto(`${BASE}/learn/glossary#view-change`, { waitUntil: 'domcontentloaded' });
const deep = await landed('view-change');
check(deep.hit && deep.visible, `a link from outside opens at its entry, highlighted (top ${deep.top})`);
await shot(page, 'deep-link');
await page.locator('#view-change .gp-see[href$="#new-view"]').click();
const chip = await landed('new-view');
check(chip.hash === '#new-view' && chip.hit && chip.visible, `a see-also chip jumps to its entry (${chip.hash}, top ${chip.top})`);
await page.locator('.gp-topics button', { hasText: /^PBFT$/ }).click();
await page.waitForFunction(n => document.querySelectorAll('.gp-entry').length === n, pbft);
await page.locator('#view-change .gp-see[href$="#liveness"]').click();
const across = await landed('liveness');
check(across.hit && across.visible && await entries() === glossary.terms.length,
  `a chip to a term the topic filter hides clears the filter and jumps (${await entries()} shown, top ${across.top})`);

await open(page, '/learn/pow');
const fork = page.locator('.mud-main-content .term[data-term="fork"]').first();
await fork.scrollIntoViewIfNeeded();
await fork.hover();
const hovered = await tipShown('fork', 'tutorial term on hover');
check(hovered?.href === 'learn/glossary#fork' && hovered.target !== '_blank', `its link opens the entry in place (${hovered?.href}, target "${hovered?.target}")`);
check(await fork.getAttribute('aria-describedby') === 'gl-tip', 'the term points at the tooltip while it is open');
await shot(page, 'tutorial-hover');
await page.mouse.move(5, 5);
await tipHidden('moving away closes it');
await page.locator('.mud-main-content .term[data-term="nonce"]').first().focus();
await tipShown('nonce', 'tutorial term on keyboard focus');
await page.keyboard.press('Escape');
await tipHidden('Escape closes it');
await page.locator('.mud-main-content .term[data-term="difficulty"]').first().click();
await tipShown('difficulty', 'tutorial term on tap');
await page.mouse.click(width - 10, 450);
await tipHidden('tapping elsewhere closes it');
await page.locator('.mud-main-content .term[data-term="difficulty"]').first().click();
await tipShown('difficulty', 'tutorial term on tap, again');
await page.mouse.wheel(0, 1600);
await tipHidden('scrolling the term out of view closes it');
await fork.hover();
await tipShown('fork', 'tutorial term on hover, again');
await page.locator('#gl-tip .gl-tip-more').click();
await page.waitForURL(/\/learn\/glossary#fork$/, { timeout: 5000 }).catch(() => {});
const followed = await landed('fork');
check(followed.hit && followed.visible, `"More in the glossary" opens the entry in place (${page.url().replace(BASE, '')}, top ${followed.top})`);
await tipHidden('the tooltip closes when its link is followed');

await open(page, '/learn/pbft');
await page.locator('.learn-theatre').scrollIntoViewIfNeeded();
await page.waitForTimeout(800);
await moment(page, 'BlockFound');
await page.waitForSelector('.th-caption .text .term[data-term="pre-prepare"]', { timeout: 5000 }).catch(() => {});
const caption = await page.evaluate(() => [...document.querySelectorAll('.th-caption .text .term')].map(t => t.dataset.term));
check(caption.includes('pre-prepare') && caption.includes('replica'), `caption links its terms (${caption.join(', ')})`);
const why = await page.evaluate(() => [...document.querySelectorAll('.th-caption .why .term')].map(t => t.dataset.term));
check(why.length > 0, `caption explanation links its terms (${why.join(', ')})`);
await page.locator('.th-caption .text .term[data-term="pre-prepare"]').hover();
const inTheatre = await tipShown('pre-prepare', 'caption term on hover');
check(inTheatre?.target === '_blank', 'from the theatre its link opens in a new tab, so playback is not lost');
await shot(page, 'caption-hover');
await moment(page, 'Commit');
await page.waitForSelector('.th-caption .text .term[data-term="commit"]', { timeout: 5000 }).catch(() => {});
const later = await page.evaluate(() => [...document.querySelectorAll('.th-caption .text .term')].map(t => t.dataset.term));
check(later.includes('commit') && later.includes('quorum'), `the next caption links its own terms (${later.join(', ')})`);

await page.mouse.move(5, 5);
await tipHidden('the caption tooltip closes when the pointer leaves');
await moment(page, 'RoundStart');
const line = await page.locator('.th-caption .text').boundingBox();
const rest = { x: Math.round(line.x + 30), y: Math.round(line.y + line.height / 2) };
await page.mouse.move(rest.x, rest.y);
const resting = await page.evaluate(async ({ x, y }) => {
  const th = document.querySelector('.theatre').__theatre;
  let under = 0;
  let opened = 0;
  const seen = new Set();
  th.play();
  const sample = setInterval(() => {
    const term = document.elementFromPoint(x, y)?.closest('[data-term]');
    if (term) { under++; seen.add(term.dataset.term); }
    if (!document.getElementById('gl-tip')?.hidden) opened++;
  }, 40);
  await new Promise(r => setTimeout(r, 6000));
  clearInterval(sample);
  th.pause();
  return { under, opened, seen: [...seen] };
}, rest);
check(resting.opened === 0, `captions changing under a resting pointer open no tooltip (terms passed under it: ${resting.seen.join(', ') || 'none'})`);

await page.goto(`${BASE}/labs/hash-chain`, { waitUntil: 'domcontentloaded' });
await page.locator('button', { hasText: 'Start the lab' }).click();
await page.waitForSelector('.lab-coach .lc-body .term');
const coach = await page.evaluate(() => [...document.querySelectorAll('.lab-coach .lc-body .term')].map(t => t.dataset.term));
check(coach.includes('hash') && coach.includes('sha-256'), `lab coach text links its terms (${coach.join(', ')})`);
await page.locator('.lab-coach .lc-body .term[data-term="sha-256"]').hover();
await tipShown('sha-256', 'coach term on hover');
await shot(page, 'coach-hover');

await page.goto(`${BASE}/labs/pbft-view-change`, { waitUntil: 'domcontentloaded' });
await page.waitForSelector('.li-summary');
const intro = await page.evaluate(() => [...document.querySelectorAll('.li-summary .term')].map(t => t.dataset.term));
check(intro.length > 0, `lab intro links its terms (${intro.join(', ')})`);

check(errors.length === 0, `no console errors${errors.length ? `: ${errors.slice(0, 3).join(' | ')}` : ''}`);
await browser.close();
console.log(failures.length ? `\n${failures.length} failure(s)` : '\nall glossary checks passed');
process.exit(failures.length ? 1 : 0);
