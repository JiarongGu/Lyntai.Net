// release-packages — the set a release publishes, held against the packages the repository makes.
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { releasePackages, releaseSet } from '../release-packages.mjs';
import { makeTree, recorder, removeTree } from './_fixtures.mjs';

const projects = [{ id: 'Lyntai', shipsAssembly: false }, { id: 'Lyntai.Core', shipsAssembly: true }];
const whole = ['Lyntai.1.2.0.nupkg', 'Lyntai.Core.1.2.0.nupkg', 'Lyntai.Core.1.2.0.snupkg'];

describe('release-packages — the set', () => {
  it('is whole with every package at the version, and symbols for each that ships an assembly', () => {
    assert.deepEqual(releaseSet(projects, whole, '1.2.0'), { version: '1.2.0', missing: [], unexpected: [] });
  });

  it('reads the version off the packages when nobody names one, a prerelease included', () => {
    assert.equal(releaseSet(projects, whole).version, '1.2.0');
    const pre = whole.map((f) => f.replace('1.2.0', '1.2.0-rc.1'));
    assert.deepEqual(releaseSet(projects, pre), { version: '1.2.0-rc.1', missing: [], unexpected: [] });
  });

  it('names a package or a symbol package that is not there', () => {
    assert.deepEqual(releaseSet(projects, whole.slice(1), '1.2.0').missing, ['Lyntai.1.2.0.nupkg']);
    assert.deepEqual(releaseSet(projects, whole.slice(0, 2), '1.2.0').missing, ['Lyntai.Core.1.2.0.snupkg']);
  });

  it('refuses a package of another version, which the push would send along', () => {
    const { missing, unexpected } = releaseSet(projects, [...whole, 'Lyntai.1.1.0.nupkg'], '1.2.0');
    assert.deepEqual([missing, unexpected], [[], ['Lyntai.1.1.0.nupkg']]);
  });

  it('looks for a version with build metadata under the name NuGet gives the file', () => {
    assert.deepEqual(releaseSet(projects, whole, '1.2.0+5').missing, []);
  });

  it('is never whole when nothing is there', () => {
    assert.equal(releaseSet(projects, []).version, undefined);
    assert.equal(releaseSet(projects, [], '1.2.0').missing.length, 3);
  });
});

describe('release-packages — a folder of them', () => {
  const tree = (t, files) => {
    const dir = makeTree({
      'src/Lyntai.Core/Lyntai.Core.csproj': '<Project><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>',
      ...Object.fromEntries(files.map((f) => [`out/${f}`, f])),
    });
    t.after(() => removeTree(dir));
    return dir;
  };
  const run = (dir, version) => {
    const [log, error] = [recorder(), recorder()];
    return { code: releasePackages({ repo: dir, folder: `${dir}/out`, version, log, error }), log: log.text(), error: error.text() };
  };

  it('lists each file with its checksum', (t) => {
    const { code, log } = run(tree(t, ['Lyntai.Core.1.2.0.nupkg', 'Lyntai.Core.1.2.0.snupkg']), '1.2.0');
    assert.equal(code, 0);
    assert.match(log, /1 package at 1\.2\.0/);
    assert.match(log, /^ {2}[0-9a-f]{64} {2}Lyntai\.Core\.1\.2\.0\.nupkg$/m);
  });

  it('fails on a set that is not whole, and on a folder that is not there', (t) => {
    const short = run(tree(t, ['Lyntai.Core.1.2.0.nupkg']), '1.2.0');
    assert.equal(short.code, 1);
    assert.match(short.error, /missing: Lyntai\.Core\.1\.2\.0\.snupkg/);

    const none = run(tree(t, []));
    assert.equal(none.code, 1);
    assert.match(none.error, /no Lyntai\.Core package/);
  });
});
