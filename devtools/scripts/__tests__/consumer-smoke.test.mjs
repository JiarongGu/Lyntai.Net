import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';

import { makeTree, removeTree } from './_fixtures.mjs';
import { GUIDES, candidateFaults, candidateFiles, candidateVersion, evictVersion, globalPackagesFolder, guidePaths, listingHasPdb, onPostgres, pinnedVersion, runFault, samplePackages, zipEntryNames } from '../consumer-smoke-lib.mjs';

// `consumer-smoke` was the last guard with no tests, and its own backlog entry explained why: the thing
// worth testing IS the minutes-long pack/restore/build/run, and stubbing the pack would test the
// bookkeeping and none of the risk. That is true of the PROCESS and false of these two steps — pure string
// work, inside the process, whose failure mode is a green run that verified nothing. Both directions are
// asserted for each, because for a guard the dangerous direction is the false PASS.

test('listingHasPdb finds a real symbol entry', () => {
  const listing = 'lib/net10.0/Lyntai.Core.pdb\n_rels/.rels\n[Content_Types].xml\n';

  assert.equal(listingHasPdb(listing), true);
});

test('listingHasPdb refuses a package whose only mention of pdb is not a symbol file', () => {
  // The FALSE PASS direction, which is the one that matters: a substring match on `.pdb` would pass this
  // and wave through a symbol package carrying no symbols at all.
  const listing = 'src/pdb.cs\npdb/readme.txt\n_rels/.rels\n';

  assert.equal(listingHasPdb(listing), false);
});

test('listingHasPdb treats an empty or missing listing as no symbols', () => {
  assert.equal(listingHasPdb(''), false);
  assert.equal(listingHasPdb(null), false);
});

test('listingHasPdb ignores surrounding whitespace and case', () => {
  assert.equal(listingHasPdb('  lib/net10.0/Lyntai.Core.PDB  \n'), true);
});

/** A minimal but REAL zip (stored, no compression), built by hand so the test needs no fixture binary. */
function zip(entries) {
  const locals = [];
  const central = [];
  let offset = 0;
  for (const [name, body] of entries) {
    const n = Buffer.from(name, 'utf8');
    const d = Buffer.from(body, 'utf8');
    const lh = Buffer.alloc(30);
    lh.writeUInt32LE(0x04034b50, 0);
    lh.writeUInt16LE(n.length, 26);
    locals.push(lh, n, d);

    const ch = Buffer.alloc(46);
    ch.writeUInt32LE(0x02014b50, 0);
    ch.writeUInt32LE(d.length, 20);
    ch.writeUInt32LE(d.length, 24);
    ch.writeUInt16LE(n.length, 28);
    ch.writeUInt32LE(offset, 42);
    central.push(ch, n);
    offset += 30 + n.length + d.length;
  }
  const cd = Buffer.concat(central);
  const eocd = Buffer.alloc(22);
  eocd.writeUInt32LE(0x06054b50, 0);
  eocd.writeUInt16LE(entries.length, 8);
  eocd.writeUInt16LE(entries.length, 10);
  eocd.writeUInt32LE(cd.length, 12);
  eocd.writeUInt32LE(offset, 16);
  return Buffer.concat([Buffer.concat(locals), cd, eocd]);
}

test('lists every entry name', () => {
  const names = zipEntryNames(zip([['lib/net10.0/Lyntai.Core.pdb', 'x'], ['_rels/.rels', 'y']]));
  assert.deepEqual(names, ['lib/net10.0/Lyntai.Core.pdb', '_rels/.rels']);
});

test('a symbol package carrying a PDB is recognised', () => {
  assert.ok(listingHasPdb(zipEntryNames(zip([['lib/net10.0/Lyntai.Core.pdb', 'x']])).join('\n')));
});

test('one carrying NO pdb is not — the defect this step exists to catch', () => {
  assert.ok(!listingHasPdb(zipEntryNames(zip([['_rels/.rels', 'y'], ['Lyntai.nuspec', 'z']])).join('\n')));
});

test('an unreadable buffer yields NO names, so the caller can fail closed', () => {
  // The whole point of the rewrite: `tar -tf` returned a non-zero status on this machine for every
  // snupkg (GNU tar cannot read zip), the call site skipped the check on non-zero, and the step printed
  // its ✓ anyway. An empty result must be distinguishable from "checked and fine".
  assert.deepEqual(zipEntryNames(Buffer.from('not a zip at all')), []);
  assert.deepEqual(zipEntryNames(Buffer.alloc(0)), []);
  assert.deepEqual(zipEntryNames(null), []);
});

