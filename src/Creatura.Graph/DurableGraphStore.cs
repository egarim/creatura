using System.Text;
using System.Text.Json;

namespace Creatura.Graph;

/// <summary>
/// One line of a durable store's journal (docs/cognitive-graph/durable-store.md). <see cref="Kind"/> says which write it
/// was; the fields that write needs are set and the rest are left out of the file. A write that came with a
/// contribution carries it on the same line, so the knowledge and the terms it was given on are one record and a
/// crash cannot keep one without the other.
/// </summary>
public sealed record GraphJournalEntry(string Kind, DateTimeOffset At)
{
    public const string PutNode = "put-node";
    public const string PutEdge = "put-edge";
    public const string Verify = "verify";
    public const string Outcome = "outcome";
    public const string Supersede = "supersede";
    public const string Delete = "delete";
    public const string Import = "import";

    /// <summary>A contribution recorded, or reviewed, on its own.</summary>
    public const string Contribute = "contribution";

    public GraphCaller? Caller { get; init; }

    public GraphNode? Node { get; init; }

    public GraphEdge? Edge { get; init; }

    public Contribution? Contribution { get; init; }

    public string? Id { get; init; }

    public string? ById { get; init; }

    public string? Evidence { get; init; }

    public string? Verifier { get; init; }

    public bool? Held { get; init; }

    public string? Reason { get; init; }

    public GraphSnapshot? Snapshot { get; init; }
}

/// <summary>
/// A graph that survives a restart: an <see cref="InMemoryGraphStore"/> with every applied write appended to a
/// JSON-lines journal and the journal replayed when the store is opened. A journal rather than a database because the
/// graph's contract is still <see cref="IGraphStore"/> and no engine has been chosen (issue #109); a journal keeps
/// exactly the writes the policy admitted, in the order it admitted them, and replaying them through the same store
/// rebuilds the same graph. A refused write is not journaled, so a replay never has to decide a second time.
/// <para>
/// Replay reads the file and never writes it — apart from cutting off a torn last line, which is what a crash in the
/// middle of an append leaves — so opening one journal any number of times gives the same graph and the same
/// contributions, and none of them twice. The journal is append-only: a deletion is a tombstone in memory and a
/// <c>delete</c> line on disk, and the lines before it stay until the file is compacted, which this store does not do.
/// </para>
/// </summary>
public sealed class DurableGraphStore : IGraphStore, IDisposable
{
    /// <summary>How journal lines are written: the snapshot's own camelCase contract, one object to a line.</summary>
    public static readonly JsonSerializerOptions Json = new(GraphSnapshot.Json) { WriteIndented = false };

    private readonly object _write = new();
    private readonly InMemoryGraphStore _graph;
    private readonly Dictionary<string, Contribution> _contributions = new(StringComparer.Ordinal);
    private StreamWriter? _journal;

