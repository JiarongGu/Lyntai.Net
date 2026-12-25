// bench-compare's own tests.
//
// The command pairs two `devtools/_bench-results/*.jsonl` runs by (arm, question) and reads only the
// questions they DISAGREE on. These drive the pure half: the exact test, the parser's refusals, and the
// pairing's refusals — a comparison over mismatched questions produces a believable wrong number.
import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { compareResults, formatP, formatReport, joinParts, mcnemarExact, pairedMean, parseArgs, parseResults } from '../bench-compare.mjs';

const row = (arm, question, hit, extra = {}) => JSON.stringify({
  bench: 'memory-locomo', metric: 'evidence-hit@k', arm, question, hit, configuration: 'cfg1',
  run: '2026-10-24T00:00:00Z', ...extra,
});
const file = (...rows) => rows.join('\n');

describe('mcnemarExact — the same numbers as BenchStats.McNemarExact', () => {
  it('reproduces two figures the C# instrument published (docs/memory-measurements.md, found@8)', () => {
    // "discordant 9/0, p = 0.004" and "discordant 7/2, p = 0.180" came from BenchStats.McNemarExact (the
    // first rounded in prose). Agreeing with them here is what lets a reader quote either tool's p.
    assert.equal(formatP(mcnemarExact(9, 0)), 'p=0.0039');
    assert.equal(formatP(mcnemarExact(7, 2)), 'p=0.180');
  });

  it('is the exact two-sided binomial tail, symmetric in its arguments', () => {
    assert.equal(mcnemarExact(9, 0), 2 / 512);
    assert.ok(Math.abs(mcnemarExact(7, 2) - (2 * (1 + 9 + 36)) / 512) < 1e-15);
    assert.ok(Math.abs(mcnemarExact(8, 2) - (2 * (1 + 10 + 45)) / 1024) < 1e-15);
    assert.equal(mcnemarExact(2, 8), mcnemarExact(8, 2));
  });

  it('is 1 with nothing discordant, and never exceeds 1 on an even split', () => {
    assert.equal(mcnemarExact(0, 0), 1);
    assert.equal(mcnemarExact(5, 5), 1);
  });
});

describe('formatP — BenchStats.Format, never "p = 0.000"', () => {
  it('uses the same four bands', () => {
    assert.equal(formatP(0.00001), 'p<0.0001');
    assert.equal(formatP(0.0005), 'p<0.001');
    assert.equal(formatP(0.0042), 'p=0.0042');
    assert.equal(formatP(0.5), 'p=0.500');
  });
});

describe('parseResults', () => {
  it('reads one row per line and skips blank lines', () => {
    const rows = parseResults(file(row('a', 'q1', true), '', row('a', 'q2', null)), 'x.jsonl');
    assert.equal(rows.length, 2);
    assert.equal(rows[1].hit, null);
  });

  it('refuses a duplicate (arm, question) — a pairing cannot know which one was meant', () => {
    assert.throws(() => parseResults(file(row('a', 'q1', true), row('a', 'q1', false)), 'x.jsonl'),
      /x\.jsonl:2: duplicate \(arm, question\) a \/ q1/);
  });

  it('refuses a row without a boolean-or-null hit, naming the line', () => {
    assert.throws(() => parseResults(row('a', 'q1', 'yes'), 'x.jsonl'), /x\.jsonl:1: .*hit/);
    assert.throws(() => parseResults('{"arm":"a"}', 'x.jsonl'), /x\.jsonl:1: .*question/);
    assert.throws(() => parseResults('not json', 'x.jsonl'), /x\.jsonl:1: not JSON/);
  });
});

