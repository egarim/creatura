using System.Text.Json;

namespace Creatura.Graph.Tests;

/// <summary>
/// The durable store: knowledge and the contributions behind it written to a JSON-lines journal and replayed on open.
/// Every name, message and file in here is invented; nothing is a real person's.
/// </summary>
public sealed class DurableGraphTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "creatura-durable-" + Guid.NewGuid().ToString("N"));

    private string Journal => Path.Combine(_dir, "graph.jsonl");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static Contribution From(string id, string contributor, string message) => new(id, contributor)
    {
        SourceMessage = message,
        Consent = true,
        PermittedUses = ["answer-questions"],
    };

    [Fact]
    public void ANodeKeepsBothContributorsAndTheirApprovalAcrossARestart()
    {
        using (var store = new DurableGraphStore(Journal, GraphSchema.Benchmark()))
        {
            var alice = store.Open(Graphs.Alice);
            var bob = store.Open(Graphs.Bob);
            Assert.True(alice.Put(Graphs.Node("place:harbour", "Place"), From("c-alice", "alice", "The harbour opens at six.")).Applied);
            Assert.True(bob.Put(Graphs.Node("place:harbour", "Place"), From("c-bob", "bob", "The harbour opens at six on weekdays.")).Applied);

            // Each reviews the other's contribution; neither may review their own.
            Assert.Equal(MutationKind.Refused, alice.Review("c-alice", ContributionApproval.Approved).Kind);
            Assert.True(bob.Review("c-alice", ContributionApproval.Approved).Applied);
            Assert.True(alice.Review("c-bob", ContributionApproval.Disputed).Applied);
        }

        using (var reopened = new DurableGraphStore(Journal, GraphSchema.Benchmark()))
        {
            var graph = reopened.Open(Graphs.Alice);
            var node = graph.Node("place:harbour");
            Assert.NotNull(node);
            Assert.Equal(2, node!.Warrant.Revision);

            var contributions = graph.Contributions("place:harbour");
            Assert.Equal(["alice", "bob"], contributions.Select(c => c.Contributor).Order(StringComparer.Ordinal));
            Assert.Equal(ContributionApproval.Approved, contributions.Single(c => c.Contributor == "alice").Approval);
            Assert.Equal("bob", contributions.Single(c => c.Contributor == "alice").ReviewedBy);
            Assert.Equal(ContributionApproval.Disputed, contributions.Single(c => c.Contributor == "bob").Approval);
            Assert.Equal("alice", contributions.Single(c => c.Contributor == "bob").ReviewedBy);
        }
    }

    [Fact]
    public void EveryJournalLineCarriesTheContributionFields()
    {
        using (var store = new DurableGraphStore(Journal))
        {
            var graph = store.Open(Graphs.Alice);
            var contribution = new Contribution("c-photo", "alice")
            {
                SourceMessage = "Photo of the old lighthouse, taken by me.",
                MediaReference = "media/lighthouse-01.jpg",
                Consent = true,
                PermittedUses = ["answer-questions", "show-in-demo"],
            };
            Assert.True(graph.Put(Graphs.Node("place:lighthouse", "Place"), contribution).Applied);
            Assert.True(store.Open(Graphs.Bob).Review("c-photo", ContributionApproval.Approved).Applied);
        }

        var lines = File.ReadAllLines(Journal);
        Assert.Equal(2, lines.Length);
        var approvals = new List<string>();
        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            var c = doc.RootElement.GetProperty("contribution");
            Assert.Equal("c-photo", c.GetProperty("id").GetString());
            Assert.Equal("alice", c.GetProperty("contributor").GetString());
            Assert.Equal("place:lighthouse", c.GetProperty("knowledge").GetString());
            Assert.Equal("Photo of the old lighthouse, taken by me.", c.GetProperty("sourceMessage").GetString());
            Assert.Equal("media/lighthouse-01.jpg", c.GetProperty("mediaReference").GetString());
            Assert.True(c.GetProperty("consent").GetBoolean());
            Assert.Equal(["answer-questions", "show-in-demo"], c.GetProperty("permittedUses").EnumerateArray().Select(u => u.GetString()!));
            approvals.Add(c.GetProperty("approval").GetString()!);
        }

        Assert.Equal(["Pending", "Approved"], approvals);
        Assert.Equal(GraphJournalEntry.PutNode, JsonDocument.Parse(lines[0]).RootElement.GetProperty("kind").GetString());
        Assert.Equal(GraphJournalEntry.Contribute, JsonDocument.Parse(lines[1]).RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public void AnExistingJournalIsReplayedOnOpen()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllLines(Journal,
        [
            """{"kind":"put-node","at":"2026-01-05T09:00:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"node":{"id":"person:river-keeper","entityType":"Person","category":"Social","summary":"Keeps the river gauge."}}""",
            """{"kind":"contribution","at":"2026-01-05T09:01:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"contribution":{"id":"c-gauge","contributor":"carol","knowledge":"person:river-keeper","sourceMessage":"Carol told us who keeps the gauge.","consent":true,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:01:00+00:00"}}""",
        ]);

        using var store = new DurableGraphStore(Journal);
        Assert.Equal(2, store.Replayed);

        var graph = store.Open(Graphs.Alice);
        var node = graph.Node("person:river-keeper");
        Assert.NotNull(node);
        Assert.Equal(GraphCategory.Social, node!.Category);
        Assert.Equal("Keeps the river gauge.", node.Summary);

        var contribution = Assert.Single(graph.Contributions("person:river-keeper"));
        Assert.Equal("carol", contribution.Contributor);
        Assert.Equal("Carol told us who keeps the gauge.", contribution.SourceMessage);
        Assert.True(contribution.Consent);
        Assert.True(contribution.Permits("answer-questions"));
        Assert.Equal(ContributionApproval.Pending, contribution.Approval);

        // The replayed write is in the audit at the moment it was first made.
        Assert.Equal(DateTimeOffset.Parse("2026-01-05T09:00:00+00:00"), Assert.Single(store.Audit).At);
    }

    [Fact]
    public void ReplayIsIdempotent()
    {
        using (var store = new DurableGraphStore(Journal, GraphSchema.Benchmark()))
        {
            var graph = store.Open(Graphs.Alice);
            graph.Put(Graphs.Node("place:market", "Place"), From("c-market", "alice", "The market is on the square."));
            graph.Put(Graphs.Node("place:square", "Place"));
            graph.Put(Graphs.Edge("e-at", "place:market", "uses", "place:square"));
            graph.RecordOutcome("e-at", held: true);
        }

        var before = File.ReadAllText(Journal);
        var first = Observe();
        var second = Observe();

        Assert.Equal(first, second);
        Assert.Equal(before, File.ReadAllText(Journal));
        Assert.Equal(1, first.Contributions);

        // Recording the same contribution again is refused, not doubled.
        using var again = new DurableGraphStore(Journal, GraphSchema.Benchmark());
        Assert.Equal(MutationKind.Refused, again.Open(Graphs.Alice).Contribute(From("c-market", "alice", "Again.") with { Knowledge = "place:market" }).Kind);
        Assert.Equal(1, again.ContributionCount);

        (string Snapshot, int Contributions, int Nodes, int Edges) Observe()
        {
            using var store = new DurableGraphStore(Journal, GraphSchema.Benchmark());
            var snapshot = store.Export(Graphs.Alice) with { Exported = default };
            return (snapshot.ToJson(), store.ContributionCount, store.NodeCount, store.EdgeCount);
        }
    }

    [Fact]
    public void AContributionWithoutConsentOrASourceIsRefusedAndNothingIsWritten()
    {
        using var store = new DurableGraphStore(Journal);
        var graph = store.Open(Graphs.Alice);

        var noConsent = From("c-1", "alice", "A message.") with { Consent = false };
        var noSource = new Contribution("c-2", "alice") { Consent = true, PermittedUses = ["answer-questions"] };
        var noUse = From("c-3", "alice", "A message.") with { PermittedUses = [] };

        Assert.Equal(MutationKind.Refused, graph.Put(Graphs.Node("thing:a"), noConsent).Kind);
        Assert.Equal(MutationKind.Refused, graph.Put(Graphs.Node("thing:a"), noSource).Kind);
        Assert.Equal(MutationKind.Refused, graph.Put(Graphs.Node("thing:a"), noUse).Kind);
        Assert.Null(graph.Node("thing:a"));
        Assert.Equal(0, new FileInfo(Journal).Length);
    }

    [Fact]
    public void NoSecretReachesTheJournal()
    {
        using (var store = new DurableGraphStore(Journal))
        {
            var graph = store.Open(Graphs.Alice);
            graph.Put(Graphs.Node("thing:a") with { Summary = $"key {SecretCanary.ApiKey}" },
                From("c-1", "alice", $"here it is {SecretCanary.KeyValue}"));
            graph.Delete("thing:a", $"leaked {SecretCanary.Bearer}");
        }

        Assert.False(SecretCanary.AppearsIn(File.ReadAllText(Journal)));
    }

    [Fact]
    public void ATornLastLineIsCutOffAndTheStoreCarriesOn()
    {
        using (var store = new DurableGraphStore(Journal))
            store.Open(Graphs.Alice).Put(Graphs.Node("thing:a"));
        File.AppendAllText(Journal, """{"kind":"put-node","at":"2026-""");

        using (var store = new DurableGraphStore(Journal))
        {
            Assert.Equal(1, store.Replayed);
            Assert.True(store.Open(Graphs.Alice).Put(Graphs.Node("thing:b")).Applied);
        }

        using var reopened = new DurableGraphStore(Journal);
        Assert.Equal(2, reopened.Replayed);
        Assert.Equal(2, reopened.NodeCount);
    }

    [Fact]
    public void ContributionsAreReadOnlyByThoseWhoMayReadTheKnowledge()
    {
        using var store = new DurableGraphStore(Journal);
        store.Open(Graphs.Alice).Put(Graphs.Node("thing:a"), From("c-1", "alice", "A message."));

        Assert.Single(store.Open(Graphs.Bob).Contributions("thing:a"));
        Assert.Empty(store.Open(Graphs.Outsider).Contributions("thing:a"));
        Assert.Null(store.Open(Graphs.Outsider).Contribution("c-1"));
        Assert.Equal(MutationKind.Refused, store.Open(Graphs.Outsider).Review("c-1", ContributionApproval.Disputed).Kind);
    }
}
