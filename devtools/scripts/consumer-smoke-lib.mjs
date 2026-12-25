// The pure steps of `consumer-smoke`, extracted so they can be tested without paying for the minutes.
//
// consumer-smoke resists the usual treatment: the thing worth testing IS the pack → restore → build → run,
// and a seam that stubbed the pack would test the bookkeeping and none of the risk. That reasoning is right
// about the PROCESS and wrong about these two steps, which are pure string work sitting inside it — and
// each fails SILENTLY when wrong, turning a real check into a green run that verified nothing. Those are
// exactly the ones worth pinning; the rest is honestly left to the live process. `evictVersion` is the one step here
// that touches a disk, and fails as silently: a package it left behind is tested in place of the one just packed.

import { createHash } from 'node:crypto';
import { existsSync, readdirSync, rmSync } from 'node:fs';
import path from 'node:path';

/// Whether a symbol package's archive listing carries a PDB.
///
/// An empty `.snupkg` is pushed automatically beside its `.nupkg` and offered to nuget.org's symbol
/// validation for nothing — a real defect this guard found on the new bundle before 2.0.1, where a package
/// shipping no assembly produced a symbol package with no PDB.
///
/// Matches a `.pdb` ENTRY rather than the substring anywhere in the listing. A listing mentioning `pdb` in
/// a directory name or a source file called `pdb.cs` would otherwise pass a package that carries no symbols
/// at all — a false PASS, which is the direction that matters for a guard.
export function listingHasPdb(listing) {
  return (listing ?? '').split('\n').some((line) => line.trim().toLowerCase().endsWith('.pdb'));
}

/**
 * Entry names inside a zip archive (a `.snupkg` is one), read from its CENTRAL DIRECTORY.
 *
 * This replaced `tar -tf`, which was never able to do the job on this machine and failed in the permissive
 * direction for the whole life of the check. The call site read `if (listing.status === 0 && !hasPdb)` — so
 * a tar that could not open the archive skipped the check and the step printed its ✓ regardless. Measured
 * 2026-08-15: GNU tar 1.35 is what is installed here, GNU tar cannot read zip at all (`tar -tf` on a zip
 * exits 2, "This does not look like a tar archive"), and the comment beside the call asserted the opposite —
 * it assumed bsdtar. So the release gate's symbol-package check had never once run here.
 *
 * Reading the archive directly removes the dependency rather than swapping it for another guess about which
 * tar is installed. The central directory is the authority on what an archive contains: scanning for local
 * file headers instead would also match a name inside compressed DATA, and would miss nothing only by luck.
 */
export function zipEntryNames(buffer) {
  const names = [];
  if (!buffer || buffer.length < 22) return names;

  // Locate the End of Central Directory record, which is last and variable-length (it may carry a comment),
  // so it is found by scanning BACKWARDS for its signature rather than assumed to be at a fixed offset.
  const EOCD = 0x06054b50;
  let eocd = -1;
  for (let i = buffer.length - 22; i >= 0; i--) {
    if (buffer.readUInt32LE(i) === EOCD) { eocd = i; break; }
  }
  if (eocd < 0) return names;

  const count = buffer.readUInt16LE(eocd + 10);
  let at = buffer.readUInt32LE(eocd + 16);

  for (let i = 0; i < count && at + 46 <= buffer.length; i++) {
    if (buffer.readUInt32LE(at) !== 0x02014b50) break;   // not a central-directory header: stop rather than guess
    const nameLen = buffer.readUInt16LE(at + 28);
    const extraLen = buffer.readUInt16LE(at + 30);
    const commentLen = buffer.readUInt16LE(at + 32);
    names.push(buffer.toString('utf8', at + 46, at + 46 + nameLen));
    at += 46 + nameLen + extraLen + commentLen;
  }
  return names;
}

/**
 * The folder a finished `dotnet nuget locals global-packages --list` names, or null where it does not say: it failed, which it tells on stdout
 * too, or named no whole path. Whether the folder is there is not asked: NuGet makes it at the first restore.
 */
export function globalPackagesFolder({ status, stdout }) {
  const folder = status === 0 ? /global-packages:[ \t]*(\S.*)/i.exec(stdout ?? '')?.[1].trim() : null;
  return folder && path.isAbsolute(folder) ? folder : null;
}

/** Takes this version of every Lyntai package out of the cache and says how many there were: none where the cache was never made. One that cannot be read throws. */
export function evictVersion(globalPackages, version) {
  let ids;
  try { ids = readdirSync(globalPackages); } catch (e) { if (e.code === 'ENOENT') return 0; throw e; }
  const cached = ids.filter((id) => /^lyntai(\.|$)/.test(id)).map((id) => path.join(globalPackages, id, version)).filter((folder) => existsSync(folder));
  for (const folder of cached) rmSync(folder, { recursive: true, force: true });
  return cached.length;
}

