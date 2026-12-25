// bench-compare — two runs of a memory bench, compared PAIRED.
//
// Every bench wired to `BenchResults` writes `devtools/_bench-results/<bench>-<stamp>.jsonl`, one row per
// arm × question: `bench`, `metric`, `arm`, `question`, `hit` (true / false / null = not decidable for
// this arm), optional `score` and `latencyMs`, `configuration` (a hash of the run's arguments and its
// `LYNTAI_*` environment), `option` (the default-off option a `--with` run turned on, outside that hash),
// `shard` (`2/3`, the part of a split run a file holds, outside it too), `run`, and `commit` when git named one (`+dirty`: uncommitted code, `+unknown`: git did not say whether). Both runs answered the same questions, so a hit is compared on only
// the ones they DISAGREE on — McNemar exact, the same arithmetic as `BenchStats.McNemarExact`, and a test pins
// the two to the same published figures. A score both runs carry is compared as the mean of its paired
// differences with a 95% interval, `BenchStats.PairedMeanInterval`'s arithmetic. `page`, where a bench writes it, hashes
// what the arm returned: two runs that differ in an option and in no page did not measure the option.
//
// It REFUSES rather than truncates: a different metric always; a different question set or configuration
// hash unless told, because each produces a believable number from two things that do not pair. Runs that
// differ in BOTH the option and the commit are refused the same way: the difference would have two causes.
//
// A side is one file or the parts of one split run (`--shard i/n`) joined by commas. A side with a part missing is refused unless
// `--allow-question-mismatch`: two runs that lack the SAME part pair perfectly and are silently a smaller sample.
//
// Usage:
//   node devtools/dev.mjs bench-compare <a.jsonl>[,<a2.jsonl>...] <b.jsonl>[,<b2.jsonl>...]
//     [--allow-question-mismatch] [--allow-config-mismatch]
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = fileURLToPath(import.meta.url);

/** `BenchStats.McNemarExact`, term for term: the two-sided exact binomial tail over the discordant pairs. */
export function mcnemarExact(onlyFirst, onlySecond) {
  const n = onlyFirst + onlySecond;
  if (n === 0) return 1;
  const k = Math.min(onlyFirst, onlySecond);
  let term = 0.5 ** n;
  let tail = term;
  for (let i = 0; i < k; i++) {
    term *= (n - i) / (i + 1);
    tail += term;
  }
  return Math.min(1, 2 * tail);
}

/** `BenchStats.Format`: a p-value said the way a reader can act on, never "p = 0.000". */
export function formatP(p) {
  if (p < 0.0001) return 'p<0.0001';
  if (p < 0.001) return 'p<0.001';
  if (p < 0.01) return `p=${p.toFixed(4)}`;
  return `p=${p.toFixed(3)}`;
}

/** `BenchStats.PairedMeanInterval` at 95%; null with nothing paired, and one pair bounds nothing. */
export function pairedMean(differences) {
  const n = differences.length;
  if (n === 0) return null;
  const mean = differences.reduce((sum, d) => sum + d, 0) / n;
  if (n === 1) return { n, mean, low: -Infinity, high: Infinity };
  const variance = differences.reduce((sum, d) => sum + (d - mean) ** 2, 0) / (n - 1);
  const half = 1.959964 * Math.sqrt(variance / n);
  return { n, mean, low: mean - half, high: mean + half };
}

/** One results file's rows. Throws naming `label:line` on a malformed row or a duplicate (arm, question). */
export function parseResults(text, label) {
  const rows = [];
  const seen = new Set();
  String(text).split(/\r?\n/).forEach((line, i) => {
    if (!line.trim()) return;
    const at = `${label}:${i + 1}`;
    let r;
    try { r = JSON.parse(line); } catch { throw new Error(`${at}: not JSON`); }
    for (const field of ['arm', 'question'])
      if (typeof r?.[field] !== 'string' || !r[field]) throw new Error(`${at}: no ${field}`);
    if (r.hit !== null && typeof r.hit !== 'boolean') throw new Error(`${at}: hit must be true, false or null`);
    const key = `${r.arm}\u001f${r.question}`;
    if (seen.has(key)) throw new Error(`${at}: duplicate (arm, question) ${r.arm} / ${r.question}`);
    seen.add(key);
    rows.push(r);
  });
  return rows;
}

/** One side's files as one run's rows. Throws when two of them hold the same (arm, question) or do not come from one run. */
export function joinParts(parts) {
  const seen = new Map();
  for (const { label, rows } of parts)
    for (const r of rows) {
      const key = `${r.arm}\u001f${r.question}`;
      if (seen.has(key)) throw new Error(`${label}: ${r.arm} / ${r.question} is already in ${seen.get(key)}`);
      seen.set(key, label);
    }
  const rows = parts.flatMap((p) => p.rows);
  if (parts.length > 1)
    for (const field of ['configuration', 'option', 'commit'])
      if (new Set(rows.map((r) => r[field] ?? '')).size > 1)
        throw new Error(`${parts.map((p) => p.label).join(', ')}: not parts of one run, their ${field} differs`);
  return rows;
}

