// What check-coverage.mjs must do now that floors sit at 100: one uncovered line fails the job, and
// the report never rounds it away. Run with: node --test .github/coverage/check-coverage.test.mjs

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('./check-coverage.mjs', import.meta.url));

// Runs the gate on one report holding one package of `total` lines, the numbers in `uncovered`
// never hit, against a floor of `floor` percent (no floor at all when null).
function gate({ total, uncovered = [], floor = 100, args = [] }) {
  const dir = mkdtempSync(join(tmpdir(), 'cl2j-coverage-'));
  try {
    const lines = Array.from(
      { length: total },
      (_, i) => `<line number="${i + 1}" hits="${uncovered.includes(i + 1) ? 0 : 1}" />`,
    ).join('\n');
    writeFileSync(
      join(dir, 'report.cobertura.xml'),
      `<coverage><packages><package name="cl2j.Sample"><classes><class name="S" filename="/src/Sample.cs"><lines>
${lines}
</lines></class></classes></package></packages></coverage>`,
    );
    const floors = join(dir, 'floors.json');
    writeFileSync(floors, JSON.stringify({ floors: floor === null ? {} : { 'cl2j.Sample': floor } }));
    return spawnSync(process.execPath, [script, dir, '--floors', floors, ...args], { encoding: 'utf8' });
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

test('a package with every line covered passes a floor of 100', () => {
  const result = gate({ total: 5000 });

  assert.equal(result.status, 0, result.stderr);
  assert.match(result.stdout, /\| cl2j\.Sample \| 5000 \| 5000 \| 100\.0% \| 100% \| ✅ \|/);
});

test('one uncovered line fails a floor of 100 and is named', () => {
  const result = gate({ total: 4, uncovered: [3] });

  assert.equal(result.status, 1);
  assert.match(result.stderr, /cl2j\.Sample is at 75\.0%, under its floor of 100%: 1 of 4 lines uncovered/);
  assert.match(result.stderr, /\/src\/Sample\.cs:3\b/);
});

test('one uncovered line among thousands is not rounded up to 100.0', () => {
  const result = gate({ total: 5000, uncovered: [4321] });

  assert.equal(result.status, 1);
  assert.match(result.stderr, /cl2j\.Sample is at 99\.9%, under its floor of 100%: 1 of 5000 lines uncovered/);
  assert.match(result.stderr, /\/src\/Sample\.cs:4321\b/);
  assert.match(result.stdout, /\| cl2j\.Sample \| 5000 \| 4999 \| 99\.9% \| 100% \| ❌ below floor \|/);
  assert.doesNotMatch(result.stdout + result.stderr, /100\.0/);
});

test('a long list of uncovered lines is cut after ten, in line order', () => {
  const result = gate({ total: 100, uncovered: [30, 4, 11, 5, 6, 7, 8, 9, 10, 20, 21, 22] });

  assert.equal(result.status, 1);
  assert.match(result.stderr, /12 of 100 lines uncovered/);
  assert.match(result.stderr, /Sample\.cs:4, \/src\/Sample\.cs:5, /);
  assert.match(result.stderr, /Sample\.cs:21, and 2 more/);
  assert.doesNotMatch(result.stderr, /Sample\.cs:30\b/);
});

test('--print does not round an uncovered line up to 100.0 either', () => {
  const result = gate({ total: 5000, uncovered: [1], args: ['--print'] });

  assert.equal(result.status, 0, result.stderr);
  assert.equal(result.stdout.trim(), 'cl2j.Sample\t4999/5000\t99.9');
});

test('a package without a floor is reported without rounding up', () => {
  const result = gate({ total: 5000, uncovered: [1], floor: null });

  assert.equal(result.status, 1);
  assert.match(result.stderr, /cl2j\.Sample is measured \(99\.9%\) but has no entry in floors\.json/);
});
