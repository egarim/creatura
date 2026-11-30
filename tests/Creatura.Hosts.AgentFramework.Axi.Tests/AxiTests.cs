using System.Text.Json;
using Creatura.Hosts.AgentFramework;
using Creatura.Hosts.AgentFramework.Axi;

namespace Creatura.Hosts.AgentFramework.Axi.Tests;

/// <summary>
/// The AXI flow on the Agent Framework host: the four types, and a capability or task proposed through the host emits
/// its event and, for a task, records its outcome.
/// </summary>
public class AxiTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void ACapabilityCandidateKeepsItsNameAndDescription()
    {
        var candidate = new AxiCapabilityCandidate("summarize", "Summarize text");

        Assert.Equal("summarize", candidate.Name);
        Assert.Equal("Summarize text", candidate.Description);
    }

    [Fact]
    public void ATaskProposalSerializesItsIdCapabilityAndPayload()
    {
        var proposal = new AxiTaskProposal("p1", "summarize", Json("{\"text\":\"hello\"}"));

        var json = JsonSerializer.Serialize(proposal);

        Assert.Contains("\"id\":\"p1\"", json);
        Assert.Contains("\"capability\":\"summarize\"", json);
        Assert.Contains("\"text\":\"hello\"", json);
    }

    [Fact]
    public void ATaskProposalRoundTripsThroughJson()
    {
        var proposal = new AxiTaskProposal("p1", "summarize", Json("{\"text\":\"hello\"}"));

        var back = JsonSerializer.Deserialize<AxiTaskProposal>(JsonSerializer.Serialize(proposal))!;

        Assert.Equal("p1", back.Id);
        Assert.Equal("summarize", back.Capability);
        Assert.Equal("hello", back.Payload.GetProperty("text").GetString());
    }

    [Fact]
    public void AnEventAndAnOutcomeKeepTheirFields()
    {
        var outcome = new AxiOutcome("p1", "summarize", true, "done");
        var e = new AxiAgentEvent(AxiAgentEventType.OutcomeRecorded, outcome);

        Assert.Equal(AxiAgentEventType.OutcomeRecorded, e.EventType);
        Assert.Same(outcome, e.Data);
        Assert.Equal("p1", outcome.ProposalId);
        Assert.Equal("summarize", outcome.Capability);
        Assert.True(outcome.Success);
        Assert.Equal("done", outcome.Notes);

        var json = JsonSerializer.Serialize(e);
        Assert.Contains("\"eventType\":\"OutcomeRecorded\"", json);
        Assert.Contains("\"success\":true", json);
        Assert.Contains("\"notes\":\"done\"", json);
    }

    [Fact]
    public void ProposingACapabilityEmitsCapabilityProposedWithTheCandidate()
    {
        var agent = ControlledAgent.Offline();
        var raised = new List<AxiAgentEvent>();
        agent.Axi.EventRaised += raised.Add;
        var candidate = new AxiCapabilityCandidate("summarize", "Summarize text");

        var returned = agent.ProposeCapability(candidate);

        var e = Assert.Single(raised);
        Assert.Equal(AxiAgentEventType.CapabilityProposed, e.EventType);
        Assert.Equal(candidate, e.Data);
        Assert.Same(e, returned);
        Assert.Equal([candidate], agent.Axi.Capabilities);
        Assert.Equal([e], agent.Axi.Events);
    }

    [Fact]
    public void ProposingATaskWithAHandlerEmitsTaskProposedAndRecordsASuccessWithTheHandlersOutput()
    {
        var agent = ControlledAgent.Offline();
        var raised = new List<AxiAgentEvent>();
        agent.Axi.EventRaised += raised.Add;
        agent.Axi.RegisterHandler("summarize", p => "summary of " + p.Payload.GetProperty("text").GetString());
        var proposal = new AxiTaskProposal("p1", "summarize", Json("{\"text\":\"hello\"}"));

        var outcome = agent.ProposeTask(proposal);

        Assert.Equal(AxiAgentEventType.TaskProposed, raised[0].EventType);
        Assert.Equal(proposal, raised[0].Data);
        Assert.True(outcome.Success);
        Assert.Contains("summary of hello", outcome.Notes);
        Assert.Equal("p1", outcome.ProposalId);
        Assert.Equal([outcome], agent.Axi.Outcomes);
        Assert.Equal(AxiAgentEventType.OutcomeRecorded, raised[1].EventType);
        Assert.Equal(outcome, raised[1].Data);
        Assert.Equal(2, raised.Count);
    }

    [Fact]
    public void ProposingATaskWithNoHandlerEmitsTaskProposedAndRecordsAFailure()
    {
        var host = new AxiAgentHost();

        var outcome = host.ProposeTask(new AxiTaskProposal("p2", "translate", Json("{}")));

        Assert.Equal(AxiAgentEventType.TaskProposed, host.Events[0].EventType);
        Assert.False(outcome.Success);
        Assert.Contains("no handler", outcome.Notes);
        Assert.Equal([outcome], host.Outcomes);
    }

    [Fact]
    public void AHandlerThatThrowsRecordsAFailureInsteadOfEscaping()
    {
        var host = new AxiAgentHost();
        host.RegisterHandler("summarize", _ => throw new InvalidOperationException("empty text"));

        var outcome = host.ProposeTask(new AxiTaskProposal("p3", "summarize", Json("{}")));

        Assert.False(outcome.Success);
        Assert.Contains("empty text", outcome.Notes);
        Assert.Equal([outcome], host.Outcomes);
    }

    [Fact]
    public void AnAgentPointedAtAnotherTaskSharesTheAxiFlow()
    {
        var agent = ControlledAgent.Offline();
        var copy = agent.WithTask(RestoreServiceDomain.Task);

        copy.ProposeCapability(new AxiCapabilityCandidate("summarize", "Summarize text"));

        Assert.Same(agent.Axi, copy.Axi);
        Assert.Single(agent.Axi.Events);
    }
}
