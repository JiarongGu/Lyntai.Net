// release-workflow — what `.github/workflows/release.yml` does in a rehearsal, and whose .NET SDK it runs
// (docs/DECISIONS.md D437, D438).
//
// These read the REAL workflow, unlike the guards' tests beside them: nothing else runs it before it publishes, and a
// package on nuget.org cannot be taken back. Each rule is also shown to refuse a workflow that breaks it.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { describe, it } from 'node:test';

import { repoRoot } from './_fixtures.mjs';

const read = (rel) => fs.readFileSync(path.join(repoRoot, rel), 'utf8');
const workflow = read('.github/workflows/release.yml');

const PUBLISHES = "env.PUBLISH == 'true'";

/** What a rehearsal runs. A step in neither this list nor behind PUBLISHES fails, so a new one has to be placed. */
const REHEARSED = [
  'Checkout', 'Setup .NET', 'Say which .NET SDK this run builds with', 'Setup Node.js', 'Determine version', 'Verify gate', 'Pack',
  'List the packages', 'Generate release notes', 'Keep the packages with the run', 'NuGet login (Trusted Publishing)',
];

/** What changes something outside the run, wherever it is written. */
const REACHES_OUT = /nuget\s+push|git\s+(push|commit|tag\s+-)|gh\s+release|action-gh-release|npm\s+publish/;

/** The steps of the workflow, comments left out: `{ name, condition, body }`. */
const stepsOf = (yaml) => yaml.split('\n').filter((line) => !/^\s*#/.test(line)).join('\n')
  .split(/^ {6}- /m).slice(1)
  .map((body) => ({
    name: /^name: (.+)$/m.exec(body)?.[1].trim(),
    condition: /^ {8}if: (.+)$/m.exec(body)?.[1].trim(),
    body,
  }));

/** Every way this workflow could do in a rehearsal what only a release may. */
function rehearsalFaults(yaml) {
  const faults = [];
  const input = /^ {6}dry_run:\n((?: {8}.*\n)+)/m.exec(yaml)?.[1] ?? '';
  if (!/^ {8}type: boolean$/m.test(input) || !/^ {8}default: true$/m.test(input)) faults.push('a run nobody marked is not a rehearsal');
  if (!yaml.includes("      PUBLISH: ${{ format('{0}', inputs.dry_run) == 'false' }}\n")) faults.push('PUBLISH is not what dry_run says');
  for (const { name, condition, body } of stepsOf(yaml)) {
    if (condition === `${PUBLISHES}` || (condition?.startsWith(`${PUBLISHES} && `) && !condition.includes('||'))) continue;
    if (!REHEARSED.includes(name) && condition !== "env.PUBLISH != 'true'") faults.push(`${name}: neither rehearsed nor kept for a release`);
    if (REACHES_OUT.test(body)) faults.push(`${name}: reaches out of the run in a rehearsal`);
  }
  return faults;
}

describe('a rehearsal of the release', () => {
  it('publishes, commits and tags nothing, and is what a run is unless somebody says otherwise', () => {
    assert.deepEqual(rehearsalFaults(workflow), []);
  });

  it('leaves out the four steps a release adds, and no other', () => {
    const kept = stepsOf(workflow).filter((s) => s.condition?.startsWith(PUBLISHES)).map((s) => s.name);
    assert.deepEqual(kept, ['Push to NuGet', 'Commit version bump', 'Create git tag', 'Create GitHub Release']);
  });

  const breaks = (what, from, to, fault) => it(`is refused when ${what}`, () => {
    const broken = workflow.replace(from, to);
    assert.notEqual(broken, workflow, 'the mutation changed nothing');
    assert.match(rehearsalFaults(broken).join('\n'), fault);
  });
  breaks('the push loses its condition', /( {6}- name: Push to NuGet\n) {8}if: .+\n/, '$1', /Push to NuGet: reaches out/);
  breaks('a condition can be talked round', "if: env.PUBLISH == 'true' && inputs.create_tag", "if: env.PUBLISH == 'true' && inputs.create_tag || true", /Create git tag/);
  breaks('a run publishes unless told not to', /( {6}dry_run:\n(?: {8}.*\n)*? {8}default: )true/, '$1false', /nobody marked/);
  breaks('a new step is placed nowhere', '      - name: Pack\n', '      - name: Tell the world\n        run: node tell.mjs\n\n      - name: Pack\n', /Tell the world: neither/);
  breaks('a rehearsed step starts to publish', 'run: node devtools/dev.mjs pack', 'run: node devtools/dev.mjs pack && git push', /Pack: reaches out/);
});

describe('the order of a release', () => {
  it('keeps what can still fail ahead of the push, which cannot be taken back', () => {
    const names = stepsOf(workflow).map((s) => s.name);
    for (const first of REHEARSED) assert.ok(names.indexOf(first) >= 0 && names.indexOf(first) < names.indexOf('Push to NuGet'), first);
  });
});

describe('the .NET SDK', () => {
  it('is named in global.json, held to one major, and the newest of it', () => {
    const { sdk } = JSON.parse(read('global.json'));
    assert.match(sdk.version, /^\d+\.0\.100$/);
    assert.equal(sdk.rollForward, 'latestFeature', 'setup-dotnet installs the newest of the major for this one, and a machine that has it runs it');
    assert.equal(sdk.allowPrerelease, false);
  });

  it('is taken from that file by every workflow that sets one up', () => {
    const dir = '.github/workflows';
    const setups = fs.readdirSync(path.join(repoRoot, dir))
      .flatMap((f) => stepsOf(read(`${dir}/${f}`))).filter((s) => /uses: actions\/setup-dotnet@/.test(s.body));
    assert.ok(setups.length > 0);
    for (const { body } of setups) {
      assert.match(body, /^ {10}global-json-file: global\.json$/m);
      assert.doesNotMatch(body, /dotnet-version/, 'it has a version installed and does not have it used');
    }
  });
});
