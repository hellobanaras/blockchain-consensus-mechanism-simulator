// Records one run per teaching moment, then screenshots each moment paused in /replay.
//   node shots.mjs [--dark] [--reuse] [--only=pow-fork,pbft-viewchange]
// --reuse replays the runs listed in out/hero-ids.json instead of recording new ones.
import fs from 'node:fs';
import path from 'node:path';
import { OUT, caption, launch, moment, open, recordRuns, session } from './lib.mjs';

const dark = process.argv.includes('--dark');
const reuse = process.argv.includes('--reuse');
const only = process.argv.find(a => a.startsWith('--only='))?.slice(7).split(',');

const base = { networkTopology: 'FullMesh', transactionsPerBlock: 10, byzantineNodeCount: 0, networkLatencyMs: 50, blockTimeMs: 1000 };
const heroes = {
  'pow-fork': {
    run: { ...base, name: 'Hero PoW fork', algorithm: 'PoW', nodeCount: 8, blockTimeMs: 600, networkLatencyMs: 220, randomSeed: 11, maxRounds: 40 },
    moments: [{ kind: 'Fork', delta: 110 }, { kind: 'Orphan', suffix: 'orphan' }]
  },
  'pow-51': {
    run: { ...base, name: 'Hero PoW 51% attack', algorithm: 'PoW', nodeCount: 6, byzantineNodeCount: 1, networkLatencyMs: 80, randomSeed: 12, maxRounds: 60,
      algorithmConfiguration: { byzantineBehavior: 'privateChain', attackerShare: 0.55 } },
    moments: [{ kind: 'PrivateRelease', delta: 80 }, { kind: 'Reorg', where: 'e => e.d?.revertedSettled?.length > 0', suffix: 'reorg' }]
  },
  'pbft-viewchange': {
    run: { ...base, name: 'Hero PBFT view change', algorithm: 'PBFT', nodeCount: 7, randomSeed: 13, maxRounds: 12,
      faults: [{ type: 'Crash', target: 'leader', atRound: 4, durationSeconds: 30 }] },
    moments: [{ kind: 'ViewChange', delta: 25 }, { kind: 'NewView', delta: 30, suffix: 'newview' }]
  },
  'pos-slash': {
    run: { ...base, name: 'Hero PoS slashing', algorithm: 'PoS', nodeCount: 8, byzantineNodeCount: 1, randomSeed: 14, maxRounds: 40,
      algorithmConfiguration: { byzantineBehavior: 'equivocate' } },
    moments: [{ kind: 'Slash', delta: 30 }]
  },
  'dpos-election': {
    run: { ...base, name: 'Hero DPoS election', algorithm: 'DPoS', nodeCount: 12, byzantineNodeCount: 1, randomSeed: 15, maxRounds: 80,
      algorithmConfiguration: { byzantineBehavior: 'skip', byzantineNodes: [8] } },
    moments: [{ kind: 'Election', where: 'e => e.d?.removed?.length > 0', delta: 30 }, { kind: 'SlotMissed', delta: 30, suffix: 'missed' }]
  },
  'poet-flag': {
    run: { ...base, name: 'Hero PoET fast timer', algorithm: 'PoET', nodeCount: 8, byzantineNodeCount: 1, randomSeed: 16, maxRounds: 120,
      algorithmConfiguration: { byzantineBehavior: 'fastTimer' } },
    moments: [{ kind: 'Flagged', delta: 30 }]
  }
};
const keys = Object.keys(heroes).filter(k => !only || only.includes(k));
const idsFile = path.join(OUT, 'hero-ids.json');

const browser = await launch();
try {
  const { page, errors } = await session(browser, { dark });
  const saved = reuse && fs.existsSync(idsFile) ? JSON.parse(fs.readFileSync(idsFile, 'utf8')) : {};
  const missing = keys.filter(k => !saved[k]);
  const ids = { ...saved, ...(missing.length ? await recordRuns(page, Object.fromEntries(missing.map(k => [k, heroes[k].run]))) : {}) };
  fs.writeFileSync(idsFile, JSON.stringify(ids));

  for (const key of keys) {
    const { run, moments } = heroes[key];
    await open(page, `/replay/${ids[key]}`, `document.querySelector('.theatre')?.__theatre?.now()?.rounds >= ${run.maxRounds}`);
    for (const m of moments) {
      const name = `hero-${key}${m.suffix ? `-${m.suffix}` : ''}${dark ? '-dark' : ''}`;
      const found = await moment(page, m.kind, { where: m.where, delta: m.delta ?? 0 });
      await page.waitForTimeout(900);
      await page.locator('.theatre').screenshot({ path: path.join(OUT, `${name}.png`) });
      console.log(`${found ? 'shot' : 'MISSING'}  ${name}  ${found ? JSON.stringify(await caption(page)) : m.kind}`);
    }
  }
  if (errors.length) console.log('console errors:', errors.slice(0, 5));
} finally {
  await browser.close();
}
