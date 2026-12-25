namespace Lyntai.Agents;

/// <summary>What a <see cref="SessionContextEntry"/> is about. The kinds are the ones work carried from one agent to the next
/// needs; a host's own distinctions go in the entry's text.</summary>
public enum SessionContextKind
{
    /// <summary>What was asked: the host's words. Only the host writes it, and the head never cuts it.</summary>
    Work,

    /// <summary>A choice that was made, and why; a statement somebody holds to.</summary>
    Decided,

    /// <summary>What is left to do, as the whole list now stands. A later list replaces it; a turn that said nothing of it does not.</summary>
    Plan,

    /// <summary>Where the work stands: what an agent last said each turn, or what the host knows.</summary>
    Standing,

    /// <summary>Something a tool did, or began to do. <see cref="SessionContextEntry.Unfinished"/> until its answer replaces it.</summary>
    Step,

    /// <summary>Something that was learned, ideally with where (<see cref="SessionContextEntry.Subject"/>).</summary>
    Found,

    /// <summary>What the tree (the working files, however the host keeps them) holds right now.</summary>
    Tree,
}

/// <summary>Who wrote an entry. An agent's entry is a claim: every rendering shows it as one.</summary>
public enum SessionContextAuthor
{
    /// <summary>The host, in its own words.</summary>
    Host,

    /// <summary>An agent, read back from its turn or noted through a tool: unverified.</summary>
    Agent,
}

/// <summary>What a writer submits to <see cref="SessionContext.Append(SessionContextNote, SessionContextAuthor)"/>; the
/// context adds the author and, when none is given, the id.</summary>
/// <param name="Kind">What the entry is about.</param>
/// <param name="Text">The entry, in the writer's words. Not blank.</param>
public sealed record SessionContextNote(SessionContextKind Kind, string Text)
{
    /// <summary>The id a later entry may supersede. Null = the context names it (<c>e1</c>, <c>e2</c>, …). One id is one
    /// entry for the life of the context, with no whitespace or control character in it.</summary>
    public string? Id { get; init; }

    /// <summary>What the entry is about in a few words a reader can look up: a path and lines, a name; a step's is its tool's name. Null
    /// when there is none.</summary>
    public string? Subject { get; init; }

    /// <summary>The id of the live entry this one replaces. It must be of the same kind and not yet replaced, and an
    /// agent's entry replaces only an agent's. Null = it replaces none.</summary>
    public string? Supersedes { get; init; }

    /// <summary>Who said it, as the host names them. Null = nobody in particular; an agent's entry is named by its
    /// <see cref="Conversation"/>, except a step the application itself found the end of
    /// (<see cref="SessionContextLog.TheApplication"/>).</summary>
    public string? By { get; init; }

    /// <summary>When it was said or happened. Null = not stated.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>Where the original is, in words that lead back to it: a message id, a file and line, the reference of a memory
    /// entry; for a tool's step, the agent's own call id.</summary>
    public string? Reference { get; init; }

    /// <summary>The agent and conversation it belongs to: whom the host's words were sent to, or who made the entry. Null for what
    /// the host wrote outside a turn. <see cref="AgentHandover.Decide"/> reads which conversation can go on from it.</summary>
    public AgentConversationSource? Conversation { get; init; }

    /// <summary>Begun, and its end not seen: a tool that never answered, which may have done its work, or a turn that did not end well.</summary>
    public bool Unfinished { get; init; }

    // for a step the application itself ran: which registered tool, and what it was given while its answer is not known
    internal string? Tool { get; init; }
    internal string? Arguments { get; init; }

    // the request (SessionContextLog.AddRequestAsync) it is the words of, or whose turn it began or ended
    internal string? Request { get; init; }
}

/// <summary>One entry of a <see cref="SessionContext"/>. Immutable, and never deleted: a later entry may supersede it,
/// and it then stays in the log, out of <see cref="SessionContext.Live"/>.</summary>
public sealed record SessionContextEntry
{
    /// <summary>The id, unique in the context.</summary>
    public required string Id { get; init; }

    /// <summary>What the entry is about.</summary>
    public required SessionContextKind Kind { get; init; }

    /// <summary>The entry, as its writer wrote it.</summary>
    public required string Text { get; init; }

    /// <summary>Who wrote it.</summary>
    public required SessionContextAuthor Author { get; init; }

    /// <summary>A few words saying what it is about; null when none.</summary>
    public string? Subject { get; init; }

    /// <summary>The id of the earlier entry this one replaces; null when it replaces none.</summary>
    public string? Supersedes { get; init; }

    /// <summary>Who said it, as the host names them. Null = nobody in particular; an agent's entry is named by its
    /// <see cref="Conversation"/>, except a step the application itself found the end of
    /// (<see cref="SessionContextLog.TheApplication"/>).</summary>
    public string? By { get; init; }

    /// <summary>When it was said or happened. Null = not stated.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>Where the original is, in words that lead back to it: a message id, a file and line, the reference of a memory
    /// entry; for a tool's step, the agent's own call id.</summary>
    public string? Reference { get; init; }

