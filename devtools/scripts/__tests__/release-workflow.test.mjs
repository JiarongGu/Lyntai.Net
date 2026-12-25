// release-workflow — the three things about `.github/workflows/release.yml` that nobody can put right afterwards
// (docs/DECISIONS.md D438): what sends something out waits for the switch, a run nobody marked is a rehearsal, and
// what can be done before the push is done before it. Nothing else about the workflow is held here, on purpose.
//
// These read the REAL workflow, unlike the guards' tests beside them: a package on nuget.org cannot be taken back.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { describe, it } from 'node:test';

import { repoRoot } from './_fixtures.mjs';

const workflow = fs.readFileSync(path.join(repoRoot, '.github/workflows/release.yml'), 'utf8');

const SENDS = /nuget\s+push|npm\s+publish|git\s+push|gh\s+release\s+create|action-gh-release/;
const BEFORE_THE_PUSH = ['dev.mjs verify', 'dev.mjs pack', 'release-packages', 'release-notes', 'upload-artifact'];

const withoutComments = (yaml) => yaml.replace(/(^|[ \t])#.*$/gm, '');
const stepsOf = (yaml) => withoutComments(yaml).split(/^ {6}- /m).slice(1);

/** Whether a step runs only where `PUBLISH` is 'true'; a choice in brackets beside it takes nothing away from that. */
const waits = (step) => {
  const condition = (/^ {8}if:(.*(?:\n {10}.*)*)/m.exec(step)?.[1] ?? '').replace(/\s/g, '').replace(/\([^()]*\|\|[^()]*\)/g, '');
  return condition.includes("env.PUBLISH=='true'") && !condition.includes('||');
};

function faults(yaml) {
  const found = [];
  const steps = stepsOf(yaml);
  if (!/^ {6}dry_run:\n(?: {8}.*\n)*? {8}default: true *$/m.test(withoutComments(yaml))) found.push('a run nobody marked is a release');
  if (!yaml.replace(/\s/g, '').includes("PUBLISH:${{format('{0}',inputs.dry_run)=='false'}}")) found.push('PUBLISH is not what dry_run says');
  for (const step of steps.filter((s) => SENDS.test(s) && !waits(s))) found.push(`sends in a rehearsal: ${step.split('\n')[0]}`);
  const push = steps.findIndex((s) => /nuget\s+push/.test(s));
  for (const work of BEFORE_THE_PUSH) {
    const at = steps.findIndex((s) => s.includes(work));
    if (at < 0 || at > push) found.push(`not before the push: ${work}`);
  }
  return found;
}

/** The workflow with one thing changed. */
const changed = (from, to) => {
  const text = workflow.replace(from, to);
  assert.notEqual(text, workflow, 'the change changed nothing');
  return text;
};

describe('the release workflow', () => {
  it('sends nothing in a rehearsal, is one unless told otherwise, and pushes after all that can stop it', () => {
    assert.deepEqual(faults(workflow), []);
  });

  it('is refused when a step that sends stops waiting for the switch', () => {
    assert.match(faults(changed(/( {6}- name: Push to NuGet\n) {8}if: .+\n/, '$1')).join(), /sends in a rehearsal: name: Push to NuGet/);
    assert.match(faults(changed("== 'true' && inputs.create_tag\n", "== 'true' || inputs.create_tag\n")).join(), /sends in a rehearsal/);
    assert.match(faults(changed('run: node devtools/dev.mjs pack\n', 'run: node devtools/dev.mjs pack && git push\n')).join(), /sends in a rehearsal: name: Pack/);
  });

  it('is refused when a run nobody marked would release', () => {
    assert.match(faults(changed(/( {6}dry_run:\n(?: {8}.*\n)*? {8}default: )true/, '$1false')).join(), /nobody marked/);
    assert.match(faults(changed("format('{0}', inputs.dry_run) == 'false' }}\n    steps", "!inputs.dry_run }}\n    steps")).join(), /PUBLISH is not/);
  });

  it('is refused when the push comes before what could still have stopped it', () => {
    const notes = / {6}- name: Generate release notes\n(?: {8}.*\n)+/.exec(workflow)[0];
    assert.deepEqual(faults(changed(notes, '') + `\n${notes}`), ['not before the push: release-notes']);
  });

  it('lets ordinary edits through: another way to write a condition, a comment, a new step, a new name', () => {
    for (const [from, to] of [
      ["if: env.PUBLISH == 'true'\n", "if: ${{ env.PUBLISH == 'true' }}   # a release\n"],
      ["if: env.PUBLISH == 'true' && inputs.create_tag\n", "if: >-\n          inputs.create_tag\n          && env.PUBLISH=='true' && (inputs.draft || inputs.prerelease)\n"],
      [/( {6}dry_run:\n(?: {8}.*\n)*? {8}default: true)/, '$1   # a rehearsal'],
      ['      - name: Pack\n', '      - name: Free some disk\n        run: df -h\n\n      - name: Make the packages\n'],
    ]) assert.deepEqual(faults(changed(from, to)), []);
  });
});
