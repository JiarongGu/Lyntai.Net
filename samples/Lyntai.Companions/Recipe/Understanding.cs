using Lyntai.Memory;

namespace Lyntai.Companions;

/// <summary>One of the sayings an understanding was made of, and what it did to it.</summary>
/// <param name="Reference">The words it rests on, as a reference; it outlives the words.</param>
/// <param name="Words">Those words, then every correction since, oldest first; empty when they were erased.</param>
/// <param name="Effect">What the companion took from them, in its own words, or null where it did not say.</param>
public sealed record Influence(MemoryRef Reference, IReadOnlyList<Saying> Words, string? Effect)
{
    /// <summary>Rest an understanding on a saying as the companion read it.</summary>
    /// <param name="words">The saying.</param>
    /// <param name="effect">What the companion took from it: what it changed, or why it was set aside.</param>
    public Influence(Saying words, string? effect = null)
        : this((words ?? throw new ArgumentNullException(nameof(words))).Entry.Reference, [words], effect) { }

    /// <summary>The words as they were when the understanding was formed.</summary>
    public Saying? Heard => Words.Count > 0 ? Words[0] : null;

    /// <summary>What became of them: the last correction, or the words themselves.</summary>
    public Saying? Now => Words.Count > 0 ? Words[^1] : null;

    /// <summary>Whether they were corrected, withdrawn or erased since the companion last thought the understanding over.</summary>
    public bool Changed { get; init; }
}

/// <summary>One time a companion looked at an understanding again and kept it.</summary>
/// <param name="Source">Which time it was, in the application's own ids.</param>
/// <param name="Why">Why it kept it.</param>
/// <param name="Words">What the words said when it decided, one for each influence that had not been erased.</param>
/// <param name="Because">What the companion had lived through that made it decide so.</param>
public sealed record Kept(string Source, string Why, IReadOnlyList<Saying> Words, IReadOnlyList<MemoryItem> Because);

/// <summary>What one companion made of something that was said, with the way back to it.</summary>
/// <param name="Entry">The memory entry that holds it.</param>
/// <param name="Source">Which time of thinking it came from, in the application's own ids.</param>
/// <param name="Influences">The sayings it was made of, in the order the companion named them.</param>
/// <param name="Why">Why the companion made this of them and not something else, or null where it did not say.</param>
/// <param name="Because">What the companion had lived through that made it read the words so.</param>
/// <param name="Kept">Each time it was looked at again and kept, oldest first.</param>
/// <param name="Before">What it thought earlier, newest first, each with its own words and reasons.</param>
public sealed record Understanding(MemoryItem Entry, string Source, IReadOnlyList<Influence> Influences, string? Why,
    IReadOnlyList<MemoryItem> Because, IReadOnlyList<Kept> Kept, IReadOnlyList<Understanding> Before)
{
    /// <summary>The understanding itself.</summary>
    public string Text => Entry.Content ?? Entry.Headline;

    /// <summary>Whether the companion still thinks so.</summary>
    public bool Stands => Entry.Validity?.End is null;

    /// <summary>Why it was given up; null while it stands.</summary>
    public string? GivenUpBecause => Entry.Validity?.EndedReason;
}