// The cache every restore answers from. A folder that is not there is an empty cache; a probe that failed is not, and taking the one for the other
// would leave an older package of the same version in place.

test('globalPackagesFolder takes the folder the probe names, whether or not anything was ever restored into it', (t) => {
  const dir = makeTree();
  t.after(() => removeTree(dir));
  const absent = join(dir, 'never made', 'packages');
  assert.equal(globalPackagesFolder({ status: 0, stdout: `global-packages: ${absent}\r\n` }), absent);
  assert.equal(globalPackagesFolder({ status: 0, stdout: `a notice\nglobal-packages: ${dir}\n` }), dir);
});

test('globalPackagesFolder names nothing where the probe failed or did not say', () => {
  const folder = join(import.meta.dirname, 'packages');
  assert.equal(globalPackagesFolder({ status: 1, stdout: "error: 'NUGET_PACKAGES' must contain an absolute path 'rel/packages'.\n" }), null);
  assert.equal(globalPackagesFolder({ status: 1, stdout: `global-packages: ${folder}\n` }), null);
  assert.equal(globalPackagesFolder({ status: null, stdout: null }), null);   // there is no dotnet to ask
  assert.equal(globalPackagesFolder({ status: 0, stdout: '' }), null);
  assert.equal(globalPackagesFolder({ status: 0, stdout: `${folder}\n` }), null);
  assert.equal(globalPackagesFolder({ status: 0, stdout: `global-packages: \n${folder}\n` }), null);
  assert.equal(globalPackagesFolder({ status: 0, stdout: 'global-packages: rel/packages\n' }), null);
});

test('evictVersion takes this version of every Lyntai package out of the cache, and nothing else', (t) => {
  const dir = makeTree(Object.fromEntries(['lyntai/9.9.9-x', 'lyntai.core/9.9.9-x', 'lyntai.core/3.5.3', 'lyntaix/9.9.9-x', 'npgsql/9.9.9-x'].map((p) => [`${p}/a.nupkg`, ''])));
  t.after(() => removeTree(dir));
  assert.equal(evictVersion(dir, '9.9.9-x'), 2);
  assert.deepEqual(['lyntai/9.9.9-x', 'lyntai.core/9.9.9-x', 'lyntai.core/3.5.3', 'lyntaix/9.9.9-x', 'npgsql/9.9.9-x'].filter((p) => existsSync(join(dir, p))),
    ['lyntai.core/3.5.3', 'lyntaix/9.9.9-x', 'npgsql/9.9.9-x']);
  assert.equal(evictVersion(dir, '9.9.9-x'), 0);
});

test('evictVersion finds nothing in a cache that was never made, leaves the making to NuGet, and refuses one it cannot read', (t) => {
  const dir = makeTree({ 'a-file': '' });
  t.after(() => removeTree(dir));
  assert.equal(evictVersion(join(dir, 'packages'), '9.9.9-x'), 0);
  assert.equal(existsSync(join(dir, 'packages')), false);
  assert.throws(() => evictVersion(join(dir, 'a-file'), '9.9.9-x'), { code: 'ENOTDIR' });
});

// The guide's starting programs. What goes wrong silently here is a program that is never run, so each shape that would
// drop one is asserted to throw instead.

const guide = (marker, install = 'dotnet add package Lyntai.Providers.Basic   # a comment') =>
  ['## Start', '```bash', install, '```', '', marker, '<!-- compile-given: string[] args; -->', '```csharp', 'using Lyntai;', '```', ''].join('\n');

test('guidePaths takes a marked program with the packages the page tells a reader to install', () => {
  assert.deepEqual(guidePaths(guide('<!-- smoke: text -->')),
    [{ id: 'text', packages: ['Lyntai.Providers.Basic'], program: 'using Lyntai;\n' }]);
});

test('guidePaths takes the projects a reader is told to reference, and lends them to no later program', () => {
  const page = guide('<!-- smoke: own -->', 'dotnet add reference ../Recipe/Own.csproj\ndotnet add package Lyntai.Core');
  assert.deepEqual(guidePaths(page), [{ id: 'own', packages: ['Lyntai.Core'], references: ['../Recipe/Own.csproj'], program: 'using Lyntai;\n' }]);
  assert.equal(guidePaths(page + guide('<!-- smoke: next -->'))[1].references, undefined);
});

