using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Creatura.Hosts.AgentFramework.Axi.Tests;

/// <summary>
/// T-CRE-13: the AXI integration on the Agent Framework host maps exposed functions to capability candidates, hands a
/// proposal to an agent and returns its run id, streams the run's events in order, maps how it ended to an outcome,
/// and registers all four services in one call. Offline; the agent is a fake and no model is called.
/// </summary>
public class AxiIntegrationTests
{
    private sealed class FakeAgent(AxiRunResult result, int turns = 1) : IAxiAgent
    {
        public string AgentId => "fake-agent";

        public IReadOnlyList<AIFunction> Functions { get; } =
        [
            AIFunctionFactory.Create((int a, int b) => a + b, "Add", "Adds two integers"),
            AIFunctionFactory.Create((string input) => input, "Echo", "Returns input"),
        ];

        public List<AxiTaskProposal> Received { get; } = [];

        public Task<AxiRunResult> RunAsync(AxiTaskProposal task, IAxiTurnSink sink, CancellationToken cancellationToken)
        {
            Received.Add(task);
            for (var i = 0; i < turns; i++)
            {
                sink.TurnStarted();
                sink.TurnCompleted();
            }
            return Task.FromResult(result);
        }
    }

    private static readonly AxiTaskProposal Proposal = new("p1", "Sample", """{"x":1}""");

    private static AxiTaskProposalHandler Handler(IAxiEventPublisher? events = null) =>
        new(events ?? new AxiEventPublisher(), new AxiOutcomeMapper());

    [Fact]
    public void Mapper_turns_each_exposed_function_into_one_candidate_with_its_name_and_description()
    {
        var candidates = new AxiCapabilityMapper().Map(new FakeAgent(new AxiRunResult("run-1", AxiRunStatus.Succeeded)));

        Assert.Equal(2, candidates.Count);
        Assert.Equal(new AxiCapabilityCandidate("Add", "Adds two integers"), candidates[0]);
        Assert.Equal(new AxiCapabilityCandidate("Echo", "Returns input"), candidates[1]);
    }

    [Fact]
    public async Task Handler_records_one_task_with_the_proposal_id_and_returns_the_agents_run_id()
    {
        var agent = new FakeAgent(new AxiRunResult("run-42", AxiRunStatus.Succeeded, Output: "ok"));
        var handler = Handler();

        var receipt = await handler.HandleAsync(agent, Proposal);

        var task = Assert.Single(handler.Tasks);
        Assert.Equal("p1", task.Id);
        Assert.Equal("Sample", task.Name);
        Assert.Equal("""{"x":1}""", task.Payload);
        Assert.Same(Proposal, Assert.Single(agent.Received));
        Assert.Equal("run-42", receipt.RunId);
        Assert.Equal("p1", receipt.TaskId);
        Assert.Equal("fake-agent", receipt.AgentId);
    }

    [Fact]
    public async Task Subscriber_sees_run_and_turn_events_in_order_with_the_same_task_and_agent()
    {
        var events = new AxiEventPublisher();
        var seen = new List<AxiEvent>();
        using (events.Subscribe(seen.Add))
        {
            await Handler(events).HandleAsync(new FakeAgent(new AxiRunResult("run-1", AxiRunStatus.Succeeded)), Proposal);
        }

        Assert.Equal(
            [AxiEventType.RunStarted, AxiEventType.TurnStarted, AxiEventType.TurnCompleted, AxiEventType.RunCompleted],
            seen.Select(e => e.Type));
        Assert.All(seen, e =>
        {
            Assert.Equal("p1", e.TaskId);
            Assert.Equal("fake-agent", e.AgentId);
        });
    }

    [Fact]
    public async Task Disposed_subscription_receives_no_more_events()
    {
        var events = new AxiEventPublisher();
        var seen = new List<AxiEvent>();
        events.Subscribe(seen.Add).Dispose();

        await Handler(events).HandleAsync(new FakeAgent(new AxiRunResult("run-1", AxiRunStatus.Succeeded)), Proposal);

        Assert.Empty(seen);
    }

    [Fact]
    public void Failed_run_maps_to_failed_outcome_with_the_exact_error()
    {
        var outcome = new AxiOutcomeMapper().Map(new AxiRunResult("run-1", AxiRunStatus.Failed, Error: "boom"));

        Assert.Equal(AxiRunStatus.Failed, outcome.Status);
        Assert.Equal("boom", outcome.Error);
        Assert.Null(outcome.Output);
    }

    [Fact]
    public void Succeeded_run_maps_to_succeeded_outcome_with_the_output()
    {
        var outcome = new AxiOutcomeMapper().Map(new AxiRunResult("run-1", AxiRunStatus.Succeeded, Output: "hello"));

        Assert.Equal(AxiRunStatus.Succeeded, outcome.Status);
        Assert.Equal("hello", outcome.Output);
        Assert.Null(outcome.Error);
    }

    [Fact]
    public async Task Completing_a_fake_agent_run_puts_the_mapped_outcome_on_the_receipt()
    {
        var failed = await Handler().HandleAsync(new FakeAgent(new AxiRunResult("run-1", AxiRunStatus.Failed, Error: "boom")), Proposal);
        var succeeded = await Handler().HandleAsync(new FakeAgent(new AxiRunResult("run-2", AxiRunStatus.Succeeded, Output: "hello")), Proposal);

        Assert.Equal(new AxiOutcome(AxiRunStatus.Failed, null, "boom"), failed.Outcome);
        Assert.Equal(new AxiOutcome(AxiRunStatus.Succeeded, "hello", null), succeeded.Outcome);
    }

    [Fact]
    public void AddAxiAgentFrameworkIntegration_returns_the_same_collection_and_resolves_all_four_services()
    {
        var services = new ServiceCollection();

        var returned = services.AddAxiAgentFrameworkIntegration();

        Assert.Same(services, returned);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<AxiCapabilityMapper>(provider.GetRequiredService<IAxiCapabilityMapper>());
        Assert.IsType<AxiTaskProposalHandler>(provider.GetRequiredService<IAxiTaskProposalHandler>());
        Assert.IsType<AxiEventPublisher>(provider.GetRequiredService<IAxiEventPublisher>());
        Assert.IsType<AxiOutcomeMapper>(provider.GetRequiredService<IAxiOutcomeMapper>());
    }
}