/** The documents whose marked programs the check runs. */
export const GUIDES = ['docs/guide.md', 'docs/agent-sessions.md', 'docs/memory.md', 'samples/Lyntai.EmbeddedAssistant/README.md'];

/**
 * What a finished run shows to be wrong, or null: its exit, a line it had to print (`says`), one it must not (`never`), and how
 * often one appears (`times`, pairs of a pattern and a count), which is how "one end a turn" is held and not only "an end".
 * A run that is to be killed (`killOn`, the line it dies at) must not have ended by itself: a check whose kill came too late
 * would otherwise pass as the crash it never made.
 */
export function runFault({ status, out }, { says = [], never, times = [], killOn }) {
  if (killOn) { if (status !== null) return `ended by itself with ${status}, before it could be killed at ${killOn}`; }
  else if (status !== 0) return `exited ${status}`;
  const missing = [says].flat().find((line) => !line.test(out));
  if (missing) return `never printed ${missing}`;
  if (never?.test(out)) return `printed ${never}`;
  for (const [line, count] of times) {
    const found = [...out.matchAll(new RegExp(line.source, [...new Set(`${line.flags}g`)].join('')))].length;
    if (found !== count) return `printed ${line} ${found} times, not ${count}`;
  }
  return null;
}

/**
 * The programs the guides tell a reader to copy, each with the packages it tells them to install.
 *
 * A `<!-- smoke: id -->` comment marks one; its packages are the `dotnet add package` lines of the ```bash fence above it, so
 * the check installs what the page says and a package the page forgot fails here and not at a reader's desk. Its `dotnet add reference`
 * lines, where it has any, are the projects a reader copies beside the program. A marker with
 * no program or no package under it throws: a path silently dropped would read as a path that passed.
 */