describe('compareResults', () => {
  const a = parseResults(file(row('lyntai', 'q1', true), row('lyntai', 'q2', true), row('lyntai', 'q3', false),
    row('lyntai', 'q4', null), row('only-a', 'q1', true)), 'a');
  const b = parseResults(file(row('lyntai', 'q1', true), row('lyntai', 'q2', false), row('lyntai', 'q3', true),
    row('lyntai', 'q4', true)), 'b');

  it('pairs by (arm, question) and counts only the questions both runs DECIDED', () => {
    const r = compareResults(a, b);
    assert.deepEqual(r.refusals, []);
    const [arm] = r.arms;
    assert.equal(arm.arm, 'lyntai');
    // q4 is undecided in `a` (null), so it is absent from the pairing rather than scored as a miss.
    assert.equal(arm.paired, 3);
    assert.equal(arm.hitsA, 2);
    assert.equal(arm.hitsB, 2);
    assert.equal(arm.onlyA, 1);
    assert.equal(arm.onlyB, 1);
    assert.equal(arm.p, mcnemarExact(1, 1));
    assert.deepEqual(r.unpairedArms, { a: ['only-a'], b: [] });
  });

  it('refuses mismatched question sets unless told, then pairs the intersection', () => {
    const short = parseResults(file(row('lyntai', 'q1', false), row('lyntai', 'q9', true)), 'b');
    const refused = compareResults(a, short);
    assert.equal(refused.arms.length, 0);
    assert.match(refused.refusals.join('\n'), /questions differ for arm lyntai: 3 only in A, 1 only in B/);

    const allowed = compareResults(a, short, { allowQuestionMismatch: true });
    assert.deepEqual(allowed.refusals, []);
    assert.equal(allowed.arms[0].paired, 1);
    assert.equal(allowed.arms[0].onlyA, 1);
  });

  it('refuses mismatched configuration hashes unless told', () => {
    const other = parseResults(file(row('lyntai', 'q1', true, { configuration: 'cfg2' }),
      row('lyntai', 'q2', true, { configuration: 'cfg2' }), row('lyntai', 'q3', true, { configuration: 'cfg2' }),
      row('lyntai', 'q4', true, { configuration: 'cfg2' })), 'b');
    assert.match(compareResults(a, other).refusals.join('\n'), /configuration differs: cfg1 vs cfg2/);
    assert.deepEqual(compareResults(a, other, { allowConfigMismatch: true }).refusals, []);
  });

  it('ALWAYS refuses a different metric or bench — a hit would mean two things', () => {
    const judged = parseResults(file(row('lyntai', 'q1', true, { metric: 'judge' })), 'b');
    const r = compareResults(a, judged, { allowConfigMismatch: true, allowQuestionMismatch: true });
    assert.match(r.refusals.join('\n'), /metric differs: evidence-hit@k vs judge/);
    assert.equal(r.arms.length, 0);
  });

  it('formats a report that names the discordant counts and the p-value', () => {
    const text = formatReport(compareResults(a, b)).join('\n');
    assert.match(text, /lyntai\s+3\s+66\.7% → 66\.7%\s+\+1 \/ -1\s+p=1\.000/);
    assert.match(text, /only in A: only-a/);
  });
});

describe('pairedMean — BenchStats.PairedMeanInterval at 95%', () => {
  it('is the mean of the differences with a sample-deviation interval', () => {
    // mean 0.25, sample variance 0.25, so the half-width is 1.959964 * sqrt(0.25 / 4)
    const r = pairedMean([1, 0, 0, 0]);
    assert.equal(r.mean, 0.25);
    assert.ok(Math.abs(r.high - (0.25 + 1.959964 * 0.25)) < 1e-12);
    assert.ok(Math.abs(r.low - (0.25 - 1.959964 * 0.25)) < 1e-12);
  });

  it('says nothing with no pair and bounds nothing with one', () => {
    assert.equal(pairedMean([]), null);
    assert.deepEqual(pairedMean([0.5]), { n: 1, mean: 0.5, low: -Infinity, high: Infinity });
  });
});

