// What release-notes.mjs must say about the version in the two Directory.Build.props files: nothing
// to do when its tag exists, create the release when it does not and the notes are there, fail
// otherwise. Run with: node --test .github/scripts/release-notes.test.mjs

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, readFileSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('./release-notes.mjs', import.meta.url));

// The root file of the repository mentions the element in a comment, above the real one.
const props = version => `<Project>
  <!-- That file imports this one and sets only <Version>. -->
  <PropertyGroup>
${version === null ? '' : `    <Version>${version}</Version>\n`}  </PropertyGroup>
</Project>
`;

function git(cwd, ...args) {
  const identity = ['-c', 'user.name=test', '-c', 'user.email=test@example.invalid'];
  const unsigned = ['-c', 'commit.gpgsign=false', '-c', 'tag.gpgsign=false'];
  const result = spawnSync('git', [...identity, ...unsigned, ...args], { cwd, encoding: 'utf8' });
  assert.equal(result.status, 0, result.stderr);
}

// Runs the script at the root of a repository made for the case: the two version files (none for
// the family when `family` is false), the tags, and the notes files by version.
function release({ toolkit = '7.1.0', family = toolkit, tags = [], notes = {}, repository = true, output = true } = {}) {
  const dir = mkdtempSync(join(tmpdir(), 'cl2j-release-'));
  try {
    const write = (path, content) => {
      mkdirSync(dirname(join(dir, path)), { recursive: true });
      writeFileSync(join(dir, path), content);
    };
    write('Directory.Build.props', props(toolkit));
    if (family !== false) write('cl2j.Database/Directory.Build.props', props(family));
    for (const [version, content] of Object.entries(notes)) write(`docs/releases/${version}.md`, content);
    if (repository) {
      git(dir, 'init', '--quiet');
      git(dir, 'commit', '--quiet', '--allow-empty', '-m', 'first');
      for (const tag of tags) git(dir, 'tag', tag);
    }

    // A runner sets GITHUB_OUTPUT for the step that runs these tests: never write to that one.
    const env = { ...process.env, GIT_CEILING_DIRECTORIES: dirname(dir) };
    delete env.GITHUB_OUTPUT;
    if (output) {
      env.GITHUB_OUTPUT = join(dir, 'outputs');
      writeFileSync(env.GITHUB_OUTPUT, '');
    }

    const result = spawnSync(process.execPath, [script], { cwd: dir, env, encoding: 'utf8' });
    const outputs = output
      ? Object.fromEntries(readFileSync(env.GITHUB_OUTPUT, 'utf8').split('\n').filter(Boolean).map(line => line.split('=')))
      : {};
    return { ...result, outputs };
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

function assertCreates(result, version) {
  assert.equal(result.status, 0, result.stderr);
  assert.deepEqual(result.outputs, { action: 'create', version, tag: `v${version}`, notes: `docs/releases/${version}.md` });
}

function assertFails(result, message) {
  assert.equal(result.status, 1, result.stdout);
  assert.match(result.stderr, /^::error/);
  assert.match(result.stderr, message);
  assert.deepEqual(result.outputs, {});
}

test('a version whose tag exists needs nothing, notes or not', () => {
  const result = release({ toolkit: '7.0.0', tags: ['v7.0.0'] });

  assert.equal(result.status, 0, result.stderr);
  assert.deepEqual(result.outputs, { action: 'none', version: '7.0.0', tag: 'v7.0.0', notes: 'docs/releases/7.0.0.md' });
  assert.match(result.stdout, /v7\.0\.0 already exists/);
});

test('a version without a tag and with notes creates the release', () => {
  const result = release({ tags: ['v7.0.0', 'v7.1.0-rc.1'], notes: { '7.1.0': '## What is new\n' } });

  assertCreates(result, '7.1.0');
  assert.match(result.stdout, /create v7\.1\.0 from docs\/releases\/7\.1\.0\.md/);
});

test('a version without a tag and without notes fails', () => {
  const result = release({ notes: { '7.0.0': 'Older notes.\n' } });

  assertFails(result, /7\.1\.0 has no release notes: add docs\/releases\/7\.1\.0\.md/);
});

test('notes that hold only blank lines fail', () => {
  const result = release({ notes: { '7.1.0': '  \n\n\t\n' } });

  assertFails(result, /docs\/releases\/7\.1\.0\.md is empty/);
});

test('the version is the higher of the two lines, whichever file holds it', () => {
  const notes = { '7.1.0': 'Notes.\n', '7.2.0': 'Notes.\n' };

  assertCreates(release({ toolkit: '7.1.0', family: '7.2.0', notes }), '7.2.0');
  assertCreates(release({ toolkit: '7.2.0', family: '7.1.0', notes }), '7.2.0');
});

test('the two lines are compared as numbers, not as text', () => {
  assertCreates(release({ toolkit: '7.9.0', family: '7.10.0', notes: { '7.10.0': 'Notes.\n' } }), '7.10.0');
  assertCreates(release({ toolkit: '10.0.0', family: '9.9.9', notes: { '10.0.0': 'Notes.\n' } }), '10.0.0');
});

for (const version of ['7.1', '7.1.0.1', '7.1.0-preview.1', 'v7.1.0', ' 7.1.0', '']) {
  test(`a version written '${version}' fails, in either file`, () => {
    assertFails(release({ toolkit: version, family: '7.1.0' }), /file=Directory\.Build\.props::.*is not a version/);
    assertFails(
      release({ toolkit: '7.1.0', family: version }),
      /file=cl2j\.Database\/Directory\.Build\.props::.*is not a version/,
    );
  });
}

test('a file without a <Version> element fails', () => {
  assertFails(release({ family: null }), /file=cl2j\.Database\/Directory\.Build\.props::no <Version>/);
});

test('a missing version file fails', () => {
  assertFails(release({ family: false }), /file=cl2j\.Database\/Directory\.Build\.props::file not found/);
});

test('a directory git cannot read the tags of fails instead of creating', () => {
  const result = release({ repository: false, notes: { '7.1.0': 'Notes.\n' } });

  assertFails(result, /git could not list the tags/);
});

test('a local run without GITHUB_OUTPUT only says what to do', () => {
  const result = release({ notes: { '7.1.0': 'Notes.\n' }, output: false });

  assert.equal(result.status, 0, result.stderr);
  assert.match(result.stdout, /create v7\.1\.0/);
});

// The notes are committed with the release pull request: an ignore rule over their folder, such as the
// one for build output named Releases, would keep them out of it without a word.
test('the notes of this repository are not ignored by git', () => {
  const root = fileURLToPath(new URL('../../', import.meta.url));
  const result = spawnSync('git', ['check-ignore', '--no-index', '--verbose', 'docs/releases/9.9.9.md'], { cwd: root, encoding: 'utf8' });

  // 1: no rule matches. 0 with a "!" rule: the last rule that matches takes the path back in.
  assert.ok(result.status === 1 || /:!/.test(result.stdout), `ignored by ${result.stdout || result.stderr}`);
});
