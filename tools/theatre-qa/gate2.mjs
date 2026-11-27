// Gate 2 of the Oct-31 plan against a running Web host: frame rate, two-viewer
// drift, keyboard-only control, reduced motion, presenter layout, console errors.
//   cd tools/theatre-qa && npm install && node gate2.mjs
import { BASE, OUT, caption, createRun, launch, moment, open, probe, recordRuns, session, stopRun } from './lib.mjs';

const browser = await launch();
const failures = [];
const record = (name, ok, detail) => {
  if (!ok) failures.push(name);
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? `  ${JSON.stringify(detail)}` : ''}`);
};
const pbft = (name, n, extra = {}) => ({
  name, algorithm: 'PBFT', nodeCount: n, byzantineNodeCount: 0, networkTopology: 'FullMesh',
  blockTimeMs: 1000, transactionsPerBlock: 10, networkLatencyMs: 50, randomSeed: 21, maxRounds: 400, ...extra
});
const sessions = [];
const start = async options => { const s = await session(browser, options); sessions.push(s); return s; };

try {
  const main = await start();
  console.log(`host ${BASE}`);

  // 60 fps with 16 replicas and every PBFT message animated.
  const perfId = await createRun(main.page, pbft('QA gate2 PBFT n=16', 16));
  await open(main.page, `/watch/${perfId}`);
  await main.page.waitForTimeout(1500);
  const perf = await main.page.evaluate(probe('perf.js'));
  await main.page.locator('.theatre').screenshot({ path: `${OUT}/gate2-pbft-n16.png` });
  await stopRun(main.page, perfId);
  record('PBFT n=16 holds 60 fps', perf.fps >= 55 && perf.costP95 < 8,
    { fps: perf.fps, scriptP95ms: perf.costP95, framesOver16ms: perf.over16, maxPackets: perf.maxPackets });

  // Two viewers of one live run, the second joining 3 s late, show the same moment.
  const driftId = await createRun(main.page, pbft('QA gate2 drift', 7, { randomSeed: 5 }));
  const late = await start();
  const sample = until => `(async () => { const th = document.querySelector('.theatre').__theatre; const out = [];
    while (Date.now() < ${until}) { out.push([Date.now(), th.now().t]); await new Promise(r => setTimeout(r, 50)); } return out; })()`;
  const until = Date.now() + 12000;
  const [a, b] = await Promise.all([
    open(main.page, `/watch/${driftId}`).then(() => main.page.evaluate(sample(until))),
    late.page.waitForTimeout(3000).then(() => open(late.page, `/watch/${driftId}`)).then(() => late.page.evaluate(sample(until)))
  ]);
  await stopRun(main.page, driftId);
  const diffs = [];
  for (const [w, t] of a) {
    const i = b.findIndex(s => s[0] >= w);
    if (i <= 0) continue;
    const [w0, t0] = b[i - 1];
    const [w1, t1] = b[i];
    if (w1 === w0 || Math.abs(t1 - t0) > 500) continue;
    diffs.push(Math.abs(t - (t0 + (t1 - t0) * (w - w0) / (w1 - w0))));
  }
  const pace = (a.at(-1)[0] - a[0][0]) / Math.max(1e-9, a.at(-1)[1] - a[0][1]);
  diffs.sort((x, y) => x - y);
  const p95 = (diffs[Math.floor(diffs.length * 0.95)] ?? Infinity) * pace;
  record('two live viewers drift < 150 ms', diffs.length > 20 && p95 < 150,
    { samples: diffs.length, p95WallMs: Math.round(p95), maxWallMs: Math.round((diffs.at(-1) ?? 0) * pace) });

  // A recorded PBFT run whose primary crashes at round 4.
  const { vc } = await recordRuns(main.page, {
    vc: pbft('QA gate2 view change', 7, { randomSeed: 13, maxRounds: 12, faults: [{ type: 'Crash', target: 'leader', atRound: 4, durationSeconds: 30 }] })
  });
  await open(main.page, `/replay/${vc}`, "document.querySelector('.theatre')?.__theatre?.now()?.rounds >= 12");
  const keys = await main.page.evaluate(probe('keys.js'));
  for (const c of keys) record(`key: ${c.name}`, c.ok, c.ok ? null : c.detail);

  const m = await moment(main.page, 'ViewChange', { delta: 25 });
  await main.page.waitForTimeout(900);
  const text = await caption(main.page);
  record('view change is found and captioned', !!m && /replace the primary/.test(text), { caption: text });

  const reduced = await start({ reduced: true });
  await open(reduced.page, `/replay/${vc}`);
  await reduced.page.waitForTimeout(2500);
  const calm = await reduced.page.evaluate(async () => {
    const root = document.querySelector('.theatre');
    let running = 0;
    const targets = new Set();
    // Sample moving playback, since a one-frame check can miss a short transition.
    for (let i = 0; i < 90; i++) {
      await new Promise(requestAnimationFrame);
      const animations = document.getAnimations().filter(x => root.contains(x.effect?.target) && x.playState === 'running');
      running = Math.max(running, animations.length);
      for (const x of animations) targets.add(`${x.animationName ?? 'transition'}: ${x.effect.target.className?.baseVal ?? x.effect.target.className}`);
    }
    return {
      reduced: root.classList.contains('reduced'),
      running,
      targets: [...targets]
    };
  });
  record('reduced motion: no running animations', calm.reduced && calm.running === 0, calm);

  for (const [width, height] of [[1440, 900], [1920, 1080]]) {
    const p = await start({ width, height });
    await open(p.page, `/present/${vc}`);
    await moment(p.page, 'NewView', { delta: 30 });
    await p.page.waitForTimeout(1000);
    const layout = await p.page.evaluate(() => {
      const root = document.querySelector('.theatre');
      const ledger = root.querySelector('.th-ledger').getBoundingClientRect();
      const label = root.querySelector('.lg-final-label').getBoundingClientRect();
      return {
        presenter: root.classList.contains('presenter'),
        fits: document.documentElement.scrollHeight <= innerHeight,
        titled: root.querySelector('.th-title').textContent === 'QA gate2 view change',
        labelInside: label.left >= ledger.left && label.right <= ledger.right + 0.5,
        fontSize: getComputedStyle(root).fontSize
      };
    });
    await p.page.screenshot({ path: `${OUT}/gate2-present-${width}.png` });
    record(`present ${width}×${height}`, layout.presenter && layout.fits && layout.titled && layout.labelInside, layout);
  }

  const errors = sessions.flatMap(s => s.errors);
  record('no console errors', errors.length === 0, errors.length ? errors.slice(0, 5) : null);
} catch (e) {
  record('gate2 ran to completion', false, e.message.split('\n')[0]);
} finally {
  await browser.close();
}
console.log(failures.length ? `\nGate 2 FAILED: ${failures.length} check(s)` : '\nGate 2 passed');
process.exit(failures.length ? 1 : 0);