    /// <summary>Opens the journal at <paramref name="path"/>, creating it when there is none, and replays every line in it.</summary>
    public DurableGraphStore(string path, GraphSchema? schema = null, IGraphAccessPolicy? policy = null)
    {
        Path = System.IO.Path.GetFullPath(path);
        _graph = new InMemoryGraphStore(schema, policy);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        Replayed = Replay();
        var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read);
        _journal = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
    }

    /// <summary>The journal file.</summary>
    public string Path { get; }

    /// <summary>How many journal lines were replayed when the store was opened.</summary>
    public int Replayed { get; }

    public GraphSchema Schema => _graph.Schema;

    public IGraphAccessPolicy Policy => _graph.Policy;

    public int NodeCount => _graph.NodeCount;

    public int EdgeCount => _graph.EdgeCount;

    /// <summary>How many contributions the store holds, to anything.</summary>
    public int ContributionCount { get { lock (_write) return _contributions.Count; } }

    /// <summary>The store's own account of what was done to it, replayed writes included, at the moments they were first made.</summary>
    public IReadOnlyList<GraphAuditEntry> Audit => _graph.Audit;

    public DurableGraphSession Open(GraphCaller caller) => new(this, _graph, caller);

    ICognitiveGraph IGraphStore.Open(GraphCaller caller) => Open(caller);

    public GraphSnapshot Export(GraphCaller caller, GraphQuery? query = null) => _graph.Export(caller, query);

    public GraphImport Import(GraphCaller caller, GraphSnapshot snapshot, DateTimeOffset? at = null)
    {
        var stamp = at ?? DateTimeOffset.UtcNow;
        // The snapshot is cleaned before anything is written, so the journal never holds what the store would have
        // redacted.
        var clean = snapshot with
        {
            Nodes = [.. snapshot.Nodes.Select(InMemoryGraphStore.Clean)],
            Edges = [.. snapshot.Edges.Select(InMemoryGraphStore.Clean)],
        };
        lock (_write)
        {
            var result = _graph.Import(caller, clean, stamp);
            if (result.Taken > 0)
                Append(new GraphJournalEntry(GraphJournalEntry.Import, stamp) { Caller = caller, Snapshot = clean });
            return result;
        }
    }

    public void Dispose()
    {
        lock (_write)
        {
            _journal?.Dispose();
            _journal = null;
        }
    }

    // ---------------------------------------------------------------- writes

    internal GraphMutation PutNode(GraphCaller caller, GraphNode node, Contribution? contribution, DateTimeOffset at)
    {
        node = InMemoryGraphStore.Clean(node);
        lock (_write)
        {
            var given = contribution is null ? null : Admit(contribution, node.Id, at);
            if (given is { Refusal: { } refused }) return refused;
            var mutation = _graph.PutNodeAs(caller, node, at);
            if (!mutation.Applied) return mutation;
            if (given?.Contribution is { } kept) _contributions[kept.Id] = kept;
            Append(new GraphJournalEntry(GraphJournalEntry.PutNode, at) { Caller = caller, Node = node, Contribution = given?.Contribution });
            return mutation;
        }
    }

    internal GraphMutation PutEdge(GraphCaller caller, GraphEdge edge, Contribution? contribution, DateTimeOffset at)
    {
        edge = InMemoryGraphStore.Clean(edge);
        lock (_write)
        {
            var given = contribution is null ? null : Admit(contribution, edge.Id, at);
            if (given is { Refusal: { } refused }) return refused;
            var mutation = _graph.PutEdgeAs(caller, edge, at);
            if (!mutation.Applied) return mutation;
            if (given?.Contribution is { } kept) _contributions[kept.Id] = kept;
            Append(new GraphJournalEntry(GraphJournalEntry.PutEdge, at) { Caller = caller, Edge = edge, Contribution = given?.Contribution });
            return mutation;
        }
    }

    internal GraphMutation Verify(GraphCaller caller, string id, string evidence, string verifier, DateTimeOffset at)
    {
        var clean = GraphRedaction.Evidence(evidence) ?? "";
        lock (_write)
        {
            var mutation = _graph.VerifyAs(caller, id, clean, verifier, at);
            if (mutation.Applied)
                Append(new GraphJournalEntry(GraphJournalEntry.Verify, at) { Caller = caller, Id = id, Evidence = clean, Verifier = verifier });
            return mutation;
        }
    }

    internal GraphMutation RecordOutcome(GraphCaller caller, string id, bool held, DateTimeOffset at)
    {
        lock (_write)
        {
            var mutation = _graph.RecordOutcomeAs(caller, id, held, at);
            if (mutation.Applied)
                Append(new GraphJournalEntry(GraphJournalEntry.Outcome, at) { Caller = caller, Id = id, Held = held });
            return mutation;
        }
    }

    internal GraphMutation Supersede(GraphCaller caller, string id, string byId, DateTimeOffset at)
    {
        lock (_write)
        {
            var mutation = _graph.SupersedeAs(caller, id, byId, at);
            if (mutation.Applied)
                Append(new GraphJournalEntry(GraphJournalEntry.Supersede, at) { Caller = caller, Id = id, ById = byId });
            return mutation;
        }
    }

    internal GraphMutation Delete(GraphCaller caller, string id, string reason, DateTimeOffset at)
    {
        // Redacted before the store sees it, so the audit in memory and the line on disk say the same thing.
        var clean = GraphRedaction.Text(reason);
        lock (_write)
        {
            var mutation = _graph.DeleteAs(caller, id, clean, at);
            if (mutation.Applied)
                Append(new GraphJournalEntry(GraphJournalEntry.Delete, at) { Caller = caller, Id = id, Reason = clean });
            return mutation;
        }
    }

    /// <summary>Records a contribution to knowledge that is already in the graph and that this caller may revise.</summary>
    internal GraphMutation Contribute(GraphCaller caller, Contribution contribution, DateTimeOffset at)
    {
        lock (_write)
        {
            if (!Revisable(caller, contribution.Knowledge))
                return GraphMutation.Refuse(contribution.Id, "no such knowledge, or none this caller may revise");
            var given = Admit(contribution, contribution.Knowledge, at);
            if (given.Refusal is { } refused) return refused;
            _contributions[given.Contribution!.Id] = given.Contribution;
            Append(new GraphJournalEntry(GraphJournalEntry.Contribute, at) { Caller = caller, Contribution = given.Contribution });
            return new GraphMutation(MutationKind.Added, given.Contribution.Id);
        }
    }

    /// <summary>
    /// Approves or disputes a contribution, or puts it back to pending. Refused when the reviewer is the contributor:
    /// nobody approves their own contribution, for the same reason no agent verifies its own claim.
    /// </summary>
    internal GraphMutation Review(GraphCaller caller, string contributionId, ContributionApproval approval, DateTimeOffset at)
    {
        lock (_write)
        {
            if (!_contributions.TryGetValue(contributionId, out var held) || !Revisable(caller, held.Knowledge))
                return GraphMutation.Refuse(contributionId, "no such contribution, or none this caller may review");
            if (string.Equals(caller.Agent, held.Contributor, StringComparison.Ordinal))
                return GraphMutation.Refuse(contributionId, $"{caller.Agent} contributed this and may not review it");
            if (held.Approval == approval) return new GraphMutation(MutationKind.Unchanged, contributionId, $"already {approval.ToString().ToLowerInvariant()}");
            var reviewed = held with
            {
                Approval = approval,
                ReviewedBy = approval == ContributionApproval.Pending ? null : caller.Agent,
            };
            _contributions[contributionId] = reviewed;
            Append(new GraphJournalEntry(GraphJournalEntry.Contribute, at) { Caller = caller, Contribution = reviewed });
            return new GraphMutation(MutationKind.Revised, contributionId, approval.ToString().ToLowerInvariant());
        }
    }

    // ---------------------------------------------------------------- reads

    /// <summary>The contributions to one piece of knowledge, oldest first, when this caller may read the knowledge itself.</summary>
    internal IReadOnlyList<Contribution> ContributionsTo(GraphCaller caller, string knowledgeId)
    {
        if (!Readable(caller, knowledgeId)) return [];
        lock (_write)
        {
            return _contributions.Values
                .Where(c => string.Equals(c.Knowledge, knowledgeId, StringComparison.Ordinal))
                .OrderBy(c => c.At)
                .ThenBy(c => c.Id, StringComparer.Ordinal)
                .ToList();
        }
    }

    internal Contribution? ContributionAs(GraphCaller caller, string contributionId)
    {
        Contribution? held;
        lock (_write) _contributions.TryGetValue(contributionId, out held);
        return held is not null && Readable(caller, held.Knowledge) ? held : null;
    }

    // ---------------------------------------------------------------- the internals

    private sealed record Admission(Contribution? Contribution, GraphMutation? Refusal);

    /// <summary>The contribution as it will be kept, or why it will not be: new contributions start pending whatever they say.</summary>
    private Admission Admit(Contribution contribution, string knowledgeId, DateTimeOffset at)
    {
        if (contribution.Knowledge.Length > 0 && !string.Equals(contribution.Knowledge, knowledgeId, StringComparison.Ordinal))
            return new(null, GraphMutation.Refuse(contribution.Id, $"the contribution is to '{contribution.Knowledge}', not to '{knowledgeId}'"));
        if (contribution.Problem() is { } problem)
            return new(null, GraphMutation.Refuse(GraphRedaction.SafeId(contribution.Id), problem));
        if (_contributions.ContainsKey(contribution.Id))
            return new(null, GraphMutation.Refuse(contribution.Id, "a contribution with this id is already recorded"));
        return new(contribution.Clean() with
        {
            Knowledge = knowledgeId,
            Approval = ContributionApproval.Pending,
            ReviewedBy = null,
            At = contribution.At == default ? at : contribution.At,
        }, null);
    }

    private bool Readable(GraphCaller caller, string id) =>
        _graph.NodeAs(caller, id) is not null || _graph.EdgeAs(caller, id) is not null;

    private bool Revisable(GraphCaller caller, string id)
    {
        var warrant = _graph.NodeAs(caller, id)?.Warrant ?? _graph.EdgeAs(caller, id)?.Warrant;
        return warrant is not null && Policy.MayWrite(caller, warrant.Scope);
    }

    private void Append(GraphJournalEntry entry)
    {
        var journal = _journal ?? throw new ObjectDisposedException(nameof(DurableGraphStore));
        journal.WriteLine(JsonSerializer.Serialize(entry, Json));
        journal.Flush();
        ((FileStream)journal.BaseStream).Flush(flushToDisk: true);
    }

    /// <summary>
    /// Rebuilds the graph from the journal, line by line, at the moments and as the callers the writes were first made.
    /// A line that does not replay is an error and not a skip: a journal that replays to a different graph than the one
    /// that wrote it has lost knowledge, and saying so is the only honest thing to do with it.
    /// </summary>
    private int Replay()
    {
        if (!File.Exists(Path)) return 0;
        RepairTornTail();
        var count = 0;
        var number = 0;
        foreach (var line in File.ReadLines(Path))
        {
            number++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            GraphJournalEntry entry;
            try
            {
                entry = JsonSerializer.Deserialize<GraphJournalEntry>(line, Json) ?? throw new JsonException("empty entry");
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{Path}:{number} is not a graph journal entry: {e.Message}", e);
            }

            Apply(entry, number);
            count++;
        }

        return count;
    }

    private void Apply(GraphJournalEntry entry, int number)
    {
        var caller = entry.Caller ?? throw Bad(number, "names no caller");
        var at = entry.At;
        GraphMutation? mutation = entry.Kind switch
        {
            GraphJournalEntry.PutNode => _graph.PutNodeAs(caller, entry.Node ?? throw Bad(number, "has no node"), at),
            GraphJournalEntry.PutEdge => _graph.PutEdgeAs(caller, entry.Edge ?? throw Bad(number, "has no edge"), at),
            GraphJournalEntry.Verify => _graph.VerifyAs(caller, Need(entry.Id), entry.Evidence ?? "", entry.Verifier ?? "", at),
            GraphJournalEntry.Outcome => _graph.RecordOutcomeAs(caller, Need(entry.Id), entry.Held ?? throw Bad(number, "has no outcome"), at),
            GraphJournalEntry.Supersede => _graph.SupersedeAs(caller, Need(entry.Id), Need(entry.ById), at),
            GraphJournalEntry.Delete => _graph.DeleteAs(caller, Need(entry.Id), entry.Reason ?? "", at),
            GraphJournalEntry.Import => Imported(_graph.Import(caller, entry.Snapshot ?? throw Bad(number, "has no snapshot"), at)),
            GraphJournalEntry.Contribute => null,
            _ => throw Bad(number, $"is a '{entry.Kind}', which this store does not know"),
        };
        if (mutation is { Applied: false })
            throw Bad(number, $"did not replay: {mutation.Kind.ToString().ToLowerInvariant()} {mutation.Id}{(mutation.Reason is null ? "" : $": {mutation.Reason}")}");

        // Keyed by id, so a contribution reviewed three times is one contribution in its latest state.
        if (entry.Contribution is { } contribution)
        {
            if (string.IsNullOrWhiteSpace(contribution.Id) || string.IsNullOrWhiteSpace(contribution.Knowledge))
                throw Bad(number, "has a contribution without an id or the knowledge it is to");
            _contributions[contribution.Id] = contribution;
        }
        else if (entry.Kind == GraphJournalEntry.Contribute)
        {
            throw Bad(number, "is a contribution line with no contribution");
        }

        string Need(string? value) => value ?? throw Bad(number, "has no id");
    }

    private static GraphMutation Imported(GraphImport import) =>
        import.Taken > 0 ? new GraphMutation(MutationKind.Added, "import") : GraphMutation.Refuse("import", "nothing in the snapshot was taken");

    private InvalidDataException Bad(int number, string why) => new($"{Path}:{number} {why}");

    /// <summary>
    /// Cuts off a last line that a crash left half-written, so that the next append starts on a line of its own. A last
    /// line that parses is kept and finished with the newline it was missing; anything else in the file is replayed or
    /// refused as it stands.
    /// </summary>
    private void RepairTornTail()
    {
        using var stream = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (stream.Length == 0) return;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (bytes[^1] == (byte)'\n') return;
        var start = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        var tail = Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
        try
        {
            if (JsonSerializer.Deserialize<GraphJournalEntry>(tail, Json) is not null)
            {
                stream.Seek(0, SeekOrigin.End);
                stream.WriteByte((byte)'\n');
                return;
            }
        }
        catch (JsonException)
        {
        }

        stream.SetLength(start);
    }
}