describe('one default-off option, off and on', () => {
  const run = (extra, ...hits) => parseResults(
    file(...hits.map(([hit, score], i) => row('RRF+Live/topical', `s${i}`, hit, { score, ...extra }))), 'x');
  const off = run({ commit: 'abc1234' }, [true, 1], [false, 0.5], [true, 1]);

  it('pairs on everything else and names the option as the difference', () => {
    const on = run({ commit: 'abc1234', option: 'hub-correction=10' }, [true, 1], [true, 1], [true, 1]);
    const r = compareResults(off, on);
    assert.deepEqual(r.refusals, []);
    assert.equal(r.arms[0].onlyB, 1);
    assert.ok(Math.abs(r.arms[0].score.mean - 0.5 / 3) < 1e-12);
    const text = formatReport(r).join('\n');
    assert.match(text, /A: no option at abc1234\nB: hub-correction=10 at abc1234/);
    assert.match(text, /score B - A, 95%/);
    assert.doesNotMatch(text, /dirty/);
  });

  it('refuses when the commit moved too, unless told', () => {
    const elsewhere = run({ commit: 'def5678', option: 'hub-correction=10' }, [true, 1], [true, 1], [true, 1]);
    assert.match(compareResults(off, elsewhere).refusals.join('\n'), /option and commit both differ/);
    assert.deepEqual(compareResults(off, elsewhere, { allowConfigMismatch: true }).refusals, []);
  });

  it('compares two commits under one option, and says when a commit does not name what ran', () => {
    const later = run({ commit: 'def5678+dirty' }, [true, 1], [true, 1], [true, 1]);
    const r = compareResults(off, later);
    assert.deepEqual(r.refusals, []);
    assert.match(formatReport(r).join('\n'), /\+dirty run had uncommitted code/);
  });

  it('says when git did not name what ran, rather than letting it pass for a clean commit', () => {
    const unknown = /git did not say what code/;
    for (const extra of [{ commit: 'abc1234+unknown' }, {}])
      assert.match(formatReport(compareResults(off, run(extra, [true, 1], [true, 1], [true, 1]))).join('\n'), unknown);
    assert.doesNotMatch(formatReport(compareResults(off, off)).join('\n'), unknown);
  });

  it('counts the pages the option changed, and names the arms it never reached', () => {
    const paged = (extra, pages) => parseResults(file(...Object.entries(pages).flatMap(([arm, of]) =>
      of.map((page, i) => row(arm, `q${i}`, true, { page, ...extra })))), 'x');
    const before = paged({}, { '+sem': ['p1', 'p2'], vector: ['v1', 'v2'] });

    const r = compareResults(before, paged({ option: 'hub-correction=10' }, { '+sem': ['p1', 'px'], vector: ['v1', 'v2'] }));
    assert.deepEqual(r.arms.map((x) => [x.arm, x.changed, x.pages]), [['+sem', 1, 2], ['vector', 0, 2]]);
    const text = formatReport(r).join('\n');
    assert.match(text, /pages changed/);
    assert.match(text, /every page unchanged: vector/);
    assert.doesNotMatch(text, /measures nothing/);

    const inert = compareResults(before, paged({ option: 'mutual-nearest=10' }, { '+sem': ['p1', 'p2'], vector: ['v1', 'v2'] }));
    assert.match(formatReport(inert).join('\n'), /! mutual-nearest=10 changed no page in any arm, so this pair measures nothing about it/);
    // a run saved before pages were kept can say neither
    assert.doesNotMatch(formatReport(compareResults(off, off)).join('\n'), /page/);
  });

  it('lines every column up under its heading', () => {
    const lines = formatReport(compareResults(
      parseResults(file(row('a', 'q1', true, { score: 1 }), row('a-longer-arm', 'q1', false, { score: 0 })), 'a'),
      parseResults(file(row('a', 'q1', false, { score: 0 }), row('a-longer-arm', 'q1', false, { score: 0 })), 'b')));
    const [head, ...rows] = lines.slice(lines.findIndex((l) => l.startsWith('arm')));
    const end = head.indexOf('McNemar exact') + 'McNemar exact'.length;
    for (const line of rows.slice(0, 2)) assert.match(line.slice(0, end), /p=1\.000$/);
  });
});

describe('a run split into parts', () => {
  const part = (shard, questions, extra = {}) => ({
    label: `part ${shard}`,
    rows: parseResults(file(...questions.map((q) => row('lyntai', q, true, { shard, commit: 'abc1234', ...extra }))), `part ${shard}`),
  });

  it('joins the parts into the run they were split from', () => {
    const side = () => joinParts([part('1/2', ['q1', 'q3']), part('2/2', ['q2'])]);
    const r = compareResults(side(), side());
    assert.deepEqual(r.refusals, []);
    assert.equal(r.arms[0].paired, 3);
  });

  it('refuses a side with a part missing, even when the other side lacks the same one', () => {
    const half = joinParts([part('1/3', ['q1']), part('3/3', ['q3'])]);
    const r = compareResults(half, half);
    assert.match(r.refusals.join('\n'), /A is not a whole run, part 2\/3 missing[\s\S]*B is not a whole run/);
    assert.equal(compareResults(half, half, { allowQuestionMismatch: true }).arms[0].paired, 2);
  });

  it('refuses files that are not parts of one run', () => {
    assert.throws(() => joinParts([part('1/2', ['q1']), part('2/2', ['q1'])]), /part 2\/2: lyntai \/ q1 is already in part 1\/2/);
    assert.throws(() => joinParts([part('1/2', ['q1']), part('2/2', ['q2'], { option: 'hub-correction=10' })]), /their option differs/);
    assert.throws(() => joinParts([part('1/2', ['q1']), part('2/2', ['q2'], { commit: 'def5678' })]), /their commit differs/);
    const mixed = joinParts([part('1/2', ['q1']), part('2/3', ['q2'])]);
    assert.match(compareResults(mixed, mixed).refusals.join('\n'), /parts of different splits: 1\/2, 2\/3/);
  });
});

describe('parseArgs', () => {
  it('takes two files and the two override flags', () => {
    assert.deepEqual(parseArgs(['x.jsonl', '--allow-config-mismatch', 'y.jsonl']),
      { files: ['x.jsonl', 'y.jsonl'], allowConfigMismatch: true, allowQuestionMismatch: false });
  });
});
