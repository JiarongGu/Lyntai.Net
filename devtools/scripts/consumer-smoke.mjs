// consumer-smoke — prove the PACKAGES work, from the outside, the way a consumer meets them.
//
// Everything else in `verify` tests the repo: project references, one solution, one build. That never exercises
// what is actually shipped — the nuspecs, the dependency groups, whether the bundle restores, whether the public
// API is reachable through a PackageReference. This packs to a scratch feed under a throwaway version, restores a
// fresh console app against it, compiles against the real surface, and runs it.
//
// It earned its place: run by hand once before 2.0.1 it found two defects nothing else could — an empty symbol
// package on the new bundle (no assembly, so no PDB, offered to nuget.org's symbol validation for nothing) and a
// backend reporting AuthFailed instead of NotConfigured when unconfigured, which the new cooldown then punished.
//
// Then it does the same with each program the guide tells a reader to start from (`docs/guide.md`, "Start with only what
// you use"), installing only what the page names: text against a stand-in server, memory written by one process and read by
// the next, an agent session against a stand-in agent, and the application that joins them. And with the two whole paths the
// longer guides print: one agent session from start to close (`docs/agent-sessions.md`), with every process of the agent looked
// for from outside afterwards, and a fact corrected, read back and withdrawn across restarts (`docs/memory.md`). And with the two
// together, killed in the middle of a step and gone on with, by the same agent and by another; and the sample assistant, built
// from the packages in place of the projects it references. And an application that comes from 3.5.3, whose database it imports. No
// model, network or sign-in.
//
// `--paths` packs just the packages those programs install and runs them alone, for a change to the page or to what it uses.
// `--candidate` runs everything and keeps the very packages it ran under `publish/candidate/<version>` (D435); `--from <folder>` runs such a kept one, and
// `--postgres` puts the server `LYNTAI_SMOKE_POSTGRES` names in SQLite's place (D436, `docs/GATES.md`). Nothing is stamped or sent.
//
// NOT part of `verify`: it packs every package, so it is minutes. Run it before a release, or after touching packaging (a csproj, a dependency, the bundle).
import { spawn, spawnSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import { asked as callIn } from './_mcp-client.mjs';
import { repoFiles } from './_repo-files.mjs';
import { fingerprintDrift, fingerprintTree } from './_tree-fingerprint.mjs';

// The two pure steps INSIDE this process that fail silently when wrong live in `consumer-smoke-lib.mjs`
// and are unit-tested there. This file stays a linear script: the thing worth testing here IS the
// pack/restore/build/run, and a seam that stubbed the pack would test the bookkeeping and none of the risk.
import { GUIDES, candidateFaults, candidateFiles, candidateVersion, evictVersion, globalPackagesFolder, guidePaths, listingHasPdb, onPostgres, pinnedVersion, runFault, samplePackages, zipEntryNames } from './consumer-smoke-lib.mjs';

const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const work = path.join(repo, 'devtools', '_consumer-smoke');   // git-ignored scratch, per the repo convention
const step = (m) => console.log(`consumer-smoke: ${m}`);
const sh = (exe, argv, cwd) => spawnSync(exe, argv, { cwd, encoding: 'utf8', shell: false });

const pathsOnly = process.argv.includes('--paths');
const keep = process.argv.includes('--candidate');
const from = process.argv.includes('--from') ? path.resolve(process.argv[process.argv.indexOf('--from') + 1] ?? '') : null;
const server = process.argv.includes('--postgres') ? process.env.LYNTAI_SMOKE_POSTGRES ?? '' : null;
const candidate = from && JSON.parse(fs.readFileSync(path.join(from, 'candidate.json'), 'utf8'));
const recipe = 'samples/Lyntai.EmbeddedAssistant/Recipe';
const packed = keep ? repoFiles(repo).filter((f) => /^(src\/|README\.md$|docs\/assets\/)/.test(f) || f.startsWith(`${recipe}/`)) : [];
const before = fingerprintTree(repo, packed);
const version = candidate?.version ?? (keep ? candidateVersion(before) : '9.9.9-smoke');
const paths = guidePaths(GUIDES.map((guide) => fs.readFileSync(path.join(repo, guide), 'utf8')).join('\n'));
if (from) paths.find((p) => p.id === 'embedded').program = fs.readFileSync(path.join(from, 'Program.cs.txt'), 'utf8');
const ported = new Set();   // the programs that run on PostgreSQL
if (server !== null) for (const [i, p] of paths.entries()) if (onPostgres(p)) { paths[i] = onPostgres(p); ported.add(p.id); }

// The sample assistant as an application of its own: its host's sources where they lie, packages for the projects it references, and the recipe as
// its page says to take it, a copy beside the application.
const sample = path.join(repo, 'samples', 'Lyntai.EmbeddedAssistant');
paths.push({
  id: 'assistant', sources: [`${sample}/Host/*.cs`], references: ['../Recipe/Lyntai.EmbeddedAssistant.Recipe.csproj'],
  packages: samplePackages([fs.readFileSync(path.join(sample, 'Lyntai.EmbeddedAssistant.csproj'), 'utf8')]),
});

if (keep && (pathsOnly || from || server !== null)) { console.error('consumer-smoke: ✗ --candidate keeps what the whole check ran: leave --paths, --from and --postgres out'); process.exit(1); }
if (server === '') { console.error('consumer-smoke: ✗ --postgres needs a server: set LYNTAI_SMOKE_POSTGRES to an Npgsql connection string whose user may create databases'); process.exit(1); }

const bail = (msg, extra) => {
  console.error(`consumer-smoke: ✗ ${msg}`);
  if (extra) console.error(extra.split('\n').filter((l) => /error|warn|Unable|not found/i.test(l)).slice(0, 12).join('\n'));
  process.exit(1);
};

fs.rmSync(work, { recursive: true, force: true });
fs.mkdirSync(path.join(work, 'app'), { recursive: true });

// ---- 1. pack every package under a throwaway version --------------------------------------------------
// A distinct version matters: packing as the CURRENT version lets NuGet serve an already-cached copy of the
// same version from a previous real release, and the smoke then silently tests the OLD package. That happened.
const sha256Of = (file) => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
if (from) {
  const kept = path.join(from, 'packages');
  const faults = candidateFaults(candidate, Object.fromEntries(fs.readdirSync(kept).map((f) => [f, sha256Of(path.join(kept, f))])));
  if (faults.length > 0) bail(`these are not the packages ${version} was checked with:\n  ${faults.join('\n  ')}`);
  fs.mkdirSync(path.join(work, 'feed'));
  for (const f of fs.readdirSync(kept)) fs.copyFileSync(path.join(kept, f), path.join(work, 'feed', f));
  step(`${version}, kept on ${candidate.checked.system}: every checksum holds ✓`);
} else step(`packing ${version} to a scratch feed`);
// Core first: every other package is built on it, and two packs that build it at once would race for its output.
const own = ['Lyntai.Core', ...new Set(paths.flatMap((p) => p.packages).filter((id) => id.startsWith('Lyntai.') && id !== 'Lyntai.Core'))];
for (const target of from ? [] : pathsOnly ? own.map((id) => `src/${id}/${id}.csproj`) : ['Lyntai.slnx']) {
  const made = sh('dotnet', ['pack', target, '-c', 'Release', `-p:Version=${version}`,
    '-o', path.join(work, 'feed'), '-v', 'quiet'], repo);
  if (made.status !== 0) bail(`pack failed: ${target}`, made.stdout);
}

const feed = fs.readdirSync(path.join(work, 'feed'));
const nupkgs = feed.filter((f) => f.endsWith('.nupkg'));
const snupkgs = feed.filter((f) => f.endsWith('.snupkg'));
step(`${nupkgs.length} packages, ${snupkgs.length} symbol packages`);

// ---- 1b. evict this version from the GLOBAL package cache ---------------------------------------------
// The throwaway version is a constant, so the first run of it populates ~/.nuget/packages/lyntai.*/9.9.9-smoke —
// and NuGet never re-extracts a version it already has. Every later run then silently restores the FIRST run's
// packages and reports success about code it never compiled against. Caught when a newly-added public method
// was "missing" from a package that demonstrably contained it. Evict this version of every Lyntai id, one that is
// packed no more included, rather than isolating NUGET_PACKAGES: third-party dependencies stay cached and the
// smoke stays minutes, not tens.
const locals = sh('dotnet', ['nuget', 'locals', 'global-packages', '--list'], repo);
const globalPackages = globalPackagesFolder(locals);
if (!globalPackages)
  bail(`could not locate the NuGet global-packages folder: ${[locals.error?.message, locals.stdout, locals.stderr].map((said) => said?.trim()).filter(Boolean).join('\n') || `dotnet exited ${locals.status} and said nothing`}`);

const evict = () => {
  try { return evictVersion(globalPackages, version); } catch (e) { return bail(`could not take ${version} out of the NuGet global-packages folder: ${e.message}`); }
};
step(`evicted ${evict()} stale ${version} package(s) from the global cache ✓`);

// ---- 2. every symbol package must carry a PDB ---------------------------------------------------------
// An empty .snupkg is pushed automatically alongside its .nupkg and offered to symbol validation for nothing.
// Fail-closed both ways, because this is the RELEASE gate and a tick here is the last thing anyone reads
// before publishing. Zero symbol packages means the pack step produced none — an empty loop that printed the
// same ✓ as a genuine pass — and a `tar` that cannot read the archive means the PDB was never inspected. The
// old form skipped on `status !== 0` and then announced success, so a missing or incompatible tar silently
// downgraded this to a no-op on exactly the machine where symbol packages are hardest to get right.
if (snupkgs.length === 0)
  bail('no symbol packages were produced — nothing to check, so this step proves nothing about PDBs');

for (const s of snupkgs) {
  // Read the archive's own entry table — see zipEntryNames for why this no longer shells out to tar.
  const entries = zipEntryNames(fs.readFileSync(path.join(work, 'feed', s)));
  if (entries.length === 0)
    bail(`could not read any entry from ${s} — the PDB check cannot run, so it must not report success`);
  if (!listingHasPdb(entries.join('\n')))
    bail(`${s} contains no PDB — set <IncludeSymbols>false</IncludeSymbols> on a package that ships no assembly`);
}
step(`every symbol package carries a PDB ✓ (${snupkgs.length} checked)`);

// ---- 3. a fresh consumer app, restored from the feed --------------------------------------------------
const nugetConfig = `<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="smoke" value="${path.join(work, 'feed')}" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
`;
const app = path.join(work, 'app');
if (!pathsOnly) {   // its body keeps the margin, since most of it is the text of the files it writes
fs.writeFileSync(path.join(app, 'nuget.config'), nugetConfig);
fs.writeFileSync(path.join(app, 'app.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Lyntai" Version="${version}" />
    <PackageReference Include="Lyntai.Storage.Sqlite" Version="${version}" />
  </ItemGroup>
</Project>
`);
// Deliberately exercises the BUNDLE — file storage included, which nothing compiles against unless it is called —
// plus one opt-in package, and asserts behaviour rather than just compiling:
// an unconfigured backend must report a verdict a host can act on, never throw and never invent a result.
fs.writeFileSync(path.join(app, 'Program.cs'), `using Lyntai;
using Lyntai.Agents;
using Lyntai.Inference;
using Lyntai.Storage;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLyntai(cfg => cfg
    .AddOllamaProvider(model: "qwen3:4b")
    .UseSqliteStorage(Path.Combine(Path.GetTempPath(), $"lyntai-smoke-{Guid.NewGuid():N}.db"))
    // BaseUrl blank deliberately: the assertion below is that an UNCONFIGURED backend reports a verdict a host
    // can act on. It registers a named HttpClient, so Microsoft.Extensions.Http has to have travelled too.
    .AddHttpProvider("unset", o => { o.BaseUrl = ""; o.Produces = ProviderKinds.Vector; }));
using var sp = services.BuildServiceProvider();

// the front door and its decorator chain resolve through the PACKAGE graph
var client = sp.GetRequiredService<ITextClient>();
if (client is null) throw new Exception("no ITextClient");

// the tool contract lives in Core and is reachable from the bundle
_ = sp.GetServices<ITool>().Count();

// storage came from an opt-in package alongside the bundle
if (sp.GetRequiredService<IKeyValueStore>() is null) throw new Exception("no IKeyValueStore");

// an unconfigured backend, reached through the package graph, answers with a verdict rather than a throw
var unset = sp.GetServices<IModelProvider>().OfType<IVectorProvider>().Single(p => p.Id == "unset");
var embedded = await unset.CallAsync(new VectorRequest(["a red square"]));
if (embedded.Verdict != ProviderVerdict.NotConfigured)
    throw new Exception($"unconfigured embedder reported {embedded.Verdict}, expected NotConfigured");

// file storage is a BUNDLE member that registers nothing until a root is named: one container writes, the next
// reads it back — which also proves disposing the first released its hold on the root
var root = Path.Combine(Path.GetTempPath(), $"lyntai-smoke-{Guid.NewGuid():N}");
foreach (var write in new[] { true, false })
{
    var fileServices = new ServiceCollection();
    fileServices.AddLyntai(cfg => cfg.UseFileSystemStorage(o => o.Root = root));
    using var files = fileServices.BuildServiceProvider();
    var kv = files.GetRequiredService<IKeyValueStore>();
    if (write) await kv.SetAsync("smoke", "persisted");
    else if (await kv.GetAsync("smoke") != "persisted") throw new Exception("file storage lost its own write");
}
Directory.Delete(root, recursive: true);

Console.WriteLine("CONSUMER SMOKE OK");
`);

step('restoring the app against the scratch feed');
const restored = sh('dotnet', ['restore', '-v', 'quiet'], app);
if (restored.status !== 0) bail('restore failed — a nuspec or dependency group is wrong', restored.stdout);

step('building against the shipped public surface');
const built = sh('dotnet', ['build', '-c', 'Release', '-v', 'quiet', '--no-restore'], app);
if (built.status !== 0) bail('the consumer app does not compile against the packages', built.stdout);

step('running it');
const ran = sh('dotnet', ['run', '-c', 'Release', '--no-build', '--no-restore'], app);
if (ran.status !== 0 || !/CONSUMER SMOKE OK/.test(ran.stdout ?? ''))
  bail('the consumer app failed at runtime', (ran.stdout ?? '') + (ran.stderr ?? ''));
}

// ---- 4. the programs the guide starts a reader from, each with only its own packages ------------------
const LIMIT_MS = 120_000;   // a program that hangs is a failure to report, not a check that never ends
/** `stdin` null leaves the console open and silent; `typeAt` types a line there, `killOn` ends the program and `meanwhile` does something
 * beside it, once it has printed that. */
const run = (exe, argv, cwd, env, stdin = '', { killOn, typeAt, meanwhile } = {}) => new Promise((resolve) => {
  const child = spawn(exe, argv, { cwd, env: { ...process.env, ...env }, shell: false, timeout: LIMIT_MS, windowsHide: true });
  let out = '';
  let beside;   // undefined: what the others wait for was never printed
  child.stdin.on('error', () => {});   // a program that never reads its console may be gone before this is written
  if (stdin !== null && !typeAt) child.stdin.end(stdin);   // null: a person who is there and has not answered
  child.stdout.on('data', (d) => {
    out += d;
    if (killOn?.test(out)) child.kill('SIGKILL');   // no goodbye: the program is not told
    if (typeAt?.[0].test(out) && !child.stdin.writableEnded) child.stdin.end(typeAt[1]);
    if (meanwhile && !beside && meanwhile[0].test(out)) beside = meanwhile[1]();
  });
  child.stderr.on('data', (d) => { out += d; });
  child.on('error', (e) => resolve({ status: -1, out: String(e) }));
  child.on('close', async (status) => resolve({ status, out, beside: await beside }));
});

/** What the stand-in model says: the tool the message asks for at its end (`CALL <tool> <json>`), but never for one it is told was begun before; what a tool
 * answered; else the last line it was given, and which model it was asked for. */
const think = ({ model, messages, tools }) => {
  const said = messages.at(-1).content;
  const line = said.trimEnd().split('\n').at(-1);
  if (messages.at(-1).role === 'tool') return { content: `It said: ${said}` };
  const call = tools && !said.includes('\n# The message below was begun before') ? callIn(line) : null;
  return call ? { content: null, tool_calls: [{ id: `call_${messages.length}`, type: 'function', function: { name: call.tool, arguments: JSON.stringify(call.args) } }] }
    : { content: `${model} answers: ${line}` };
};

// A server that speaks just enough of OpenAI's schema for that.
const model = http.createServer((request, response) => {
  let body = '';
  request.on('data', (d) => { body += d; });
  request.on('end', () => {
    const thought = request.url.endsWith('/chat/completions') ? think(JSON.parse(body)) : null;
    response.writeHead(thought ? 200 : 404, { 'content-type': 'application/json' });
    response.end(JSON.stringify(thought
      ? { choices: [{ index: 0, finish_reason: thought.tool_calls ? 'tool_calls' : 'stop', message: { role: 'assistant', ...thought } }] }
      : { error: { message: 'not here' } }));
  });
});
await new Promise((resolve) => model.listen(0, '127.0.0.1', resolve));
const chat = { CHAT_URL: `http://127.0.0.1:${model.address().port}`, CHAT_MODEL: 'stand-in' };

// The agents' own command names, first on PATH and answered by the stand-in the tests use.
const bin = path.join(work, 'bin');
fs.mkdirSync(bin, { recursive: true });
const stub = path.join(repo, 'devtools', 'scripts', 'acp-stub.mjs');
for (const name of ['claude-agent-acp', 'codex-acp']) {
  fs.writeFileSync(path.join(bin, `${name}.cmd`), `@"${process.execPath}" "${stub}" %*\r\n`);
  fs.writeFileSync(path.join(bin, name), `#!/bin/sh\nexec "${process.execPath}" "${stub}" "$@"\n`, { mode: 0o755 });
}
// The `claude` CLI is named by variable and not by PATH: a check that missed the stand-in would start a person's signed-in agent.
const cli = {
  LYNTAI_PROVIDER_CMD: `"${process.execPath}" "${path.join(repo, 'devtools', 'scripts', 'claude-stub.mjs')}"`,
  LYNTAI_CLAUDE_STUB_HOME: path.join(work, 'takeover-conversations'), LYNTAI_CLAUDE_STUB_ACTS: path.join(work, 'takeover-acts'),
};
const PATH = Object.keys(process.env).find((k) => k.toUpperCase() === 'PATH') ?? 'PATH';
const agents = { [PATH]: `${bin}${path.delimiter}${process.env[PATH] ?? ''}` };

const alive = (pid) => { try { process.kill(pid, 0); return true; } catch (e) { return e.code === 'EPERM'; } };

/** The agent processes a finished program left behind, given a moment: the system may still be ending a killed one. */
const leftBehind = async (pidFile) => {
  const pids = fs.existsSync(pidFile) ? fs.readFileSync(pidFile, 'utf8').split('\n').filter(Boolean).map(Number) : [];
  for (let wait = 0; wait < 20 && pids.some(alive); wait++) await new Promise((done) => setTimeout(done, 100));
  return { started: pids.length, left: pids.filter(alive) };
};

/** Every file under a folder that still holds the words, in either encoding a store may write them in. */
const holding = (dir, words) => fs.readdirSync(dir, { recursive: true, withFileTypes: true })
  .filter((f) => f.isFile() && !/[\\/](bin|obj)([\\/]|$)/.test(f.parentPath))
  .map((f) => path.join(f.parentPath, f.name))
  .filter((f) => { const held = fs.readFileSync(f); return held.includes(words) || held.includes(Buffer.from(words, 'utf16le')); });

// What each program is run with and what it must print. A run is a process of its own, so a second run finds only what the
// first left on disk. `processes` is how many the agent's side started; none of them may be left, whatever the count.
const OLD_DATABASE = 'tests/Lyntai.Tests/Storage/OldDatabases/lyntai-3.5.3.db';
const RUNS = {
  text: [{ args: ['ping'], env: chat, says: /^stand-in answers: ping$/m }],
  memory: [
    { args: ['add', '我的猫叫 Momo'] },
    { args: ['add', 'The spare key is with Mei'] },
    { args: ['find', '猫叫什么名字'], says: /Momo/, never: /Mei/ },
    { args: ['find', 'spare key'], says: /with Mei/, never: /Momo/ },
  ],
  agent: [
    { args: ['ping'], env: agents, says: /ping[\s\S]*session acp-stub-session-1/ },
    { args: ['and again', 'acp-stub-session-1'], env: agents, says: /and again[\s\S]*session acp-stub-session-1/ },
  ],
  modules: [
    { args: ['claude', 'Which database holds the orders?'], env: agents, says: /Which database holds the orders/, never: /^from /m },
    { args: ['codex', 'Which database holds the orders?'], env: agents, says: /^from .+, by claude$/m },
  ],
  session: [
    // leave given once, a cost once stated, three turns on one process
    { args: ['ping', 'PERMISSION_TURN fix the typo', 'COST_TURN'], env: agents, stdin: 'y\n', processes: 1,
      says: [/reply: ping$/m, /^\[may it: Edit hello\.txt\? y\/n\]$/m, /^permission: allow-once$/m, /^\[cost so far 0\.42 USD\]$/m, /^\[agent closed: run-disposed\] ?$/m],
      times: [[/^\[turn ended\]$/m, 3], [/^\[cost unknown\]$/m, 2], [/^\[turn failed/m, 0]] },
    // a restart carries the conversation on, and leave refused is refused
    { args: ['and again', 'PERMISSION_TURN'], env: agents, stdin: 'n\n', processes: 1, asked: ['session/resume'],
      says: [/reply: and again$/m, /^permission: reject-once$/m], times: [[/^\[turn ended\]$/m, 2]] },
    // a turn stopped, and the next words in a new process of the same conversation
    { args: ['SLOW_TURN', 'after the stop'], env: { ...agents, TURN_SECONDS: '1' }, processes: 2, asked: ['session/cancel', 'session/resume'],
      says: [/^\[turn failed: cancelled, Fatal, prompt Taken\]/m, /reply: after the stop$/m], times: [[/^\[turn (failed|ended)/m, 2], [/^\[agent closed/m, 2]] },
    // stopped while a person has not answered: the request is withdrawn and nothing runs
    { args: ['PERMISSION_TURN'], env: { ...agents, TURN_SECONDS: '1' }, silent: true, processes: 1, asked: ['session/cancel'],
      says: [/^\[may it: Edit hello\.txt/m, /^permission: cancelled$/m], never: /allow-once|reject-once/, times: [[/^\[turn (failed|ended)/m, 1]] },
    // each kind of failure, and whether the prompt had been delivered
    { args: ['LIMIT_CLAUDE', 'go on'], env: agents, processes: 1,
      says: [/^\[turn failed: jsonrpc-error, Limit, prompt Taken\]/m, /reply: go on$/m], times: [[/^\[turn (failed|ended)/m, 2]] },
    { args: ['DIE_EARLY', 'go on'], env: agents, processes: 2,
      says: [/^\[turn failed: [^,]+, Fatal, prompt NeverSent\]/m, /reply: go on$/m], times: [[/^\[turn (failed|ended)/m, 2]] },
    { args: ['DIE_AFTER_TOOL', 'go on'], env: agents, processes: 2,
      says: [/^\[tool: execute\]$/m, /^\[turn failed: [^,]+, Fatal, prompt Uncertain\]/m, /reply: go on$/m], times: [[/^\[turn (failed|ended)/m, 2]] },
    { args: ['ping'], env: { ...agents, LYNTAI_ACP_STUB_AUTH: 'out' }, processes: 1,
      says: [/^\[turn failed: [^,]+, Access, prompt NeverSent\]/m], times: [[/^\[turn (failed|ended)/m, 1]] },
    // an agent that will not stop is killed, and the command it left running goes with it
    { args: ['LEAVES_CHILD IGNORE_CANCEL', 'after the kill'], env: { ...agents, TURN_SECONDS: '1' }, processes: 3,
      says: [/^\[turn failed: run-over, Fatal, prompt Taken\]/m, /reply: after the kill$/m], times: [[/^\[turn (failed|ended)/m, 2]] },
  ],
  restart: [
    { args: ['note', 'people', 'letter, 5 January', '2026-01-01', 'Mei lives in Paris'], keep: 'paris', held: ['lives in Paris', 'letter, 5 January'] },   // or `gone` below would hold of a place nobody looked in
    { args: ['note', 'keys', 'Mei, by phone', '2026-01-10', 'The spare key is under the blue pot'] },
    { args: ['correct', '{paris}', 'people', 'postcard, 3 March', '2026-03-01', 'Mei lives in Berlin'], keep: 'berlin' },
    { args: ['now', 'Mei lives'], says: [/Mei lives in Berlin \| postcard, 3 March \| 2026-03-01 to now$/m], never: /Paris/ },
    { args: ['then', '2026-02-01', 'Mei lives'], says: [/Mei lives in Paris \| letter, 5 January \| 2026-01-01 to 2026-03-01$/m], never: /Berlin/ },
    { args: ['history', 'Mei lives'], says: [/Paris \| letter, 5 January \| 2026-01-01 to 2026-03-01\r?\n[\s\S]*Berlin \| postcard, 3 March \| 2026-03-01 to now/] },
    // corrected once already: refused, nothing written, and what holds is unmoved
    { args: ['correct', '{paris}', 'people', 'a guess', '2026-04-01', 'Mei lives in Rome'], says: [/^not written: /m] },
    { args: ['history', 'Mei lives'], says: [/Berlin/], never: /Rome/ },
    { args: ['withdraw', 'people'] },
    { args: ['now', 'Mei lives'], never: /Paris|Berlin/ },
    { args: ['then', '2026-02-01', 'Mei lives'], never: /Paris|Berlin/ },
    { args: ['now', 'spare key'], says: [/blue pot/], never: /Paris|Berlin/ },
    { args: ['history', 'Mei lives Paris Berlin'], never: /Paris|Berlin/, gone: ['lives in Paris', 'lives in Berlin', 'postcard, 3 March'] },
  ],
  // `acts` is how often the agent's tool has done its work in the world by then, counted from outside, and `lines` how many lines a file of the
  // application's holds, or the .txt files of a folder, which is how often its own has; `atOnce` is how many processes do the same together, and `putBack` puts its
  // database back afterwards as it was before; `meanwhile` is what other processes do while this one runs; `sent` and `unsent` are what the
  // agent was told, read from its own log, where a line break is written \\n and a quote \\"
  // a database the released 3.5.3 wrote stands where the application had it; the second run finds the new one and imports nothing
  import: [
    { args: ['spare key'], place: { 'app.db': OLD_DATABASE },
      says: [/^brought \d\d rows$/m, /^left 2 in lyntai_job: not finished/m, /^left 1 in bookings: not Lyntai's/m, /^\[2\] The spare key of the hall is with Tom now, not with Mei\. \(letter of 9 March\)$/m] },
    { args: ['备用钥匙'], same: { 'app.db': OLD_DATABASE }, says: [/^\[5\] /m], never: /^brought|^left/m },
  ],
  takeover: [
    { args: ['say', 'Mei', 'chat, 3 March', 'The letters go to 60 people'], keep: 'sixty', kept: /^\[(e\d+)\] Mei/m },
    { args: ['learn', 'letter of the hall, 1 March', 'The hall wants a deposit of 80'] },
    // a long step beats many times: one call, one answer, and the cost the agent stated
    { args: ['ask', 'claude', 'Mei', 'Send the letters. LONG_TOOL'], env: cli, acts: 1, processes: 1, sent: [/\(Mei, [-\d]+, from chat, 3 March\) The letters go to 60 people/, /mcp__lyntai__\*/],
      says: [/^\[a new conversation: NoConversation\]$/m, /^\[done, cost 0\.012 USD\]$/m], times: [[/^\[tool: Bash/m, 1]] },
    { args: ['correct', '{sixty}', 'Mei', 'The letters go to 90 people, not 60'] },
    // the same agent goes on in its own conversation: it hears what is new, with the words that no longer hold
    { args: ['ask', 'claude', 'Mei', 'How many is that?'], env: cli, acts: 1, sent: [/"--resume","conversation-1"/, /replaces \\"The letters go to 60 people\\": The letters go to 90 people, not 60/],
      unsent: /R-17/, says: [/^\[goes on with conversation-1\]$/m] },
    // stopped by the person in the middle of a step
    { args: ['ask', 'claude', 'Mei', 'Send the second round. LONG_TOOL_HANGS'], env: cli, typeAt: [/^\[tool: Bash.*\]/m, 'stop\n'], acts: 2, processes: 1, says: [/^\[stopped, cost unknown\]$/m], unsent: /SESSION CONTEXT/ },
    { args: ['history'], says: [/^\[e\d+\] claude: \(the turn was stopped before it ended\) \(never finished\)$/m], keep: 'stopped', kept: /^\[(e\d+)\] claude: Bash .*send-letters.*\(never finished\)$/m },
    // another maker's agent takes over: told what was asked, corrected, done, not known and left, and it looks the project's memory up itself
    { args: ['ask', 'codex', 'Tom', 'What does the hall want? LOOKUP hall deposit'], env: { ...agents, ...cli, LYNTAI_ACP_STUB_CAPS: 'load,resume,http' }, acts: 2, processes: 1, asked: ['session/new'],
      sent: [/\] \(Mei, [-\d]+\) Send the letters\./, /asked of claude, and no finished answer is recorded\) Send the second round\./, /\(Mei, [-\d]+, in place of e\d+\) The letters go to 90 people, not 60/,
        /BEGUN AND NEVER ANSWERED[^[]*\[e\d+\] \(claude, [-\d]+, call toolu_\d+\) Bash [^\n]*?send-letters/, /send-letters\\"\} -> sent, receipt R-17/, /\[ \] tell the hall/, /FILES in [^\n]*handed/],
      unsent: /go to 60 people/,
      says: [/^\[a new conversation: ProviderChanged\]$/m, /^\[tool: search, call call_l\]$/m, /found: .*deposit of 80.*letter of the hall, 1 March/, /^\[done, cost unknown\]$/m] },
    // somebody looked: from here on it is a thing known, with who said so
    { args: ['correct', '{stopped}', 'Tom', 'The second letters did go out, I saw them'] },
    // the application is killed while a tool of its OWN runs, which had already done its work: the agent goes with it
    { args: ['ask', 'claude', 'Mei', 'Send the thanks too. CALL send_letters {"to":"all"}'], env: { ...cli, POST_SECONDS: '60' }, killOn: /^\[the letters are in the box\]/m, acts: 2, processes: 1,
      lines: { 'sent.txt': 1 }, says: [/^\[tool: mcp__lyntai__send_letters, call toolu_\d+\]$/m], never: /stopped|done|failed/,
      sent: [/lyntai: notes_lookup|notes_lookup \{[^\n]*?deposit of 80/, /\(Tom, [-\d]+, on Bash [^)]*\) The second letters did go out, I saw them/], unsent: /NEVER ANSWERED/ },
    // the application starts again, finds what was left off, and nobody is at work on it
    { args: ['left'], says: [/^\[letters: nobody is at work on it\]$/m, /^\[e\d+\] Mei to claude: Send the thanks too\./m, /^\[e\d+\] claude: send_letters \{"to":"all"\} \(never finished\)$/m, /^\[ \] tell the hall$/m] },
    // another maker's agent goes on with no new words: the application has looked its own call up, and nothing is sent again
    { args: ['go', 'codex', 'Tom'], env: { ...agents, ...cli, LYNTAI_ACP_STUB_CAPS: 'load,resume,http' }, acts: 2, lines: { 'sent.txt': 1 },
      sent: [/\(the application, [-\d]+, call toolu_\d+\) send_letters \{\\"to\\":\\"all\\"\} -> sent, receipt 1/, /asked of claude, and no finished answer is recorded\) Send the thanks too\./, /NEW REQUEST FROM THE HOST\\nNobody has asked for anything new/],
      unsent: /NEVER ANSWERED/, says: [/^\[done, cost unknown\]$/m] },
    { args: ['left'], says: [/^\[ \] tell the hall$/m], never: /never finished|Send the thanks too/ },
    // two at once: the second is refused and told who is at work, asks for the work, and has it once the step has answered
    { args: ['ask', 'claude', 'Mei', 'Send the last invitations. LONG_TOOL_THINKS'], env: { ...cli, LYNTAI_CLAUDE_STUB_BEATS: '40' }, acts: 3, processes: 1, says: [/^\[let go, cost unknown\] The work was handed over, as Tom asked\.$/m],
      meanwhile: [/^\[tool: Bash.*\]/m, [
        { args: ['ask', 'codex', 'Tom', 'Let me.'], env: agents, says: [/^\[not begun\] claude is at work on it for Mei since [-\d]+ [:\d]+, in process \d+ on /m] },
        { args: ['left'], says: [/^\[letters: claude is at work on it\]$/m] },
        { args: ['hand-over', 'Tom'], says: [/^\[nobody is at work on it\]$/m] },
      ]] },
    { args: ['go', 'codex', 'Tom'], env: { ...agents, ...cli, LYNTAI_ACP_STUB_CAPS: 'load,resume,http' }, acts: 3,
      sent: [/\(handed over, as Tom asked\)/, /asked of claude, and no finished answer is recorded\) Send the last invitations\./], unsent: /NEVER ANSWERED|Let me\./, says: [/^\[done, cost unknown\]$/m] },
    // killed in the middle of a step of the AGENT's own, which nobody can look up
    { args: ['ask', 'claude', 'Tom', 'Send the last ones. LONG_TOOL_HANGS'], env: cli, acts: 4, processes: 1, killOn: /^\[tool: Bash.*\]/m, unsent: /NEVER ANSWERED/,
      says: [/^\[a new conversation: ProviderChanged\]$/m], never: /stopped|done|failed/ },
    // and nothing is run again: the same conversation, and one step nobody knows the end of
    { args: ['ask', 'claude', 'Tom', 'What now?'], env: cli, acts: 4, sent: [/"--resume","conversation-4"/, /BEGUN AND NEVER ANSWERED[^\n]*?send-letters/], unsent: /Tom/, says: [/^\[goes on with conversation-4\]$/m] },
    // a conversation the agent no longer has: nothing was delivered, so the same turn starts a new one from the record
    { args: ['ask', 'claude', 'Tom', 'Still there?'], env: { ...cli, LYNTAI_CLAUDE_STUB_HOME: path.join(work, 'takeover-elsewhere') }, acts: 4, processes: 2, lines: { 'sent.txt': 1 },
      sent: [/The letters go to 90 people, not 60/, /R-17/, /\(Tom, [-\d]+, asked of claude, and no finished answer is recorded\) Send the last ones\./], says: [/^\[goes on with conversation-4\]$/m, /^\[done, cost 0\.012 USD\]$/m], never: /failed/ },
    // people ask for more while an agent is at work: kept at once, a message that comes twice once, and the one at work is not told
    { args: ['ask', 'claude', 'Mei', 'Send the posters. LONG_TOOL_THINKS'], env: cli, acts: 5, processes: 1, says: [/^\[let go, cost unknown\] The work was handed over, as Tom asked\.$/m], unsent: /Tell the hall too/,
      meanwhile: [/^\[tool: Bash.*\]/m, [
        { args: ['post', 'Mei', 'm-1', 'Tell the hall too. CALL send_letters {"to":"hall"}'], says: [/^\[r\d+: Waiting\]$/m], keep: 'posted' },
        { args: ['post', 'Mei', 'm-1', 'Tell the hall too. CALL send_letters {"to":"hall"}'], says: [/^\[r\d+: Waiting\]$/m] },
        { args: ['post', 'Tom', 'm-2', 'How many went out?'], says: [/^\[r\d+: Waiting\]$/m] },
        { args: ['work', 'codex'], env: agents, says: [/^\[not begun\] claude is at work on it for Mei since/m] },
        { args: ['hand-over', 'Tom'], says: [/^\[nobody is at work on it\]$/m] },
      ]] },
    // what was let go comes first, then the oldest that waits; the application is killed in that one, once its own tool has done the work
    { args: ['work', 'claude'], env: { ...cli, POST_SECONDS: '60' }, killOn: /^\[the letters are in the box\]/m, acts: 5, processes: 2, lines: { 'sent.txt': 2, answers: 0 },
      sent: [/Nobody has asked for anything new/, /Tell the hall too\./], times: [[/^\[done, cost 0\.012 USD\]$/m, 1]], never: /failed/ },
    // it starts again, cannot tell whether it had kept the message, and keeps it once more
    { args: ['post', 'Mei', 'm-1', 'Tell the hall too. CALL send_letters {"to":"hall"}'], says: [/^\[r\d+: Begun\]$/m] },
    { args: ['left'], says: [/^\[r\d+: Begun\] Mei: Tell the hall too\./m, /^\[r\d+: Waiting\] Tom: How many went out\?$/m], times: [[/^\[r\d+: /m, 2]] },
    // another maker's agent finishes the first and answers the second; each answer goes to whoever asked, and nothing is sent again
    { args: ['work', 'codex'], env: { ...agents, ...cli, LYNTAI_ACP_STUB_CAPS: 'load,resume,http' }, acts: 5, processes: 2, lines: { 'sent.txt': 2, answers: 2 },
      sent: [/send_letters \{\\"to\\":\\"hall\\"\} -> sent, receipt 2/, /no finished answer to it is recorded:\\nTell the hall too\./, /How many went out\?/], times: [[/^\[done, cost unknown\]$/m, 2]] },
    { args: ['post', 'Mei', 'm-1', 'Tell the hall too. CALL send_letters {"to":"hall"}'], says: [/^\[r\d+: Closed\]$/m] },
    // answered, and the application ended before anybody was told: the answer is handed back and no agent is asked again
    { args: ['post', 'Tom', 'm-3', 'Is that all?'], says: [/^\[r\d+: Waiting\]$/m] },
    { args: ['go', 'claude', 'Tom'], env: cli, acts: 5, processes: 1, lines: { answers: 2 }, says: [/^\[done, cost 0\.012 USD\]$/m] },
    { args: ['left'], says: [/^\[r\d+: Answered\] Tom: Is that all\?$/m], times: [[/^\[r\d+: /m, 1]] },
    // four processes have it in hand at once, and it is there once
    { args: ['work', 'codex'], env: agents, atOnce: 4, putBack: true, processes: 0, lines: { 'sent.txt': 2, answers: 3 }, never: /done|failed|not begun/ },
    // the record as it was before that: what a kill between telling and closing leaves. The answer is handed over again, and is there once still
    { args: ['left'], says: [/^\[r\d+: Answered\] Tom: Is that all\?$/m] },
    { args: ['work', 'claude'], env: cli, processes: 0, lines: { 'sent.txt': 2, answers: 3 } },
    { args: ['left'], never: /Is that all/ },
    { args: ['history'], says: [/^\[e\d+\] Mei: The letters go to 60 people \(until \[e\d+\]\)$/m, /^\[e\d+\] Mei: The letters go to 90 people, not 60$/m] },
  ],
  // the application its page gives a stranger, on a database several processes share: `lines` of loans.txt is how often a tool of its own acted
  embedded: [
    { args: ['bring', 'Mei', 'Rules', 'Bring it back clean.'] },
    // more is asked while a message is answered: whoever brought it is turned away, and the one at work answers both
    { args: ['ask', 'Mei', 'm-1', 'Lend it. CALL loan_add {"tool":"drill","to":"Mei"}'], env: { ...chat, LOAN_SECONDS: '10' }, stdin: 'y\n', lines: { 'loans.txt': 1 }, never: /already ran|a moment ago/,
      says: [/^To Mei, m-1, from the model: It said: drill to Mei$/m, /^To Tom, m-2, from the model: It said: drill to Mei$/m],
      meanwhile: [/^\[written down: drill/m, [{ args: ['ask', 'Tom', 'm-2', 'Who has what? CALL loans_list {}'], env: chat, says: [/^Somebody else is at work on it/m], never: /^To /m }]] },
    // killed when it has acted and nobody was told: the next start looks the call up, and nothing is asked or done again
    { args: ['ask', 'Mei', 'm-3', 'And one more. CALL loan_add {"tool":"ladder","to":"Mei"}'], env: { ...chat, LOAN_SECONDS: '60' }, stdin: 'y\n', killOn: /^\[written down: ladder/m, never: /^To /m },
    { args: ['answer'], env: chat, says: [/^To Mei, m-3, from the model: /m], never: /y\/N|written down/, lines: { 'loans.txt': 2 } },
    // given to an agent while a tool runs: the tool finishes, the message gets one reply, and an agent that would do it again is seen to
    { args: ['ask', 'Mei', 'm-4', 'The saw too. CALL loan_add {"tool":"saw","to":"Mei"}'], env: { ...chat, LOAN_SECONDS: '10' }, stdin: 'y\n', never: /^To /m,
      meanwhile: [/^\[written down: saw/m, [{ args: ['hand', 'Tom', 'claude'], env: { ...chat, ...cli, LYNTAI_CLAUDE_STUB_HOME: path.join(work, 'embedded-conversations') }, stdin: 'n\n', processes: 1, lines: { 'loans.txt': 3 },
        says: [/^Run loan_add .* For this message it already ran: loan_add .* -> saw to Mei\. \[y\/N\]$/m, /^To Mei, m-4, from claude: /m], sent: [/You help the volunteers of a tool library/, /Bring it back clean/, /Do nothing again that is already done/] }]] },
    // the application dies under the agent, in the middle of its own tool, and the model gets the matter back
    { args: ['ask', 'Tom', 'm-5', 'A rake. CALL loan_add {"tool":"rake","to":"Tom"}'], env: { ...chat, ...cli, LYNTAI_CLAUDE_STUB_HOME: path.join(work, 'embedded-conversations'), LOAN_SECONDS: '60' }, stdin: 'y\n', processes: 1, killOn: /^\[written down: rake/m },
    { args: ['hand', 'Mei', 'own'], env: chat, says: [/^To Tom, m-5, from the model: /m], never: /y\/N|written down/, processes: 0, lines: { 'loans.txt': 4 } },
    { args: ['hand', 'Mei', 'codex'], env: { ...chat, ...agents }, processes: 0 },
    { args: ['ask', 'Tom', 'm-6', 'What is out? CALL loans_list {}'], env: { ...chat, ...agents, LYNTAI_ACP_STUB_CAPS: 'load,resume,http' }, processes: 1, says: [/^To Tom, m-6, from codex: found: drill to Mei\r?\nladder to Mei\r?\nsaw to Mei\r?\nrake to Tom$/m] },
    { args: ['hand', 'Mei', 'own'], env: chat },
    { args: ['ask', 'Mei', 'm-1', 'Lend it. CALL loan_add {"tool":"drill","to":"Mei"}'], env: chat, never: /\S/, lines: { 'loans.txt': 4 } },
    { args: ['open'], never: /\S/ },
  ],
  assistant: [
    { args: ['check'], says: [/^All of it held\.$/m, /^ok {5}whoever goes on is told of the step/m] },
    // its console, each start a process of its own: the matter goes from the model to one maker's agent, to another's, and back, and is told from the
    // desk each time. The agents are the doors' own, on stand-ins, and reach the desk and the calendar over MCP
    { args: ['--data', 'hall'], stdin: '/bring Letter | We can sing on 7 March.\nWhich evening can the choir have the hall?\n', processes: 0, says: [/^7 March: the choir can sing then \[1\]/m] },
    { args: ['--data', 'hall'], stdin: '/agent claude\n', processes: 0, says: [/^claude goes on from here\.$/m] },
    { args: ['--data', 'hall'], env: { ...cli, LYNTAI_CLAUDE_STUB_HOME: path.join(work, 'assistant-conversations') }, stdin: 'What is booked? CALL calendar_list {}\n', processes: 1, says: [/^To Mei, ".*", from claude:$/m, /^It said: No evening is booked\.$/m],
      sent: [/mcp__lyntai__\*/, /You help the volunteers of a village hall/, /We can sing on 7 March/, /# The latest answers given here that still hold/], unsent: /SESSION CONTEXT/ },
    { args: ['--data', 'hall'], stdin: '/agent codex\n', processes: 0, says: [/^codex goes on from here\.$/m] },
    { args: ['--data', 'hall'], env: { ...agents, LYNTAI_ACP_STUB_CAPS: 'load,resume,http' }, stdin: 'And the letter? CALL desk_find {"words":"sing"}\n', processes: 1,
      says: [/^To Mei, ".*", from codex:$/m, /\[1\] Letter: We can sing on 7 March/], sent: [/calendar_list \{\} -> No evening is booked/, /You help the volunteers of a village hall/] },
    { args: ['--data', 'hall'], stdin: '/agent own\n', processes: 0, says: [/^Your own model goes on from here\.$/m] },
    { args: ['--data', 'hall'], stdin: 'Where do we stand?\n', processes: 0, says: [/^To Mei, "Where do we stand\?":$/m, /nothing booked for the choir/] },
  ],
};
const unmatched = [...paths.map((p) => p.id), ...Object.keys(RUNS)].filter((id) => !RUNS[id] || !paths.some((p) => p.id === id));
if (unmatched.length > 0) bail(`${GUIDES.join(', ')} and this check name different programs: ${unmatched.join(', ')}`);

const pins = fs.readFileSync(path.join(repo, 'src', 'Directory.Packages.props'), 'utf8');

// A program on PostgreSQL has a database to itself. It is made and dropped by a small application over the same packages, so nothing else has to be installed, and
// only a database made here is ever dropped.
const databases = new Map([...ported].map((id) => [id, null]));
const databasesDir = path.join(work, 'databases');
const onServer = async (...args) => {
  const { status, out } = await run('dotnet', [path.join('bin', 'Release', 'net10.0', 'databases.dll'), ...args], databasesDir, { SMOKE_POSTGRES: server });
  if (status !== 0) throw new Error(`PostgreSQL would not ${args[0]}: ${out}`);
  return out.trim();
};
if (ported.size > 0) {
  fs.mkdirSync(databasesDir);
  fs.writeFileSync(path.join(databasesDir, 'nuget.config'), nugetConfig);
  fs.writeFileSync(path.join(databasesDir, 'databases.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup><PackageReference Include="Lyntai.Storage.Postgres" Version="${version}" /></ItemGroup>
</Project>
`);
  fs.writeFileSync(path.join(databasesDir, 'Program.cs'), `using Npgsql;

// version      make <name>: prints how to connect to it      copy <name> <of>      drop <name>      holding <name> <words>: the tables that have them in a row
string On(string database) => new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("SMOKE_POSTGRES")!) { Database = database, PersistSecurityInfo = true }.ConnectionString;
async Task<List<string>> AskAsync(string at, string sql, string? words = null)
{
    await using var source = NpgsqlDataSource.Create(at);
    await using var command = source.CreateCommand(sql);
    if (words is not null) command.Parameters.AddWithValue("words", words);
    await using var rows = await command.ExecuteReaderAsync();
    var found = new List<string>();
    while (await rows.ReadAsync()) found.Add(rows.GetValue(0).ToString()!);
    return found;
}

var server = Environment.GetEnvironmentVariable("SMOKE_POSTGRES")!;
if (args is [_, var given, ..] && !given.StartsWith("lyntai_smoke_", StringComparison.Ordinal)) throw new ArgumentException($"{given} is not a database of this check");
switch (args)
{
    case ["version"]: Console.WriteLine((await AskAsync(server, "SHOW server_version"))[0]); break;
    case ["make", var name]: await AskAsync(server, $"CREATE DATABASE {name}"); Console.WriteLine(On(name)); break;
    case ["copy", var name, var of]: await AskAsync(server, $"CREATE DATABASE {name} TEMPLATE {of}"); break;
    case ["drop", var name]: await AskAsync(server, $"DROP DATABASE {name} WITH (FORCE)"); break;
    case ["holding", var name, var words]:
        foreach (var table in await AskAsync(On(name), "SELECT tablename FROM pg_tables WHERE schemaname = 'public' ORDER BY 1"))
            if (await AskAsync(On(name), $"SELECT 1 FROM {table} AS r WHERE strpos(r::text, @words) > 0 LIMIT 1", words) is { Count: > 0 }) Console.WriteLine(table);
        break;
    default: throw new ArgumentException("version, make, copy, drop or holding");
}
`);
  const build = await run('dotnet', ['build', '-c', 'Release', '-v', 'quiet', '-nologo'], databasesDir);
  if (build.status !== 0) bail('the application that makes the databases does not build from Lyntai.Storage.Postgres', build.out);
  step(`PostgreSQL ${await onServer('version')} takes the place of SQLite in ${[...ported].map((id) => `'${id}'`).join(', ')}`);
}
const results = await Promise.all(paths.map(async ({ id, packages, program, sources, references = [] }) => {
  const named = sources ? `the sample '${id}'` : `the guide's '${id}' program`;
  const dir = references.length > 0 ? path.join(work, id, 'app') : path.join(work, id);
  fs.mkdirSync(dir, { recursive: true });
  if (references.length > 0) {
    const copy = path.join(work, id, 'Recipe');   // one an application, as a stranger has it: two builds of one copy would race
    fs.mkdirSync(copy);
    for (const f of from ? fs.readdirSync(path.join(from, 'Recipe')).map((name) => path.join(from, 'Recipe', name)) : repoFiles(repo, [recipe]).map((name) => path.join(repo, name)))
      fs.copyFileSync(f, path.join(copy, path.basename(f)));
    fs.writeFileSync(path.join(work, id, 'nuget.config'), nugetConfig);
    fs.writeFileSync(path.join(work, id, 'Directory.Build.props'), candidateFiles({ version })['Directory.Build.props']);
  }
  fs.writeFileSync(path.join(dir, 'nuget.config'), nugetConfig);
  fs.writeFileSync(path.join(dir, `${id}.csproj`), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>
  <ItemGroup>
${(sources ?? []).map((files) => `    <Compile Include="${files}" />\n`).join('')}${references.map((project) => `    <ProjectReference Include="${project}" />\n`).join('')}${packages.map((p) => `    <PackageReference Include="${p}" Version="${p.startsWith('Lyntai') ? version : pinnedVersion(pins, p)}" />`).join('\n')}
  </ItemGroup>
</Project>
`);
  if (program) fs.writeFileSync(path.join(dir, 'Program.cs'), program);
  const build = await run('dotnet', ['build', '-c', 'Release', '-v', 'quiet', '-nologo'], dir);
  if (build.status !== 0) return `${named} does not build from ${packages.join(' + ')}\n${build.out}`;
  const kept = {};
  let connection;
  if (ported.has(id)) {
    const name = `lyntai_smoke_${id}_${crypto.randomBytes(6).toString('hex')}`;
    connection = await onServer('make', name);
    databases.set(id, name);
  }
  const play = async (i, step) => {
    const args = step.args.map((a) => a.replace(/^\{(\w+)\}$/, (_, name) => kept[name]));
    for (const [name, from] of Object.entries(step.place ?? {})) fs.copyFileSync(path.join(repo, from), path.join(dir, name));
    const [pidFile, frameFile] = [`pids-${i}`, `frames-${i}`].map((name) => path.join(work, `${id}-${name}`));
    const env = { ...step.env, LYNTAI_ACP_STUB_PIDS: pidFile, LYNTAI_ACP_STUB_LOG: frameFile, LYNTAI_CLAUDE_STUB_PIDS: pidFile, LYNTAI_CLAUDE_STUB_LOG: frameFile, ...(connection ? { SMOKE_POSTGRES: connection } : {}) };
    const beside = async () => {
      for (const [j, other] of step.meanwhile[1].entries()) {
        const fault = await play(`${i}-${j}`, other);
        if (fault) return fault;
      }
      return null;
    };
    const ran = await run('dotnet', [path.join('bin', 'Release', 'net10.0', `${id}.dll`), ...args], dir, env, step.silent ? null : step.stdin,
      { ...step, meanwhile: step.meanwhile && [step.meanwhile[0], beside] });
    const { started, left } = await leftBehind(pidFile);
    const frames = fs.existsSync(frameFile) ? fs.readFileSync(frameFile, 'utf8') : '';
    const lines = (file) => (!file || !fs.existsSync(file) ? 0
      : fs.statSync(file).isDirectory() ? fs.readdirSync(file).filter((f) => f.endsWith('.txt')).reduce((sum, f) => sum + lines(path.join(file, f)), 0)
        : fs.readFileSync(file, 'utf8').split('\n').length - 1);
    const acts = lines(step.env?.LYNTAI_CLAUDE_STUB_ACTS);
    const where = async (words) => [...holding(dir, words).map((file) => path.basename(file)),
      ...(connection ? (await onServer('holding', databases.get(id), words)).split(/\r?\n/).filter(Boolean) : [])];
    const [still, nowhere] = [[], []];
    for (const words of step.gone ?? []) for (const place of await where(words)) still.push(`left "${words}" in ${place}`);
    for (const words of step.held ?? []) if ((await where(words)).length === 0) nowhere.push(`has "${words}" nowhere it is looked for`);
    const fault = runFault(ran, step)
      ?? (step.meanwhile && ran.beside === undefined ? 'never printed what the others were waiting for' : ran.beside ? `had beside it: ${ran.beside}` : null)
      ?? (left.length > 0 ? `left ${left.length} of the agent's ${started} processes running` : null)
      ?? (step.processes !== undefined && step.processes !== started ? `had the agent start ${started} processes, not ${step.processes}` : null)
      ?? (step.asked ?? []).filter((method) => !frames.includes(`"${method}"`)).map((method) => `never sent the agent ${method}`)[0]
      ?? (step.sent ?? []).filter((words) => !words.test(frames)).map((words) => `never sent the agent ${words}`)[0]
      ?? (step.unsent?.test(frames) ? `told the agent ${step.unsent}` : null)
      ?? (step.acts !== undefined && step.acts !== acts ? `had the agent's tool act ${acts} times by then, not ${step.acts}` : null)
      ?? Object.entries(step.lines ?? {}).filter(([name, count]) => lines(path.join(dir, name)) !== count).map(([name, count]) => `left ${lines(path.join(dir, name))} lines in ${name}, not ${count}`)[0]
      ?? Object.entries(step.same ?? {}).filter(([name, from]) => !fs.readFileSync(path.join(dir, name)).equals(fs.readFileSync(path.join(repo, from)))).map(([name]) => `changed ${name}`)[0]
      ?? still[0] ?? nowhere[0];
    if (fault) return `${named}, run with ${JSON.stringify(args)}, ${fault}; it printed\n${ran.out}`;
    if (step.keep) kept[step.keep] = step.kept ? step.kept.exec(ran.out)?.[1] : ran.out.trim();
    return null;
  };
  /** The program's database as it is now, and what puts it back so. */
  const keepRecord = async () => {
    const name = databases.get(id);
    if (connection) {
      await onServer('copy', `${name}_kept`, name);
      return async () => { await onServer('drop', name); await onServer('copy', name, `${name}_kept`); await onServer('drop', `${name}_kept`); };
    }
    const files = () => fs.readdirSync(dir).filter((f) => /\.db(-\w+)?$/.test(f));
    const were = files().map((f) => [f, fs.readFileSync(path.join(dir, f))]);
    return () => { for (const f of files()) fs.rmSync(path.join(dir, f)); for (const [f, held] of were) fs.writeFileSync(path.join(dir, f), held); };
  };
  for (const [i, step] of RUNS[id].entries()) {
    const back = step.putBack && await keepRecord();
    const fault = (await Promise.all(Array.from({ length: step.atOnce ?? 1 }, (_, n) => play(n === 0 ? i : `${i}-${n}`, step)))).find(Boolean);
    if (back) await back();
    if (fault) return fault;
  }
  step(`${named} runs from ${packages.join(' + ')} ✓`);
  return null;
}));
model.close();
for (const name of databases.values()) if (name) await onServer('drop', name);
const broken = results.filter(Boolean);
if (broken.length > 0) {
  for (const message of broken) console.error(`consumer-smoke: ✗ ${message}`);
  process.exit(1);
}

// ---- 5. keep what was run ------------------------------------------------------------------------------
if (keep) {
  const moved = fingerprintDrift(before, fingerprintTree(repo, packed));
  if (moved.length > 0) bail(`the tree changed while the check ran, so these packages are not kept:\n  ${moved.join('\n  ')}`);
  const home = path.join(repo, 'publish', 'candidate', version);
  fs.rmSync(home, { recursive: true, force: true });   // the same content, checked before
  for (const folder of ['packages', 'Recipe']) fs.mkdirSync(path.join(home, folder), { recursive: true });
  const sha256 = {};
  for (const f of feed) {
    fs.copyFileSync(path.join(work, 'feed', f), path.join(home, 'packages', f));
    sha256[f] = sha256Of(path.join(home, 'packages', f));
  }
  for (const f of repoFiles(repo, [recipe])) fs.copyFileSync(path.join(repo, f), path.join(home, 'Recipe', path.basename(f)));
  const git = (...argv) => (sh('git', argv, repo).stdout ?? '').trim();
  const files = candidateFiles({
    version, sha256, program: paths.find((p) => p.id === 'embedded').program, packages: paths.find((p) => p.id === 'embedded').packages,
    commit: git('rev-parse', 'HEAD'), changed: git('status', '--porcelain').split('\n').filter(Boolean).length,
    checked: { on: new Date().toISOString(), sdk: (sh('dotnet', ['--version'], repo).stdout ?? '').trim(), system: `${process.platform} ${process.arch}`, runs: Object.fromEntries(paths.map((p) => [p.id, RUNS[p.id].length])) },
  });
  for (const [name, text] of Object.entries(files)) fs.writeFileSync(path.join(home, name), text);
  step(`kept ${nupkgs.length} packages and the recipe in publish/candidate/${version} ✓`);
}

evict();   // the check leaves nothing of its own in the cache every other project of this machine restores from
fs.rmSync(work, { recursive: true, force: true });
console.log(`consumer-smoke: ✓ ${pathsOnly ? "the guide's starting programs" : 'the packages'} restore, compile and run for a fresh consumer`);
