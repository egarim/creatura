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
            """{"kind":"put-node","at":"2026-01-05T09:00:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"node":{"id":"person:river-keeper","entityType":"Person","category":"Social","summary":"Keeps the river gauge."},"contribution":{"id":"c-keeper","contributor":"alice","knowledge":"person:river-keeper","sourceMessage":"Alice saw who reads the gauge.","consent":true,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:00:00+00:00"}}""",
            """{"kind":"contribution","at":"2026-01-05T09:01:00+00:00","caller":{"agent":"carol","tenant":"default","workspace":"default"},"contribution":{"id":"c-gauge","contributor":"carol","knowledge":"person:river-keeper","sourceMessage":"Carol told us who keeps the gauge.","consent":true,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:01:00+00:00"}}""",
        ]);

        using var store = new DurableGraphStore(Journal);
        Assert.Equal(2, store.Replayed);

        var graph = store.Open(Graphs.Alice);
        var node = graph.Node("person:river-keeper");
        Assert.NotNull(node);
        Assert.Equal(GraphCategory.Social, node!.Category);
        Assert.Equal("Keeps the river gauge.", node.Summary);

        var contributions = graph.Contributions("person:river-keeper");
        Assert.Equal(["c-keeper", "c-gauge"], contributions.Select(c => c.Id));
        var contribution = graph.Contribution("c-gauge")!;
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
            graph.Put(Graphs.Node("place:square", "Place"), From("c-square", "alice", "The square is in the old town."));
            graph.Put(Graphs.Edge("e-at", "place:market", "uses", "place:square"), From("c-at", "alice", "The market uses the square."));
            graph.RecordOutcome("e-at", held: true);
        }

        var before = File.ReadAllText(Journal);
        var first = Observe();
        var second = Observe();

        Assert.Equal(first, second);
        Assert.Equal(before, File.ReadAllText(Journal));
        Assert.Equal(3, first.Contributions);

        // Recording the same contribution again is refused, not doubled.
        using var again = new DurableGraphStore(Journal, GraphSchema.Benchmark());
        Assert.Equal(MutationKind.Refused, again.Open(Graphs.Alice).Contribute(From("c-market", "alice", "Again.") with { Knowledge = "place:market" }).Kind);
        Assert.Equal(3, again.ContributionCount);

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
            store.Open(Graphs.Alice).Put(Graphs.Node("thing:a"), From("c-a", "alice", "A message."));
        File.AppendAllText(Journal, """{"kind":"put-node","at":"2026-""");

        using (var store = new DurableGraphStore(Journal))
        {
            Assert.Equal(1, store.Replayed);
            Assert.True(store.Open(Graphs.Alice).Put(Graphs.Node("thing:b"), From("c-b", "alice", "Another message.")).Applied);
        }

        using var reopened = new DurableGraphStore(Journal);
        Assert.Equal(2, reopened.Replayed);
        Assert.Equal(2, reopened.NodeCount);
    }

    [Fact]
    public void ACallerMayNotRecordAContributionInSomebodyElsesNameAndSoCannotApproveTheirOwn()
    {
        using (var store = new DurableGraphStore(Journal))
        {
            var alice = store.Open(Graphs.Alice);
            var forged = From("c-forged", "carol", "Carol said so, says Alice.");

            var put = alice.Put(Graphs.Node("thing:a"), forged);
            Assert.Equal(MutationKind.Refused, put.Kind);
            Assert.Contains("own contribution", put.Reason);
            Assert.Null(alice.Node("thing:a"));

            Assert.True(alice.Put(Graphs.Node("thing:a"), From("c-own", "alice", "A message.")).Applied);
            Assert.Equal(MutationKind.Refused, alice.Contribute(forged with { Knowledge = "thing:a" }).Kind);

            // With the forgery refused, the only contribution Alice could approve is her own, which she may not.
            Assert.Null(alice.Contribution("c-forged"));
            Assert.Equal(MutationKind.Refused, alice.Review("c-forged", ContributionApproval.Approved).Kind);
            Assert.Equal(MutationKind.Refused, alice.Review("c-own", ContributionApproval.Approved).Kind);
            Assert.Equal(1, store.ContributionCount);
        }

        Assert.Single(File.ReadAllLines(Journal));
        Assert.DoesNotContain("carol", File.ReadAllText(Journal));
    }

    [Fact]
    public void ReplayRefusesAContributionRecordedInSomebodyElsesName()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllLines(Journal, [RiverKeeper, ContributionLine("alice", Gauge)]);
        Assert.Contains($"{Journal}:2", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);

        File.WriteAllLines(Journal, [RiverKeeper.Replace("\"contributor\":\"alice\"", "\"contributor\":\"carol\"")]);
        Assert.Contains($"{Journal}:1", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);
    }

    [Fact]
    public void KnowledgeWithoutAContributionIsRefusedAndNothingIsWritten()
    {
        using (var store = new DurableGraphStore(Journal))
        {
            var graph = store.Open(Graphs.Alice);
            var node = graph.Put(Graphs.Node("thing:a"));
            Assert.Equal(MutationKind.Refused, node.Kind);
            Assert.Equal(DurableGraphStore.Uncontributed, node.Reason);
            Assert.Equal(MutationKind.Refused, graph.Put(Graphs.Edge("e-1", "thing:a", "uses", "thing:b")).Kind);

            // Through the interface too: whoever holds an IGraphStore gets the same refusal.
            IGraphStore asStore = store;
            Assert.Equal(MutationKind.Refused, asStore.Open(Graphs.Alice).Put(Graphs.Node("thing:a")).Kind);

            var snapshot = new GraphSnapshot { Nodes = [Graphs.Node("thing:a"), Graphs.Node("thing:b")] };
            var import = store.Import(Graphs.Alice, snapshot);
            Assert.Equal(0, import.Taken);
            Assert.Equal(2, import.Refused.Count);
            Assert.All(import.Refused, r => Assert.Equal(DurableGraphStore.Uncontributed, r.Reason));

            Assert.Equal(0, store.NodeCount);
            Assert.Equal(0, store.EdgeCount);
        }

        Assert.Equal(0, new FileInfo(Journal).Length);
    }

    [Fact]
    public void ReplayRefusesKnowledgeWithoutAContribution()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllLines(Journal,
        [
            """{"kind":"put-node","at":"2026-01-05T09:00:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"node":{"id":"thing:a","entityType":"thing","category":"Semantic"}}""",
        ]);
        Assert.Contains($"{Journal}:1", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);

        File.WriteAllLines(Journal,
        [
            """{"kind":"import","at":"2026-01-05T09:00:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"snapshot":{"nodes":[{"id":"thing:a","entityType":"thing","category":"Semantic"}]}}""",
        ]);
        Assert.Contains($"{Journal}:1", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);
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

    [Fact]
    public void AContributionIdCannotBeProbedByACallerWhoMayNotReadItsKnowledge()
    {
        using var store = new DurableGraphStore(Journal);
        Assert.True(store.Open(Graphs.Alice).Put(Graphs.Node("thing:a"), From("c-1", "alice", "A message.")).Applied);
        var outsider = store.Open(Graphs.Outsider);

        // Writing the knowledge is refused before the id is looked at, in the same words whether the id is taken or not.
        var taken = outsider.Put(Graphs.Node("thing:a"), From("c-1", "mallory", "Probe."));
        var free = outsider.Put(Graphs.Node("thing:a"), From("c-free", "mallory", "Probe."));
        Assert.Equal(MutationKind.Refused, taken.Kind);
        Assert.Equal(free.Reason, taken.Reason);
        Assert.Equal(free.Reason, outsider.Contribute(From("c-1", "mallory", "Probe.") with { Knowledge = "thing:a" }).Reason);

        // Ids are unique per piece of knowledge, so the same id on knowledge of the outsider's own is simply recorded.
        var own = Graphs.Node("thing:own", warrant: GraphWarrant.Plain with { Scope = Graphs.Outsider.Scope });
        Assert.True(outsider.Put(own, From("c-1", "mallory", "Mine.")).Applied);
        Assert.Equal("mallory", outsider.Contribution("c-1")!.Contributor);
        Assert.Equal("alice", store.Open(Graphs.Bob).Contribution("c-1")!.Contributor);
    }

    [Fact]
    public void ASecretInAPermittedUseIsRefusedAndNeverJournaled()
    {
        using (var store = new DurableGraphStore(Journal))
        {
            var graph = store.Open(Graphs.Alice);
            var leaky = From("c-1", "alice", "A message.") with { PermittedUses = ["answer-questions", SecretCanary.ApiKey] };
            var put = graph.Put(Graphs.Node("thing:a"), leaky);
            Assert.Equal(MutationKind.Refused, put.Kind);
            Assert.Equal(InMemoryGraphStore.RefusedSecret, put.Reason);
            Assert.Null(graph.Node("thing:a"));
        }

        Assert.False(SecretCanary.AppearsIn(File.ReadAllText(Journal)));
    }

    [Fact]
    public void ASecretInAMediaReferenceIsRefusedAndNeverJournaled()
    {
        const string token = "canary-token-0001";
        using (var store = new DurableGraphStore(Journal))
        {
            var graph = store.Open(Graphs.Alice);
            var canary = From("c-canary", "alice", "A message.") with { MediaReference = $"ledger:entry?{SecretCanary.KeyValue}" };
            var embedded = From("c-token", "alice", "A message.") with { MediaReference = $"media/clip-01?token={token}" };

            foreach (var leaky in new[] { canary, embedded })
            {
                var put = graph.Put(Graphs.Node($"thing:{leaky.Id}"), leaky);
                Assert.Equal(MutationKind.Refused, put.Kind);
                Assert.Equal(InMemoryGraphStore.RefusedSecret, put.Reason);
            }

            Assert.Null(graph.Node("thing:c-canary"));
            Assert.Null(graph.Node("thing:c-token"));

            // A query-string token is not one of the credential shapes an identifier is screened for; redaction catches it.
            Assert.False(GraphRedaction.LooksLikeSecret(embedded.MediaReference));
        }

        var journal = File.ReadAllText(Journal);
        Assert.False(SecretCanary.AppearsIn(journal));
        Assert.DoesNotContain(token, journal);
    }

    [Fact]
    public void ASecretAsTheVerifierIsRefusedAndNeverJournaled()
    {
        using (var store = new DurableGraphStore(Journal))
        {
            Assert.True(store.Open(Graphs.Alice).Put(Graphs.Node("thing:a"), From("c-1", "alice", "A message.")).Applied);
            var bob = store.Open(Graphs.Bob);
            foreach (var (_, secret) in SecretCanary.All)
            {
                var verify = bob.Verify("thing:a", "Checked against the gauge.", secret);
                Assert.Equal(MutationKind.Refused, verify.Kind);
                Assert.Equal(InMemoryGraphStore.RefusedSecret, verify.Reason);
            }

            Assert.False(SecretCanary.AppearsIn(string.Join("\n", store.Audit.Select(a => a.ToString()))));
            Assert.True(bob.Verify("thing:a", "Checked against the gauge.", "bob").Applied);
        }

        Assert.Equal(2, File.ReadAllLines(Journal).Length);
        Assert.False(SecretCanary.AppearsIn(File.ReadAllText(Journal)));
    }

    [Fact]
    public void ReplayScrubsASecretWrittenIntoTheJournalByHand()
    {
        Directory.CreateDirectory(_dir);
        var node = RiverKeeper.Replace("\"category\":\"Social\"",
            $"\"category\":\"Social\",\"summary\":{JsonSerializer.Serialize($"key {SecretCanary.ApiKey}")},\"attributes\":{{\"note\":{JsonSerializer.Serialize(SecretCanary.KeyValue)}}}");
        var verify = $$"""{"kind":"verify","at":"2026-01-05T09:02:00+00:00","caller":{"agent":"bob","tenant":"default","workspace":"default"},"id":"person:river-keeper","evidence":{{JsonSerializer.Serialize($"seen {SecretCanary.Bearer}")}},"verifier":"bob"}""";
        var delete = $$"""{"kind":"delete","at":"2026-01-05T09:03:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"id":"person:river-keeper","reason":{{JsonSerializer.Serialize($"leaked {SecretCanary.GitHubToken}")}}}""";
        File.WriteAllLines(Journal, [node, verify]);

        using (var store = new DurableGraphStore(Journal))
        {
            var replayed = store.Open(Graphs.Alice).Node("person:river-keeper");
            Assert.NotNull(replayed);
            Assert.False(SecretCanary.AppearsIn(JsonSerializer.Serialize(replayed, DurableGraphStore.Json)));
            Assert.False(SecretCanary.AppearsIn(store.Export(Graphs.Alice).ToJson()));
        }

        File.WriteAllLines(Journal, [node, verify, delete]);
        using (var store = new DurableGraphStore(Journal))
        {
            Assert.Equal(0, store.NodeCount);
            Assert.False(SecretCanary.AppearsIn(string.Join("\n", store.Audit.Select(a => a.ToString()))));
        }

        // A verifier is a name, not text to scrub, so a secret in one is refused outright.
        File.WriteAllLines(Journal, [node, verify.Replace("\"verifier\":\"bob\"", $"\"verifier\":{JsonSerializer.Serialize(SecretCanary.ApiKey)}")]);
        Assert.Contains($"{Journal}:2", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);

        // A media reference is a reference, not text to scrub: one holding what redaction catches is refused on replay.
        foreach (var reference in new[] { $"ledger:entry?{SecretCanary.KeyValue}", "ledger:entry?token=canary-token-0001" })
        {
            var leaky = RiverKeeper.Replace("\"sourceMessage\":\"Alice saw who reads the gauge.\",",
                $"\"sourceMessage\":\"Alice saw who reads the gauge.\",\"mediaReference\":{JsonSerializer.Serialize(reference)},");
            File.WriteAllLines(Journal, [leaky]);
            Assert.Contains($"{Journal}:1", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);
        }
    }

    private const string RiverKeeper =
        """{"kind":"put-node","at":"2026-01-05T09:00:00+00:00","caller":{"agent":"alice","tenant":"default","workspace":"default"},"node":{"id":"person:river-keeper","entityType":"Person","category":"Social"},"contribution":{"id":"c-keeper","contributor":"alice","knowledge":"person:river-keeper","sourceMessage":"Alice saw who reads the gauge.","consent":true,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:00:00+00:00"}}""";

    private static string ContributionLine(string agent, string contribution) =>
        $$"""{"kind":"contribution","at":"2026-01-05T09:01:00+00:00","caller":{"agent":"{{agent}}","tenant":"default","workspace":"default"},"contribution":{{contribution}}}""";

    private const string Gauge =
        """{"id":"c-gauge","contributor":"carol","knowledge":"person:river-keeper","sourceMessage":"Carol told us who keeps the gauge.","consent":true,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:01:00+00:00"}""";

    [Theory]
    [InlineData("without consent", """{"id":"c-gauge","contributor":"carol","knowledge":"person:river-keeper","sourceMessage":"Carol told us.","consent":false,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:01:00+00:00"}""")]
    [InlineData("without a permitted use", """{"id":"c-gauge","contributor":"carol","knowledge":"person:river-keeper","sourceMessage":"Carol told us.","consent":true,"permittedUses":[],"approval":"Pending","at":"2026-01-05T09:01:00+00:00"}""")]
    [InlineData("already approved", """{"id":"c-gauge","contributor":"carol","knowledge":"person:river-keeper","sourceMessage":"Carol told us.","consent":true,"permittedUses":["answer-questions"],"approval":"Approved","reviewedBy":"alice","at":"2026-01-05T09:01:00+00:00"}""")]
    [InlineData("to knowledge that is not there", """{"id":"c-gauge","contributor":"carol","knowledge":"person:nobody","sourceMessage":"Carol told us.","consent":true,"permittedUses":["answer-questions"],"approval":"Pending","at":"2026-01-05T09:01:00+00:00"}""")]
    public void ReplayRefusesAContributionTheStoreWouldHaveRefused(string why, string contribution)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllLines(Journal, [RiverKeeper, ContributionLine("carol", contribution)]);

        var error = Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal));
        Assert.Contains($"{Journal}:2", error.Message);
        Assert.False(string.IsNullOrEmpty(why));
    }

    [Fact]
    public void ReplayRefusesAContributionByACallerWhoMayNotReviseTheKnowledge()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllLines(Journal,
        [
            RiverKeeper,
            """{"kind":"contribution","at":"2026-01-05T09:01:00+00:00","caller":{"agent":"mallory","tenant":"other-tenant","workspace":"default"},"contribution":""" + Gauge.Replace("carol", "mallory") + "}",
        ]);

        Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal));
    }

    [Fact]
    public void ReplayRefusesAReviewByTheContributorOrOneThatChangesTheTerms()
    {
        Directory.CreateDirectory(_dir);
        var selfReview = Gauge.Replace("\"Pending\"", "\"Approved\",\"reviewedBy\":\"carol\"");
        File.WriteAllLines(Journal, [RiverKeeper, ContributionLine("carol", Gauge), ContributionLine("carol", selfReview)]);
        Assert.Contains($"{Journal}:3", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);

        var rewritten = Gauge.Replace("\"Pending\"", "\"Approved\",\"reviewedBy\":\"bob\"").Replace("answer-questions", "sell-to-anyone");
        File.WriteAllLines(Journal, [RiverKeeper, ContributionLine("carol", Gauge), ContributionLine("bob", rewritten)]);
        Assert.Contains($"{Journal}:3", Assert.Throws<InvalidDataException>(() => new DurableGraphStore(Journal)).Message);

        var review = Gauge.Replace("\"Pending\"", "\"Approved\",\"reviewedBy\":\"bob\"");
        File.WriteAllLines(Journal, [RiverKeeper, ContributionLine("carol", Gauge), ContributionLine("bob", review)]);
        using var store = new DurableGraphStore(Journal);
        Assert.Equal(ContributionApproval.Approved, store.Open(Graphs.Alice).Contribution("c-gauge")!.Approval);
    }
}