/** What is missing from a split run's rows, or null when they are whole. */
export function missingParts(rows) {
  const held = new Set(rows.map((r) => r.shard).filter(Boolean));
  if (held.size === 0) return null;
  const sizes = new Set([...held].map((s) => s.split('/')[1]));
  if (sizes.size > 1 || rows.some((r) => !r.shard)) return `parts of different splits: ${[...held].sort().join(', ')}`;
  const [of] = sizes;
  const missing = Array.from({ length: Number(of) }, (_, i) => `${i + 1}/${of}`).filter((s) => !held.has(s));
  return missing.length ? `part ${missing.join(', ')} missing` : null;
}

const distinct = (rows, field) => [...new Set(rows.map((r) => r[field] ?? ''))].sort().join(',');
const byArm = (rows) => {
  const arms = new Map();
  for (const r of rows) {
    if (!arms.has(r.arm)) arms.set(r.arm, new Map());
    arms.get(r.arm).set(r.question, r);
  }
  return arms;
};

/**
 * Pair run A against run B by (arm, question). `refusals` non-empty means `arms` is empty: nothing is
 * reported from a pairing the caller did not agree to. Undecided (`hit: null`) questions are left out of
 * the pairing, never scored as misses.
 */
export function compareResults(a, b, { allowQuestionMismatch = false, allowConfigMismatch = false } = {}) {
  const refusals = [];
  for (const field of ['bench', 'metric']) {
    const [x, y] = [distinct(a, field), distinct(b, field)];
    if (x !== y) refusals.push(`${field} differs: ${x} vs ${y}`);
  }
  const [ca, cb] = [distinct(a, 'configuration'), distinct(b, 'configuration')];
  if (ca !== cb && !allowConfigMismatch)
    refusals.push(`configuration differs: ${ca} vs ${cb} (--allow-config-mismatch to compare anyway)`);
  const [runA, runB] = [a, b].map((rows) => ({ commit: distinct(rows, 'commit'), option: distinct(rows, 'option') }));
  if (runA.option !== runB.option && runA.commit !== runB.commit && !allowConfigMismatch)
    refusals.push(`option and commit both differ: ${describeRun(runA)} vs ${describeRun(runB)}, so a difference has two causes `
      + '(--allow-config-mismatch to compare anyway)');

  if (!allowQuestionMismatch)
    for (const [side, rows] of [['A', a], ['B', b]]) {
      const missing = missingParts(rows);
      if (missing) refusals.push(`${side} is not a whole run, ${missing} (--allow-question-mismatch to read what is there)`);
    }

  const [armsA, armsB] = [byArm(a), byArm(b)];
  const common = [...armsA.keys()].filter((arm) => armsB.has(arm)).sort();
  if (!allowQuestionMismatch)
    for (const arm of common) {
      const [qa, qb] = [armsA.get(arm), armsB.get(arm)];
      const onlyA = [...qa.keys()].filter((q) => !qb.has(q)).length;
      const onlyB = [...qb.keys()].filter((q) => !qa.has(q)).length;
      if (onlyA || onlyB)
        refusals.push(`questions differ for arm ${arm}: ${onlyA} only in A, ${onlyB} only in B `
          + '(--allow-question-mismatch to pair the intersection)');
    }

  const unpairedArms = {
    a: [...armsA.keys()].filter((arm) => !armsB.has(arm)).sort(),
    b: [...armsB.keys()].filter((arm) => !armsA.has(arm)).sort(),
  };
  const runs = { a: runA, b: runB };
  if (refusals.length) return { refusals, arms: [], unpairedArms, runs };

  const arms = common.map((arm) => {
    const [qa, qb] = [armsA.get(arm), armsB.get(arm)];
    let paired = 0, hitsA = 0, hitsB = 0, onlyA = 0, onlyB = 0, pages = 0, changed = 0;
    const differences = [];
    for (const [q, rowA] of qa) {
      const rowB = qb.get(q);
      if (rowB === undefined) continue;
      if (rowA.page && rowB.page) {
        pages++;
        if (rowA.page !== rowB.page) changed++;
      }
      if (typeof rowA.score === 'number' && typeof rowB.score === 'number') differences.push(rowB.score - rowA.score);
      const [x, y] = [rowA.hit, rowB.hit];
      if (x === null || y === null) continue;
      paired++;
      if (x) hitsA++;
      if (y) hitsB++;
      if (x && !y) onlyA++;
      if (y && !x) onlyB++;
    }
    return { arm, paired, hitsA, hitsB, onlyA, onlyB, p: mcnemarExact(onlyA, onlyB), score: pairedMean(differences), pages, changed };
  });
  return { refusals, arms, unpairedArms, runs };
}

