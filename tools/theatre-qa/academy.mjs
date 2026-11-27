// Runs the reproducible academy acceptance suite; preserves one log per gate and a JSON summary.
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { here, OUT, BASE } from './lib.mjs';
const suites = process.argv.slice(2).length ? process.argv.slice(2) :
  ['reliability.test', 'live-lifecycle', 'routes', 'observed-analytics', 'overview-analytics', 'study', 'evaluation', 'learn', 'labs', 'hashchain', 'glossary', 'compare', 'playground', 'gate2'];
const results = [];
for (const suite of suites) {
  const started = new Date().toISOString();
  console.log(`\nAcademy gate: ${suite} (${BASE})`);
  const result = spawnSync(process.execPath, [path.join(here, `${suite}.mjs`)], {
    encoding: 'utf8', env: process.env, timeout: 600000, maxBuffer: 8 * 1024 * 1024
  });
  const output = `${result.stdout ?? ''}${result.stderr ?? ''}${result.error ? `\n${result.error}` : ''}`;
  fs.writeFileSync(path.join(OUT, `academy-${suite}.log`), output);
  process.stdout.write(output);
  results.push({ suite, started, finished: new Date().toISOString(), exitCode: result.status, passed: result.status === 0 });
}
fs.writeFileSync(path.join(OUT, 'academy-results.json'), JSON.stringify({ base: BASE, results }, null, 2));
console.log(`\n${results.filter(r => r.passed).length}/${results.length} academy gates passed.`);
process.exit(results.every(r => r.passed) ? 0 : 1);
