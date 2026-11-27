import { chromium } from 'playwright-core';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const here = path.dirname(fileURLToPath(import.meta.url));
export const BASE = process.env.QA_BASE ?? 'http://localhost:8080';
export const OUT = process.env.QA_OUT ?? path.join(here, 'out');
const EMAIL = process.env.QA_EMAIL ?? 'admin@consensus-lab.dev';
const PASSWORD = process.env.QA_PASSWORD ?? 'LocalTeaching2026!';
fs.mkdirSync(OUT, { recursive: true });

export const probe = name => fs.readFileSync(path.join(here, 'probes', name), 'utf8');
export const READY = "document.querySelector('.theatre')?.__theatre?.now()?.rounds > 0";

// Playwright drives the installed Chrome, so no browser download is needed.
export const launch = () => chromium.launch({ channel: process.env.QA_CHANNEL ?? 'chrome', headless: true });

export async function session(browser, { width = 1440, height = 900, reduced = false, dark = false } = {}) {
  const ctx = await browser.newContext({ viewport: { width, height }, reducedMotion: reduced ? 'reduce' : 'no-preference' });
  const page = await ctx.newPage();
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
  await page.goto(`${BASE}/Account/Login`);
  await page.fill('input[name="Input.Email"]', EMAIL);
  await page.fill('input[name="Input.Password"]', PASSWORD);
  await Promise.all([
    page.waitForURL(u => !u.pathname.startsWith('/Account/Login'), { timeout: 20000 }),
    page.click('button[type=submit]')
  ]);
  await page.evaluate(d => localStorage.setItem('consensus.theme.dark', String(d)), dark);
  return { ctx, page, errors };
}

export async function open(page, url, ready = READY) {
  await page.goto(`${BASE}${url}`, { waitUntil: 'domcontentloaded' });
  await page.waitForFunction(ready, null, { timeout: 30000 });
}

export const createRun = (page, run) => page.evaluate(async run => {
  const res = await fetch('/api/simulations', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(run) });
  if (!res.ok) throw new Error(`create ${run.name}: HTTP ${res.status} ${await res.text()}`);
  return (await res.json()).id;
}, run);

export const stopRun = (page, id) => page.evaluate(id => fetch(`/api/simulations/${id}/stop`, { method: 'POST' }).then(r => r.status), id);

/** Runs to completion in batch mode (no pacing), so the recording is ready to replay. */
export const recordRuns = (page, runs) => page.evaluate(async runs => {
  const ids = {};
  await Promise.all(Object.entries(runs).map(async ([key, run]) => {
    const res = await fetch('/api/simulations', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(run) });
    if (!res.ok) throw new Error(`create ${key}: HTTP ${res.status} ${await res.text()}`);
    ids[key] = (await res.json()).id;
    await fetch(`/api/simulations/${ids[key]}/playback`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ batch: true }) });
  }));
  for (let i = 0; i < 300; i++) {
    const states = await Promise.all(Object.values(ids).map(id =>
      fetch(`/api/simulations/${id}/theatre?rounds=1`).then(r => r.status === 404 ? 'done' : r.json().then(j => j.status))));
    if (states.every(s => s === 'done' || (s && s !== 'Running' && s !== 'Created'))) return ids;
    await new Promise(r => setTimeout(r, 500));
  }
  throw new Error('recording timed out');
}, runs);

/** Pauses at the n-th event of a kind (optionally filtered by a predicate source string) plus delta ms. */
export const moment = (page, kind, { nth = 0, where = null, delta = 0 } = {}) => page.evaluate(([kind, nth, where, delta]) => {
  const th = document.querySelector('.theatre').__theatre;
  th.pause();
  const e = th.find(kind, nth, where ? new Function(`return (${where})`)() : null);
  if (e) th.seek(e.t + delta);
  return e && { r: e.r, t: e.t, n: e.n };
}, [kind, nth, where, delta]);

export const caption = page => page.evaluate(() => document.querySelector('.theatre').__theatre.now().caption);
