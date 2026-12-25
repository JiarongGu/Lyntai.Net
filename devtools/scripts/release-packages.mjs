// release-packages — which packages a release publishes, at which version, with the checksum of each file.
//
//   node devtools/dev.mjs release-packages <folder> [--version X.Y.Z]
//
// The release workflow asks it of what it packed, before anything is sent; a person asks it of the folder the
// packages of a rehearsal were downloaded to (`docs/GATES.md` §The release workflow). It fails on a set that is not
// whole or not at one version, because the push sends whatever lies in the folder. It writes nothing but the summary
// page of a GitHub run.
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import { packableProjects } from './check-packages.mjs';

const here = fileURLToPath(import.meta.url);

/**
 * The files of a folder against the packages the repository makes. Without a `version`, it is the one of
 * `Lyntai.Core`, which every other package is built on; undefined when that is not there either.
 */
export function releaseSet(projects, files, version = undefined) {
  const at = (version ?? files.map((f) => /^Lyntai\.Core\.(\d.*)\.nupkg$/.exec(f)?.[1]).find(Boolean))
    ?.replace(/\+.*$/, '');   // NuGet leaves build metadata out of a file's name
  const expected = projects.flatMap((p) => [`${p.id}.${at}.nupkg`, ...(p.shipsAssembly ? [`${p.id}.${at}.snupkg`] : [])]);
  return {
    version: at,
    missing: expected.filter((f) => !files.includes(f)),
    unexpected: files.filter((f) => /\.s?nupkg$/.test(f) && !expected.includes(f)),
  };
}

/** @returns {number} the exit code */
export function releasePackages({ repo, folder, version, log = console.log, error = console.error, summaryPage = undefined }) {
  const files = fs.existsSync(folder) ? fs.readdirSync(folder).sort() : [];
  const projects = packableProjects(repo);
  const set = releaseSet(projects, files, version);
  if (!set.version || projects.length === 0) {
    error(`release-packages: ✗ no Lyntai.Core package in ${folder}, so there is no set to look at`);
    return 1;
  }
  if (set.missing.length + set.unexpected.length > 0) {
    error(`release-packages: ✗ ${folder} is not the ${projects.length} packages of this repository at ${set.version}`);
    for (const f of set.missing) error(`  missing: ${f}`);
    for (const f of set.unexpected) error(`  not of it: ${f}`);
    return 1;
  }
  const lines = files.filter((f) => /\.s?nupkg$/.test(f))
    .map((f) => `${crypto.createHash('sha256').update(fs.readFileSync(path.join(folder, f))).digest('hex')}  ${f}`);
  const said = `${projects.length} package${projects.length === 1 ? '' : 's'} at ${set.version}`;
  log(`release-packages: ${said}, each with its symbols where it ships an assembly ✓`);
  for (const line of lines) log(`  ${line}`);
  if (summaryPage) fs.appendFileSync(summaryPage, `## ${said}\n\n\`\`\`\n${lines.join('\n')}\n\`\`\`\n\n`);
  return 0;
}

// CLI entry point — a thin wrapper, so importing this module for a test runs nothing.
if (import.meta.main ?? (process.argv[1] && path.resolve(process.argv[1]) === here)) {
  const [folder, flag, version] = process.argv.slice(2);
  if (!folder || folder.startsWith('--') || (flag && (flag !== '--version' || !version))) {
    console.error('usage: node devtools/dev.mjs release-packages <folder> [--version X.Y.Z]');
    process.exitCode = 1;
  } else {
    process.exitCode = releasePackages({
      repo: path.resolve(path.dirname(here), '..', '..'), folder, version, summaryPage: process.env.GITHUB_STEP_SUMMARY,
    });
  }
}
