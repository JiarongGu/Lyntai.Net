namespace Lyntai.Tests.Memory.Corpus;

/// <summary>One walk as the instrument reads it: which entries the first page held, then what each later step newly held.
/// Entries are positions in the <see cref="DivergentSpace"/> the walk is measured in.</summary>
/// <param name="Question">A key stable across runs, so two runs pair on it.</param>
/// <param name="FirstPage">What the recall returned, in order.</param>
/// <param name="Steps">What each expansion step newly held, in order; empty for a walk that went nowhere.</param>
public sealed record DivergentWalk(string Question, IReadOnlyList<int> FirstPage, IReadOnlyList<IReadOnlyList<int>> Steps)
{
    /// <summary>How many entries arrived along each edge kind.</summary>
    public IReadOnlyDictionary<string, int>? Along { get; init; }
}

/// <summary>What one walk scored. The first page is judged as a lookup and everything after it as an association, so a
/// walk that goes far is never charged for leaving the question.</summary>
/// <param name="Question">The walk's key.</param>
/// <param name="FirstPageHit">Whether the first page held an answer; null where the store holds none for the question.</param>
/// <param name="Reached">How many entries the walk held beyond its first page.</param>
/// <param name="MeanCosine">Mean cosine of the reached entries to the question; null when nothing was reached.</param>
/// <param name="StoreCosine">Mean cosine of EVERY entry to the question: what an entry picked at random would score.</param>
/// <param name="NearOverlap">Share of the reached entries that a pure-cosine top k holds too; null when nothing was reached.</param>
/// <param name="GroundPerStep">Records met for the first time, per step taken; 0 for a walk that took none. Described, never
/// judged: a walk that fills its bound in fewer steps scores higher for the same entries.</param>
/// <param name="HubShare">Share of the reached entries that are hubs of the space; null when nothing was reached.</param>
public sealed record DivergentReading(string Question, bool? FirstPageHit, int Reached, double? MeanCosine, double StoreCosine,
    double? NearOverlap, double GroundPerStep, double? HubShare)
{
    /// <summary>How much nearer the question the walk stayed than a random entry; 0 is as far as the store goes on average.</summary>
    public double? CosineLift => MeanCosine - StoreCosine;

    /// <summary>Records met for the first time, per entry reached; null when nothing was reached.</summary>
    public double? GroundPerEntry { get; init; }

    /// <summary>The walk as positions, its first page and then each step, so two arms can be seen to differ; null in a run
    /// saved before it was kept.</summary>
    public IReadOnlyList<IReadOnlyList<int>>? Path { get; init; }

    /// <summary>How many entries arrived along each edge kind; null in a run saved before it was kept.</summary>
    public IReadOnlyDictionary<string, int>? Along { get; init; }
}

/// <summary>The entries a walk is measured against: their vectors, the record each belongs to, and which are hubs.
///
/// <para><b>A hub is a property of the VECTORS, not of the graph.</b> An option under test may change which edges are
/// written, and a hub counted by edges would then be defined by the arm it is meant to judge. Here an entry is a hub when it
/// is among the <c>hubNeighbours</c> nearest of unusually many others (its k-occurrence, whose mean is k by construction), so
/// every arm over one corpus is scored against the same hubs.</para></summary>
public sealed class DivergentSpace
{
    private readonly float[][] _unit;
    private readonly IReadOnlyList<string> _ground;
    private readonly bool[] _hub;