test('candidateVersion is the same for the same content in any order, and another for any change', () => {
  const prints = [['src/a.cs', '1'], ['README.md', '2']];
  const version = candidateVersion(new Map(prints));
  assert.match(version, /^9\.9\.9-candidate\.h[0-9a-f]{12}$/);
  assert.equal(candidateVersion(new Map(prints.toReversed())), version);
  assert.notEqual(candidateVersion(new Map([['src/a.cs', '1'], ['README.md', '3']])), version);
  assert.notEqual(candidateVersion(new Map([['src/b.cs', '1'], ['README.md', '2']])), version);
  assert.throws(() => candidateVersion(new Map()), /nothing to pack/);
});

test('candidateFiles tells a stranger the exact version for every Lyntai package and for the recipe, and what it was made from', () => {
  const files = candidateFiles({ version: '9.9.9-x', packages: ['Lyntai.Tools.Mcp', 'A.B'], commit: 'abc', changed: 2, checked: { runs: { text: 1 } } });
  assert.match(files['Directory.Build.props'], /<LyntaiVersion>9\.9\.9-x<\/LyntaiVersion>/);
  assert.match(files['README.md'], /^dotnet add package Lyntai\.Tools\.Mcp --version 9\.9\.9-x$/m);
  assert.match(files['README.md'], /^dotnet add package A\.B$/m);
  assert.match(files['README.md'], /`abc` with 2 changed files on top[\s\S]*`text` \(1\)/);
  assert.match(files['nuget.config'], /value="packages"/);
});

test('candidateFaults names a package that is not the one the candidate was made with, one too many and one too few', () => {
  const sha256 = { 'A.nupkg': '1', 'B.nupkg': '2' };
  assert.deepEqual(candidateFaults({ sha256 }, { 'A.nupkg': '1', 'B.nupkg': '2' }), []);
  assert.deepEqual(candidateFaults({ sha256 }, { 'A.nupkg': '9', 'C.nupkg': '3' }), ['changed: A.nupkg', 'missing: B.nupkg', 'not of it: C.nupkg']);
  assert.throws(() => candidateFaults({}, {}), /no checksums/);
});

test('onPostgres moves the one database of a program and the package it comes from, and nothing else of the page', () => {
  const page = { id: 'own', packages: ['Lyntai.Tools.Mcp', 'Lyntai.Storage.Sqlite'], references: ['../R.csproj'], program: 'cfg.UseSqliteStorage("a.db").AddMemory();\n' };
  assert.deepEqual(onPostgres(page), { ...page, packages: ['Lyntai.Tools.Mcp', 'Lyntai.Storage.Postgres'],
    program: 'cfg.UsePostgresStorage(Environment.GetEnvironmentVariable("SMOKE_POSTGRES")!).AddMemory();\n' });
});

test('onPostgres leaves a program that keeps nothing in SQLite, and refuses one it cannot move whole', () => {
  const plain = { id: 'text', packages: ['Lyntai.Providers.Basic'], program: 'using Lyntai;\n' };
  assert.equal(onPostgres(plain), null);
  assert.equal(onPostgres({ id: 'import', packages: ['Lyntai.Storage.Sqlite'], program: 'SqliteDatabaseImport.Run("old.db"); x.UseSqliteStorage("app.db");' }), null);
  assert.throws(() => onPostgres({ id: 'two', packages: ['Lyntai.Storage.Sqlite'], program: 'x.UseSqliteStorage("a.db"); y.UseSqliteStorage("b.db");' }), /'two' opens 2 SQLite databases/);
  assert.throws(() => onPostgres({ id: 'none', packages: ['Lyntai.Storage.Sqlite'], program: 'x.UseSqliteStorage(path);' }), /'none' opens 0 SQLite databases/);
});

test('the live guides have the three whole paths a PostgreSQL run is for', () => {
  const live = guidePaths(GUIDES.map((g) => readFileSync(new URL(`../../../${g}`, import.meta.url), 'utf8')).join('\n'));
  assert.deepEqual(live.filter((p) => onPostgres(p)).map((p) => p.id), ['takeover', 'restart', 'embedded']);
});

test('guidePaths ignores a program nothing marked', () => {
  assert.deepEqual(guidePaths(guide('')), []);
});

