#!/usr/bin/env node
// Says what the GitHub release of the version in the repository needs (#260).
//
//   node .github/scripts/release-notes.mjs     (from the root of a clone that has its tags)
//
// The version is the higher of the two lines, the toolkit one and the Database family one
// (CONTRIBUTING.md, Versioning). One tag covers both: v<version>.
//
//   tag exists                      action=none     nothing to do, exit 0
//   no tag, notes file has content  action=create   release it, exit 0
//   no tag, no notes or empty       exit 1
//
// publish.yml reads action, version, tag and notes from the step outputs. ci.yml runs it on pull
// requests into main for the exit code alone: a missing note fails there, before anything is
// published.

import { appendFileSync, existsSync, readFileSync } from 'node:fs';
import { spawnSync } from 'node:child_process';

const versionFiles = ['Directory.Build.props', 'cl2j.Database/Directory.Build.props'];

function fail(file, message) {
  console.error(`::error file=${file}::${message}`);
  process.exit(1);
}

function readVersion(file) {
  if (!existsSync(file)) fail(file, 'file not found.');

  // Comments first: the root file names the element in one.
  const xml = readFileSync(file, 'utf8').replace(/<!--[\s\S]*?-->/g, '');
  const version = xml.match(/<Version>([^<]*)<\/Version>/)?.[1];
  if (version === undefined) fail(file, 'no <Version> element.');
  if (!/^\d+\.\d+\.\d+$/.test(version)) fail(file, `'${version}' is not a version: expected major.minor.patch.`);
  return version;
}

const newestFirst = (a, b) => b.localeCompare(a, 'en', { numeric: true });

const [version] = versionFiles.map(readVersion).sort(newestFirst);
const tag = `v${version}`;
const notes = `docs/releases/${version}.md`;

// A git that cannot answer must not read as "no such tag".
const listed = spawnSync('git', ['tag', '--list', tag], { encoding: 'utf8' });
if (listed.status !== 0) fail(versionFiles[0], `git could not list the tags: ${listed.stderr?.trim() ?? listed.error}`);

let action = 'none';
if (listed.stdout.trim() === tag) {
  console.log(`${tag} already exists: nothing to release.`);
} else {
  if (!existsSync(notes)) fail(notes, `${version} has no release notes: add ${notes} (CONTRIBUTING.md, Releases).`);
  if (!readFileSync(notes, 'utf8').trim()) fail(notes, `${notes} is empty.`);
  action = 'create';
  console.log(`${tag} does not exist: create ${tag} from ${notes}.`);
}

if (process.env.GITHUB_OUTPUT) {
  appendFileSync(process.env.GITHUB_OUTPUT, `action=${action}\nversion=${version}\ntag=${tag}\nnotes=${notes}\n`);
}
