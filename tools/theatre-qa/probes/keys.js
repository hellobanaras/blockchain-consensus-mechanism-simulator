(async () => {
  const root = document.querySelector('.theatre');
  const th = root.__theatre;
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const press = async (key, shift = false) => {
    root.dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey: shift, bubbles: true, cancelable: true }));
    await sleep(120);
  };
  const s = () => th.now();
  const speed = () => document.querySelector('.tp-speed [aria-pressed="true"]')?.textContent?.trim() ?? null;
  const checks = [];
  const check = (name, ok, detail) => checks.push({ name, ok: !!ok, detail });

  if (!s().paused) await press(' ');
  check('space pauses', s().paused, s());
  await press(' ');
  check('space plays', !s().paused);
  await press(' ');

  await press('Home');
  const t0 = s().t;
  await press('ArrowRight');
  const t1 = s().t;
  check('→ next event', t1 > t0, { t0, t1 });
  await press('ArrowRight', true);
  const t2 = s().t;
  check('shift+→ next key moment', t2 > t1, { t1, t2 });
  await press('ArrowLeft');
  check('← previous event', s().t < t2, { t2, now: s().t });

  const r0 = s().round;
  await press('.');
  const r1 = s().round;
  check('. next round', r1 === r0 + 1, { r0, r1 });
  await press(',');
  check(', previous round', s().round === r0, { r0, now: s().round });

  const sp0 = speed();
  await press(']');
  const sp1 = speed();
  await press('[');
  check('] faster, [ slower', sp0 !== sp1 && speed() === sp0, { sp0, sp1, back: speed() });

  await press('End');
  const tEnd = s().t;
  await press('Home');
  check('End / Home', tEnd > s().t, { tEnd, tHome: s().t });

  await press('f');
  const f0 = s().focus;
  await press('f');
  const f1 = s().focus;
  await press('F', true);
  check('F cycles focus, shift+F clears', f0 === 0 && f1 === 1 && s().focus === null, { f0, f1, cleared: s().focus });

  const why = () => document.querySelector('.th-caption .why-toggle')?.getAttribute('aria-expanded') === 'true';
  const w0 = why();
  await press('w');
  const w1 = why();
  await press('w');
  check('W toggles why', w0 !== w1 && why() === w0, { w0, w1 });

  const help = () => !root.querySelector('.th-help')?.hidden;
  await press('?');
  const h1 = help();
  await press('Escape');
  check('? help, Esc closes', h1 && !help(), { h1, after: help() });

  await press('r');
  const red1 = root.classList.contains('reduced');
  await press('r');
  check('R toggles reduced motion', red1 !== root.classList.contains('reduced'), { red1 });

  return checks;
})()