    /// <summary>The agent and conversation it belongs to: whom the host's words were sent to, or who made the entry. Null for what
    /// the host wrote outside a turn. <see cref="AgentHandover.Decide"/> reads which conversation can go on from it.</summary>
    public AgentConversationSource? Conversation { get; init; }

    /// <summary>Begun, and its end not seen: a tool that never answered, which may have done its work, or a turn that did not end well.</summary>
    public bool Unfinished { get; init; }

    /// <summary>For a step the application ran itself, whichever agent asked for it: the registered name of its tool, written down before the
    /// tool ran. Null for any other entry: a step of the agent's own, and a call that never ran, since somebody refused it or had not answered yet.</summary>
    public string? Tool { get; internal init; }

    // what that tool was given, while its answer is not known
    internal string? Arguments { get; init; }

    /// <summary>The <see cref="SessionContextRequest.Id"/> this is the words of, or whose turn it began or ended; null for any other entry. What
    /// was done for a request stands between its words and the next work that was asked.</summary>
    public string? Request { get; internal init; }
}

/// <summary>The context of a session, kept apart from any one agent: an append-only log of typed entries that
/// any provider's rendering (<see cref="IContextRendering"/>) can carry to its agent. Immutable — an append returns a
/// new context. <b>No model writes it and none rewrites it</b>: the host appends its own entries, and an agent's are read off
/// the events of its turn (<see cref="SessionContextLog.RecordAsync"/>) or come through a tool the host exposes.
/// <para>An entry replaces an earlier one by id; the earlier stays in <see cref="Entries"/>, out of <see cref="Live"/>.
/// The log has no bound; each rendering has one. <see cref="SessionContextLog"/> keeps one in the registered conversation
/// store; a host that keeps its own rebuilds one with <see cref="FromEntries"/>.</para></summary>
public sealed class SessionContext
{
    private readonly SessionContextEntry[] _entries;
    private readonly Dictionary<string, int> _index;
    private readonly HashSet<string> _superseded;

    private SessionContext(SessionContextEntry[] entries, Dictionary<string, int> index, HashSet<string> superseded)
    {
        _entries = entries;
        _index = index;
        _superseded = superseded;
    }