export function guidePaths(markdown) {
  const lines = (markdown ?? '').replace(/\r\n/g, '\n').split('\n');
  const paths = [];
  let packages = [];
  let references = [];
  for (let i = 0; i < lines.length; i++) {
    if (/^##? /.test(lines[i])) [packages, references] = [[], []];   // a section's own, and a document's where several are read as one
    if (lines[i].trim() === '```bash') {
      const end = lines.indexOf('```', i + 1);
      [packages, references] = ['package', 'reference'].map((what) => lines.slice(i + 1, end).map((l) => new RegExp(`^dotnet add ${what} (\\S+)`).exec(l)?.[1]).filter(Boolean));
      i = end;
      continue;
    }
    const marker = /^<!--\s*smoke:\s*([\w-]+)\s*-->$/.exec(lines[i]);
    if (!marker) continue;
    const id = marker[1];
    let at = i + 1;
    while (/^\s*$|^<!--.*-->$/.test(lines[at] ?? '')) at++;
    const end = lines.indexOf('```', at + 1);
    if (lines[at] !== '```csharp' || end < 0) throw new Error(`smoke path '${id}' has no csharp program under it`);
    if (packages.length === 0) throw new Error(`smoke path '${id}' names no package to install`);
    if (paths.some((p) => p.id === id)) throw new Error(`smoke path '${id}' is marked twice`);
    paths.push({ id, packages, ...(references.length > 0 ? { references } : {}), program: lines.slice(at + 1, end).join('\n') + '\n' });
    [packages, references] = [[], []];
    i = end;
  }
  return paths;
}

/** The packages that stand for the projects a sample references, so the sample can be built as a consumer would build it. */
export function samplePackages(csprojs) {
  const text = csprojs.join('\n');
  const own = [...text.matchAll(/<ProjectReference Include="[^"]*[\\/]src[\\/][^"]*[\\/]([\w.]+)\.csproj"/g)].map((m) => m[1]);
  const others = [...text.matchAll(/<PackageReference Include="([^"]+)"/g)].map((m) => m[1]);
  if (own.length === 0) throw new Error('the sample references no Lyntai project, so building it from packages would prove nothing');
  return [...new Set([...own, ...others])];
}

/**
 * The version of a kept candidate, from the fingerprint of everything that is packed. NuGet never fetches a version twice, so packages of other
 * content under one version would be answered from its cache. It is above every release on purpose: an application that also names a released
 * Lyntai gets the candidate, or a refusal, and never the older code in silence.
 */
export function candidateVersion(fingerprint) {
  if (!fingerprint?.size) throw new Error('nothing to pack was found, so the candidate has no content to be named after');
  const hash = createHash('sha256');
  for (const [file, print] of [...fingerprint].sort(([a], [b]) => (a < b ? -1 : 1))) hash.update(`${file}\0${print}\n`);
  return `9.9.9-candidate.h${hash.digest('hex').slice(0, 12)}`;   // the letter: a part of digits alone may not begin with a zero
}

/** What is wrong with the packages of a kept candidate, by the checksums it was kept with: `found` is each file there with its own. */
export function candidateFaults({ sha256 }, found) {
  if (!sha256 || Object.keys(sha256).length === 0) throw new Error('the candidate has no checksums, so nobody can say these are the packages that were checked');
  return [
    ...Object.entries(sha256).filter(([name, sum]) => found[name] !== sum).map(([name]) => `${name in found ? 'changed' : 'missing'}: ${name}`),
    ...Object.keys(found).filter((name) => !(name in sha256)).map((name) => `not of it: ${name}`),
  ];
}

/**
 * A program of the guides as an application on PostgreSQL has it: its one `UseSqliteStorage("...")` and the package that brings it. Null for a program that keeps
 * nothing in SQLite, and for one that imports a SQLite file, which is what it is about. The connection comes in `SMOKE_POSTGRES`. One that opens no database by
 * name, or two, throws: moved in part it would still be a SQLite run, under PostgreSQL's name.
 */
export function onPostgres(path) {
  if (!path.packages.includes('Lyntai.Storage.Sqlite') || !path.program || path.program.includes('SqliteDatabaseImport')) return null;
  const open = /\bUseSqliteStorage\("[^"]*"\)/g;
  const count = [...path.program.matchAll(open)].length;
  if (count !== 1) throw new Error(`smoke path '${path.id}' opens ${count} SQLite databases by name, so it cannot be run on PostgreSQL as it is`);
  return {
    ...path, packages: path.packages.map((id) => (id === 'Lyntai.Storage.Sqlite' ? 'Lyntai.Storage.Postgres' : id)),
    program: path.program.replace(open, 'UsePostgresStorage(Environment.GetEnvironmentVariable("SMOKE_POSTGRES")!)'),
  };
}

/** The files that make a folder of packages something a stranger can start from, by name. */
export function candidateFiles({ version, sha256 = {}, program = '', packages = [], commit = '', changed = 0, checked = {} }) {
  const add = packages.map((id) => `dotnet add package ${id}${id.startsWith('Lyntai') ? ` --version ${version}` : ''}`).join('\n');
  return {
    'Directory.Build.props': `<Project>\n  <PropertyGroup><LyntaiVersion>${version}</LyntaiVersion></PropertyGroup>\n</Project>\n`,
    'nuget.config': `<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="lyntai-candidate" value="packages" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
`,
    'Program.cs.txt': program,
    'candidate.json': `${JSON.stringify({ version, commit, changedFilesOnTopOfCommit: changed, checked, sha256 }, null, 2)}\n`,
    'README.md': `# Lyntai ${version}

Packages made from a working tree and not released: ${changed > 0 ? `commit \`${commit}\` with ${changed} changed files on top` : `commit \`${commit}\``}. The version is made from the content and names no release.

Copy this folder anywhere and start in it. An application of your own goes beside \`Recipe\`, or takes \`nuget.config\`, \`Directory.Build.props\` and \`Recipe\` with it; the path in
\`nuget.config\` is relative to that file.

\`\`\`bash
dotnet new console -o MyApp
cd MyApp
dotnet add reference ../Recipe/Lyntai.EmbeddedAssistant.Recipe.csproj
${add}
\`\`\`

\`Program.cs.txt\` is a whole application to put in place of \`MyApp/Program.cs\`. What each part does, and the limits, are in \`samples/Lyntai.EmbeddedAssistant/README.md\` of the repository.

Before these packages were kept, the release check installed them in new applications and ran: ${Object.entries(checked.runs ?? {}).map(([id, runs]) => `\`${id}\` (${runs})`).join(', ')}.
The agents and the model in it were stand-ins. \`candidate.json\` has the checksums, and when and on what it ran.
`,
  };
}

/** The version `src/Directory.Packages.props` pins for a package that is not Lyntai's own. */
export function pinnedVersion(packagesProps, id) {
  const version = new RegExp(`Include="${id.replaceAll('.', '\\.')}"\\s+Version="([^"]+)"`).exec(packagesProps ?? '')?.[1];
  if (!version) throw new Error(`src/Directory.Packages.props pins no version for ${id}`);
  return version;
}
