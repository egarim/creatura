using System.Text.Json.Nodes;
using Creatura.AxiSlice;

namespace Creatura.Axi.Tests;

/// <summary>AXI slice 1's JSON shapes round-trip without losing a required field.</summary>
public sealed class ShapeTests
{
    [Fact]
    public void ACapabilityCandidateRoundTripsWithItsRequiredFields()
    {
        var candidate = new CapabilityCandidate("c-arithmetic", "arithmetic", AxiJson.SchemaVersion) { Operations = ["add"] };

        var json = AxiJson.Line(candidate);
        var o = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("c-arithmetic", (string?)o["candidateId"]);
        Assert.Equal("arithmetic", (string?)o["capability"]);
        Assert.Equal("axi-slice1/v1", (string?)o["schemaVersion"]);

        var back = AxiJson.Read<CapabilityCandidate>(json)!;
        Assert.Equal(candidate.CandidateId, back.CandidateId);
        Assert.Equal(candidate.Capability, back.Capability);
        Assert.Equal(candidate.SchemaVersion, back.SchemaVersion);
        Assert.Equal(candidate.Type, back.Type);
        Assert.Equal(candidate.Operations, back.Operations);
        Assert.Equal(json, AxiJson.Line(back));
    }

    [Fact]
    public void AnOutcomeRoundTripsWithItsRequiredFields()
    {
        var outcome = new Outcome("o-p-001", "p-001", "accepted", 5m) { Capability = "arithmetic", CandidateId = "c-arithmetic", GoalReached = true };

        var json = AxiJson.Line(outcome);
        var o = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("o-p-001", (string?)o["outcomeId"]);
        Assert.Equal("p-001", (string?)o["proposalId"]);
        Assert.Equal(5m, (decimal?)o["result"]);

        var back = AxiJson.Read<Outcome>(json)!;
        Assert.Equal(outcome.OutcomeId, back.OutcomeId);
        Assert.Equal(outcome.ProposalId, back.ProposalId);
        Assert.Equal(outcome.Result, back.Result);
        Assert.Equal(outcome, back);
        Assert.Equal(json, AxiJson.Line(back));
    }

    [Fact]
    public void ATaskProposalFromTheSpecReadsAsOne()
    {
        var (proposal, errors) = TaskProposalValidator.Validate("""{"type":"task-proposal","proposalId":"p-001","capability":"arithmetic","task":{"operation":"add","a":2,"b":3}}""");

        Assert.Empty(errors);
        Assert.Equal(new TaskProposal("task-proposal", "p-001", "arithmetic", new ArithmeticTask("add", 2, 3)), proposal);
    }

    [Theory]
    [InlineData("""{"type":"task-proposal","capability":"arithmetic","task":{"operation":"add","a":2,"b":3}}""", "missing required field: proposalId")]
    [InlineData("""{"type":"task-proposal","proposalId":"p-001","task":{"operation":"add","a":2,"b":3}}""", "missing required field: capability")]
    [InlineData("""{"type":"task-proposal","proposalId":"p-001","capability":"arithmetic"}""", "missing required field: task")]
    [InlineData("""{"type":"task-proposal","proposalId":"p-001","capability":"arithmetic","task":{"operation":"add","a":2}}""", "missing required field: task.b")]
    [InlineData("""{"type":"task-proposal","proposalId":"p-001","capability":"arithmetic","task":{"operation":"divide","a":2,"b":3}}""", "task.operation")]
    [InlineData("""{"type":"other","proposalId":"p-001","capability":"arithmetic","task":{"operation":"add","a":2,"b":3}}""", "field 'type'")]
    [InlineData("""{"type":"task-proposal","proposalId":7,"capability":"arithmetic","task":{"operation":"add","a":2,"b":3}}""", "field 'proposalId' must be a string")]
    [InlineData("not json", "not JSON")]
    public void AnInvalidProposalNamesWhatIsWrong(string json, string expected)
    {
        var (proposal, errors) = TaskProposalValidator.Validate(json);

        Assert.Null(proposal);
        Assert.Contains(errors, e => e.Contains(expected, StringComparison.Ordinal));
    }
}