/// <summary>
/// One caller's view of a durable store: the same reads as a <see cref="GraphSession"/>, and every write journaled
/// once the policy has admitted it. Contributions are made through the session too, so the contributor's caller is as
/// fixed as anybody else's.
/// </summary>
public sealed class DurableGraphSession : ICognitiveGraph
{
    private readonly DurableGraphStore _store;
    private readonly GraphSession _reads;

    internal DurableGraphSession(DurableGraphStore store, InMemoryGraphStore graph, GraphCaller caller)
    {
        _store = store;
        _reads = new GraphSession(graph, caller);
        Caller = caller;
    }

    public GraphCaller Caller { get; }

    public IGraphAccessPolicy Policy => _store.Policy;

    public GraphSchema Schema => _store.Schema;

    public int NodeCount => _reads.NodeCount;

    public int EdgeCount => _reads.EdgeCount;

    public GraphNode? Node(string id) => _reads.Node(id);

    public GraphEdge? Edge(string id) => _reads.Edge(id);

    public IReadOnlyList<GraphNode> Nodes(GraphQuery? query = null) => _reads.Nodes(query);

    public IReadOnlyList<GraphEdge> Edges(GraphQuery? query = null) => _reads.Edges(query);

    public IReadOnlyList<GraphEdge> Adjacent(string nodeId, GraphQuery? query = null) => _reads.Adjacent(nodeId, query);