    /// <param name="vectors">One vector per entry.</param>
    /// <param name="ground">The record each entry belongs to, position for position; entries sharing one are the same ground.</param>
    /// <param name="hubNeighbours">How many nearest each entry votes for.</param>
    /// <param name="hubFraction">The largest share of the entries that may be called hubs, most-voted first.</param>
    public DivergentSpace(IReadOnlyList<float[]> vectors, IReadOnlyList<string> ground, int hubNeighbours = 10,
        double hubFraction = 0.1)
    {
        if (vectors.Count != ground.Count)
            throw new ArgumentException($"{vectors.Count} vector(s) for {ground.Count} entries.", nameof(ground));
        ArgumentOutOfRangeException.ThrowIfLessThan(hubNeighbours, 1);
        if (!(hubFraction is > 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(hubFraction));
        if (vectors.Select(v => v.Length).Distinct().Count() > 1)
            throw new ArgumentException("The vectors differ in length, so they are not one model's.", nameof(vectors));

        _unit = [.. vectors.Select(Unit)];
        _ground = ground;
        Occurrences = CountOccurrences(_unit, hubNeighbours);
        _hub = new bool[_unit.Length];
        var most = (int)Math.Ceiling(hubFraction * _unit.Length);
        // above the mean as well as among the most voted: an even space has no hubs, however its ties are cut
        foreach (var i in Enumerable.Range(0, _unit.Length).Where(i => Occurrences[i] > hubNeighbours)
                     .OrderByDescending(i => Occurrences[i]).ThenBy(i => i).Take(most))
            _hub[i] = true;
    }

    /// <summary>How many entries the space holds.</summary>
    public int Count => _unit.Length;

    /// <summary>How many other entries hold each entry among their nearest.</summary>
    public IReadOnlyList<int> Occurrences { get; }

    /// <summary>How many entries are hubs.</summary>
    public int Hubs => _hub.Count(h => h);

    /// <summary>Whether the entry at <paramref name="index"/> is a hub.</summary>
    public bool IsHub(int index) => _hub[index];

    /// <summary>Scores one walk.</summary>
    /// <param name="walk">The walk, its entries as positions in this space.</param>
    /// <param name="question">The question's vector, from the model that made the entries'.</param>
    /// <param name="gold">The entries that answer it; null or empty leaves the first page undecided.</param>
    /// <param name="nearest">The k of the pure-cosine page the walk is compared with.</param>
    public DivergentReading Measure(DivergentWalk walk, float[] question, IReadOnlySet<int>? gold, int nearest)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(nearest, 1);
        var q = Unit(question);
        var cosine = new double[_unit.Length];
        for (var i = 0; i < _unit.Length; i++) cosine[i] = Dot(q, _unit[i]);

        var seen = new HashSet<int>(walk.FirstPage);
        var known = walk.FirstPage.Select(i => _ground[i]).ToHashSet(StringComparer.Ordinal);
        var reached = new List<int>();
        var fresh = 0;
        foreach (var step in walk.Steps)
            foreach (var i in step)
            {
                if (!seen.Add(i)) continue;
                reached.Add(i);
                if (known.Add(_ground[i])) fresh++;
            }

        var near = Enumerable.Range(0, cosine.Length).OrderByDescending(i => cosine[i]).ThenBy(i => i).Take(nearest).ToHashSet();
        double? Share(Func<int, bool> of) => reached.Count == 0 ? null : reached.Count(of) / (double)reached.Count;
        return new DivergentReading(walk.Question,
            gold is { Count: > 0 } ? walk.FirstPage.Any(gold.Contains) : null,
            reached.Count,
            reached.Count == 0 ? null : reached.Average(i => cosine[i]),
            cosine.Length == 0 ? 0 : cosine.Average(),
            Share(near.Contains),
            walk.Steps.Count == 0 ? 0 : fresh / (double)walk.Steps.Count,
            Share(i => _hub[i]))
        {
            GroundPerEntry = reached.Count == 0 ? null : fresh / (double)reached.Count,
            Path = [walk.FirstPage, .. walk.Steps],
            Along = walk.Along,
        };
    }

    private static int[] CountOccurrences(float[][] unit, int k)
    {
        var votes = new int[unit.Length];
        Parallel.For(0, unit.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
        {
            var best = new PriorityQueue<int, (double Cosine, int Late)>();
            for (var j = 0; j < unit.Length; j++)
            {
                if (j == i) continue;
                // the worst kept leaves first; on a tie the later entry is the worse, so the cut never depends on timing
                var rank = (Dot(unit[i], unit[j]), -j);
                if (best.Count < k) best.Enqueue(j, rank);
                else best.EnqueueDequeue(j, rank);
            }

            foreach (var (j, _) in best.UnorderedItems) Interlocked.Increment(ref votes[j]);
        });
        return votes;
    }

    private static float[] Unit(float[] v)
    {
        var norm = Math.Sqrt(v.Sum(x => (double)x * x));
        return norm > 0 ? [.. v.Select(x => (float)(x / norm))] : v;
    }

    private static double Dot(float[] a, float[] b)
    {
        if (a.Length != b.Length) throw new ArgumentException($"A {a.Length}-dim vector against a {b.Length}-dim one.");
        var sum = 0.0;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }
}