test('guidePaths refuses a marker with no package above it, no program under it, or a name already used', () => {
  assert.throws(() => guidePaths(guide('<!-- smoke: text -->', 'npm install')), /names no package/);
  assert.throws(() => guidePaths('```bash\ndotnet add package Lyntai\n```\n<!-- smoke: text -->\nprose\n'), /no csharp program/);
  assert.throws(() => guidePaths(guide('<!-- smoke: text -->') + guide('<!-- smoke: text -->')), /marked twice/);
});

test('guidePaths never lends one program the packages of the section before it', () => {
  const next = guide('<!-- smoke: next -->').split('\n').filter((l) => !/bash|dotnet/.test(l)).join('\n');
  assert.throws(() => guidePaths(guide('<!-- smoke: text -->') + next), /names no package/);
});

test('guidePaths never lends one document the packages the one before it ended on', () => {
  const next = `# Another guide\n${guide('<!-- smoke: next -->').split('\n').filter((l) => !/^#|bash|dotnet/.test(l)).join('\n')}`;
  assert.throws(() => guidePaths(`## End\n\`\`\`bash\ndotnet add package Lyntai\n\`\`\`\n${next}`), /names no package/);
});

test('the live guides mark the programs the release check runs, the two whole paths among them', () => {
  const live = guidePaths(GUIDES.map((g) => readFileSync(new URL(`../../../${g}`, import.meta.url), 'utf8')).join('\n'));
  assert.deepEqual(live.map((p) => p.id), ['text', 'memory', 'agent', 'modules', 'import', 'session', 'takeover', 'restart', 'embedded']);
  assert.ok(live.every((p) => p.packages.length > 0 && !p.packages.includes('Lyntai')), 'a starting program installs its own packages and not the whole set');
});

test('runFault passes a run that printed what it had to, as often as it had to', () => {
  assert.equal(runFault({ status: 0, out: 'one\n[turn ended]\n[turn ended]\n' }, { says: [/^one$/m], never: /two/, times: [[/^\[turn ended\]$/m, 2]] }), null);
  assert.equal(runFault({ status: 0, out: '' }, {}), null);
});

test('runFault names an exit, a missing line, a forbidden one, and one printed too often or too seldom', () => {
  assert.match(runFault({ status: 3, out: 'one' }, { says: /one/ }), /exited 3/);
  assert.match(runFault({ status: 0, out: 'one' }, { says: [/one/, /two/] }), /never printed \/two\//);
  assert.match(runFault({ status: 0, out: 'one two' }, { says: /one/, never: /two/ }), /printed \/two\//);
  assert.match(runFault({ status: 0, out: 'end\nend\n' }, { times: [[/^end$/m, 1]] }), /2 times, not 1/);
  assert.match(runFault({ status: 0, out: 'end\n' }, { times: [[/^end$/m, 0]] }), /1 times, not 0/);
});

test('runFault takes a run that was to be killed only where it did not end by itself', () => {
  assert.equal(runFault({ status: null, out: '[tool]\n' }, { killOn: /\[tool\]/, says: /tool/ }), null);
  assert.match(runFault({ status: 0, out: '[tool]\n' }, { killOn: /\[tool\]/ }), /ended by itself with 0/);
  assert.match(runFault({ status: null, out: '' }, { killOn: /\[tool\]/, says: /tool/ }), /never printed/);
  assert.match(runFault({ status: null, out: '' }, {}), /exited null/);
});

test('samplePackages names the package for each project a sample references, and what it installs itself', () => {
  const recipe = '<ProjectReference Include="..\\..\\..\\src\\Lyntai.Core\\Lyntai.Core.csproj" />';
  const host = '<ProjectReference Include="Recipe\\Own.csproj" />\n<ProjectReference Include="../../src/Lyntai.Storage.Basic/Lyntai.Storage.Basic.csproj" />\n<PackageReference Include="A.B" />';
  assert.deepEqual(samplePackages([recipe, host]), ['Lyntai.Core', 'Lyntai.Storage.Basic', 'A.B']);
  assert.throws(() => samplePackages(['<PackageReference Include="A.B" />']), /references no Lyntai project/);
});

test('pinnedVersion reads the exact id and refuses one that is not pinned', () => {
  const props = '<PackageVersion Include="A.B.Abstractions" Version="1.0.0" />\n<PackageVersion Include="A.B" Version="2.0.0" />';
  assert.equal(pinnedVersion(props, 'A.B'), '2.0.0');
  assert.throws(() => pinnedVersion(props, 'A.C'), /pins no version for A\.C/);
});