    public GraphWalk Walk(string from, GraphTraversalOptions? options = null) => _reads.Walk(from, options);

    public GraphWalk Path(string from, string to, GraphTraversalOptions? options = null) => _reads.Path(from, to, options);

    public IReadOnlyList<GraphContradiction> Contradictions(GraphQuery? query = null) => _reads.Contradictions(query);

    public GraphMutation Put(GraphNode node) => _store.PutNode(Caller, node, null, DateTimeOffset.UtcNow);

    public GraphMutation Put(GraphEdge edge) => _store.PutEdge(Caller, edge, null, DateTimeOffset.UtcNow);

    /// <summary>Adds or revises a node and records who contributed it, on what terms, in one journal line. Nothing is written when either is refused.</summary>
    public GraphMutation Put(GraphNode node, Contribution contribution) => _store.PutNode(Caller, node, contribution, DateTimeOffset.UtcNow);

    public GraphMutation Put(GraphEdge edge, Contribution contribution) => _store.PutEdge(Caller, edge, contribution, DateTimeOffset.UtcNow);

    /// <summary>Records a contribution to knowledge already in the graph, named by <see cref="Contribution.Knowledge"/>.</summary>
    public GraphMutation Contribute(Contribution contribution) => _store.Contribute(Caller, contribution, DateTimeOffset.UtcNow);

    /// <summary>Approves or disputes a contribution as this caller, who may not be its contributor.</summary>
    public GraphMutation Review(string contributionId, ContributionApproval approval) => _store.Review(Caller, contributionId, approval, DateTimeOffset.UtcNow);

    /// <summary>Who contributed one piece of knowledge, and on what terms; empty when this caller may not read it.</summary>
    public IReadOnlyList<Contribution> Contributions(string knowledgeId) => _store.ContributionsTo(Caller, knowledgeId);

    public Contribution? Contribution(string contributionId) => _store.ContributionAs(Caller, contributionId);

    public GraphMutation Verify(string id, string evidence, string verifier) => _store.Verify(Caller, id, evidence, verifier, DateTimeOffset.UtcNow);

    public GraphMutation RecordOutcome(string id, bool held) => _store.RecordOutcome(Caller, id, held, DateTimeOffset.UtcNow);

    public GraphMutation Supersede(string id, string byId) => _store.Supersede(Caller, id, byId, DateTimeOffset.UtcNow);

    public GraphMutation Delete(string id, string reason) => _store.Delete(Caller, id, reason, DateTimeOffset.UtcNow);
}