    /// <summary>A context with no entries.</summary>
    public static SessionContext Empty { get; } = new([], new Dictionary<string, int>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Every entry, in the order it was appended — superseded ones included.</summary>
    public IReadOnlyList<SessionContextEntry> Entries => _entries;

    /// <summary>How many entries there are.</summary>
    public int Count => _entries.Length;

    /// <summary>The entries no later entry supersedes, in the order they were appended.</summary>
    public IReadOnlyList<SessionContextEntry> Live => [.. _entries.Where(e => !_superseded.Contains(e.Id))];

    /// <summary>The entries a later one superseded, in the order they were appended.</summary>
    public IReadOnlyList<SessionContextEntry> Replaced => [.. _entries.Where(e => _superseded.Contains(e.Id))];

    /// <summary>What was left off, in the order it was appended: the requests an agent was asked and gave no finished answer to, the steps
    /// nobody knows the end of, and the lists that hold something still to do. Empty when the work is done as far as the record can say.
    /// To close one, supersede it: with what became of it, or with a word that it is no longer wanted.</summary>
    public IReadOnlyList<SessionContextEntry> LeftOff => [.. Live.Where(e => e.Kind switch
    {
        SessionContextKind.Work => NoFinishedAnswer(e),
        SessionContextKind.Step => e.Unfinished,
        SessionContextKind.Plan => e.Text.Split('\n').Any(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith("[x] ", StringComparison.Ordinal)),
        _ => false,
    })];

    /// <summary>Whether an agent was asked this and nothing says it was answered to its end: no good end of a turn that was for it, which
    /// for words typed straight into a turn is one that stands between them and the next request.</summary>
    internal bool NoFinishedAnswer(SessionContextEntry request) =>
        request is { Kind: SessionContextKind.Work, Conversation: not null } && !(request.Request is not null ? _entries : _entries
            .Skip(_index[request.Id] + 1).TakeWhile(e => e.Kind != SessionContextKind.Work || e.Conversation is null))
            .Any(e => GoodEnd(e) && e.Request == request.Request);

    /// <summary>Whether this is what an agent said last in a turn that ended well.</summary>
    internal static bool GoodEnd(SessionContextEntry e) => e is { Kind: SessionContextKind.Standing, Author: SessionContextAuthor.Agent, Unfinished: false };

    /// <summary>The entry with this id, or null.</summary>
    public SessionContextEntry? Find(string id) => id is not null && _index.TryGetValue(id, out var at) ? _entries[at] : null;

    /// <summary>Whether a later entry supersedes <paramref name="id"/>.</summary>
    public bool IsSuperseded(string id) => id is not null && _superseded.Contains(id);

    /// <summary>The id of the entry that supersedes <paramref name="id"/>; null when none does.</summary>
    public string? SupersededBy(string id) =>
        id is null || !_superseded.Contains(id) ? null : _entries.First(e => string.Equals(e.Supersedes, id, StringComparison.Ordinal)).Id;

    /// <summary>The entries from position <paramref name="seen"/> on: what a conversation told up to there has not heard.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seen"/> is below 0 or above <see cref="Count"/>.</exception>
    public IReadOnlyList<SessionContextEntry> Since(int seen)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seen);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seen, _entries.Length);
        return _entries[seen..];
    }

    /// <summary>Append one entry; the context returned has it last.</summary>
    /// <param name="note">What to append.</param>
    /// <param name="author">Who wrote it.</param>
    /// <exception cref="ArgumentException">The text is blank; the id is blank, holds whitespace or a control
    /// character, or is already used; the entry supersedes an id that is unknown, already superseded, of another kind or
    /// its own; an agent's entry is of kind <see cref="SessionContextKind.Work"/> or supersedes the host's.</exception>
    public SessionContext Append(SessionContextNote note, SessionContextAuthor author)
    {
        var builder = new Builder(this);
        builder.Append(note, author);
        return builder.Build();
    }

    /// <summary>Rebuild a context from the entries a host kept, in order, by appending each: a stored record that breaks a
    /// rule of the log is refused rather than read.</summary>
    /// <exception cref="ArgumentException">An entry breaks a rule of <see cref="Append"/>.</exception>
    public static SessionContext FromEntries(IEnumerable<SessionContextEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var builder = new Builder(Empty);
        foreach (var e in entries)
            builder.Append(new SessionContextNote(e.Kind, e.Text)
            {
                Id = e.Id, Subject = e.Subject, Supersedes = e.Supersedes, By = e.By, At = e.At, Reference = e.Reference,
                Conversation = e.Conversation, Unfinished = e.Unfinished, Tool = e.Tool, Arguments = e.Arguments, Request = e.Request,
            }, e.Author);
        return builder.Build();
    }

    internal static SessionContextEntry Entry(string id, SessionContextNote note, SessionContextAuthor author) => new()
    {
        Id = id, Kind = note.Kind, Text = note.Text, Author = author, Subject = note.Subject, Supersedes = note.Supersedes,
        By = note.By, At = note.At, Reference = note.Reference, Conversation = note.Conversation, Unfinished = note.Unfinished,
        Tool = note.Tool, Arguments = note.Arguments, Request = note.Request,
    };

    /// <summary>The context as it was before the entry with this id.</summary>
    internal SessionContext Before(string id) => FromEntries(_entries[.._index[id]]);

    /// <summary>A context being appended to in place, so that reading a long one does not copy it once an entry.</summary>
    internal sealed class Builder(SessionContext from)
    {
        private readonly List<SessionContextEntry> _entries = [.. from._entries];
        private readonly Dictionary<string, int> _index = new(from._index, StringComparer.Ordinal);
        private readonly HashSet<string> _superseded = new(from._superseded, StringComparer.Ordinal);

        /// <summary>Whether an entry of <paramref name="kind"/> may still replace the one with this id.</summary>
        public bool CanSupersede(string id, SessionContextKind kind) =>
            _index.TryGetValue(id, out var at) && _entries[at].Kind == kind && !_superseded.Contains(id);

        public SessionContextEntry Append(SessionContextNote note, SessionContextAuthor author)
        {
            ArgumentNullException.ThrowIfNull(note);
            if (string.IsNullOrWhiteSpace(note.Text)) throw new ArgumentException("An entry's text is blank.", nameof(note));
            if (author == SessionContextAuthor.Agent && note.Kind == SessionContextKind.Work)
                throw new ArgumentException("The work is the host's words: an agent's entry cannot be of that kind.", nameof(note));

            string id;
            if (note.Id is null)
            {
                var n = _entries.Count + 1;
                while (_index.ContainsKey("e" + n)) n++;
                id = "e" + n;
            }
            else
            {
                id = note.Id;
                if (id.Length == 0 || id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                    throw new ArgumentException($"'{id}' is not an id: it is blank or holds whitespace or a control character.", nameof(note));
                if (_index.ContainsKey(id)) throw new ArgumentException($"The id '{id}' is already used.", nameof(note));
            }

            if (note.Supersedes is { } old)
            {
                if (!_index.TryGetValue(old, out var at)) throw new ArgumentException($"'{old}' supersedes an entry that does not exist.", nameof(note));
                var target = _entries[at];
                if (_superseded.Contains(old)) throw new ArgumentException($"'{old}' is already superseded.", nameof(note));
                if (target.Kind != note.Kind) throw new ArgumentException($"'{old}' is of kind {target.Kind}; an entry replaces only its own kind.", nameof(note));
                if (author == SessionContextAuthor.Agent && target.Author == SessionContextAuthor.Host)
                    throw new ArgumentException($"'{old}' is the host's: an agent's entry cannot replace it.", nameof(note));
                _superseded.Add(old);
            }

            var entry = Entry(id, note, author);
            _index[id] = _entries.Count;
            _entries.Add(entry);
            return entry;
        }

        public SessionContext Build() => new([.. _entries], _index, _superseded);
    }
}