const rate = (hits, n) => (n === 0 ? '-' : `${((100 * hits) / n).toFixed(1)}%`);
const describeRun = ({ commit, option }) => `${option || 'no option'} at ${commit || 'an unknown commit'}`;
const signed = (x) => `${x < 0 ? '-' : '+'}${Math.abs(x).toFixed(3)}`;
const scored = (s) => {
  if (!s) return '-';
  return s.n === 1 ? `${signed(s.mean)} (one pair)` : `${signed(s.mean)} [${signed(s.low)}, ${signed(s.high)}]`;
};

/** Rows of cells as lines, the first column left-aligned and the rest right-aligned under their headings. */
const aligned = (rows) => {
  const widths = rows[0].map((_, i) => Math.max(...rows.map((r) => r[i].length)));
  return rows.map((r) => r.map((cell, i) => (i ? cell.padStart(widths[i]) : cell.padEnd(widths[i]))).join('   ').trimEnd());
};

/** The report as lines: refusals, or one row per paired arm. */
export function formatReport({ refusals, arms, unpairedArms, runs }) {
  if (refusals.length) return ['bench-compare: REFUSED', ...refusals.map((r) => `  ${r}`)];
  const lines = [`A: ${describeRun(runs.a)}`, `B: ${describeRun(runs.b)}`];
  if ([runs.a, runs.b].some((r) => r.commit.includes('+dirty')))
    lines.push('! a +dirty run had uncommitted code, so its commit does not reproduce it');
  if ([runs.a, runs.b].some((r) => !r.commit || r.commit.includes('+unknown')))
    lines.push('! git did not say what code a run measured, so the two may differ in more than is shown');
  const withScore = arms.some((r) => r.score);
  const withPages = arms.some((r) => r.pages);
  lines.push('', ...aligned([
    ['arm', 'paired', 'hit A → hit B', '+A / -B', 'McNemar exact', ...(withScore ? ['score B - A, 95%'] : []),
      ...(withPages ? ['pages changed'] : [])],
    ...arms.map((r) => [r.arm, String(r.paired), `${rate(r.hitsA, r.paired)} → ${rate(r.hitsB, r.paired)}`,
      `+${r.onlyA} / -${r.onlyB}`, formatP(r.p), ...(withScore ? [scored(r.score)] : []),
      ...(withPages ? [r.pages ? `${r.changed}/${r.pages}` : '-'] : [])]),
  ]), '');
  const still = arms.filter((r) => r.pages && !r.changed).map((r) => r.arm);
  if (withPages && runs.a.option !== runs.b.option && still.length === arms.filter((r) => r.pages).length)
    lines.push(`! ${[runs.a.option, runs.b.option].filter(Boolean).join(' against ')} changed no page in any arm, so this pair measures nothing about it`);
  else if (still.length) lines.push(`every page unchanged: ${still.join(', ')}`);
  if (unpairedArms.a.length) lines.push(`only in A: ${unpairedArms.a.join(', ')}`);
  if (unpairedArms.b.length) lines.push(`only in B: ${unpairedArms.b.join(', ')}`);
  lines.push("'+A' is questions only run A hit, '-B' only run B; only those disagreements carry information.");
  return lines;
}

export function parseArgs(argv) {
  return {
    files: argv.filter((a) => !a.startsWith('--')),
    allowConfigMismatch: argv.includes('--allow-config-mismatch'),
    allowQuestionMismatch: argv.includes('--allow-question-mismatch'),
  };
}

function main(argv) {
  const opts = parseArgs(argv);
  if (opts.files.length !== 2) {
    console.error('usage: node devtools/dev.mjs bench-compare <a.jsonl>[,<a2.jsonl>...] <b.jsonl>[,<b2.jsonl>...] '
      + '[--allow-question-mismatch] [--allow-config-mismatch]');
    process.exitCode = 1;
    return;
  }
  const [a, b] = opts.files.map((side) => joinParts(side.split(',').map((f) => (
    { label: path.basename(f), rows: parseResults(fs.readFileSync(f, 'utf8'), path.basename(f)) }))));
  console.log(`A = ${opts.files[0]}\nB = ${opts.files[1]}`);
  const result = compareResults(a, b, opts);
  for (const line of formatReport(result)) console.log(line);
  if (result.refusals.length) process.exitCode = 1;
}

if (import.meta.main ?? (process.argv[1] && path.resolve(process.argv[1]) === here)) {
  try { main(process.argv.slice(2)); } catch (err) { console.error(`bench-compare: ${err.message}`); process.exitCode = 1; }
}
