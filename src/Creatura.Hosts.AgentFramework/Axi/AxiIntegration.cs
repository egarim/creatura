using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Creatura.Hosts.AgentFramework.Axi;

/// <summary>A function an Agent Framework agent exposes, offered to AXI as a capability it can take on.</summary>
public sealed record AxiCapabilityCandidate(string Name, string Description);

/// <summary>A task proposed to an agent: its id, its name and its payload (JSON text, passed through as given).</summary>
public sealed record AxiTaskProposal(string Id, string Name, string Payload);

/// <summary>What the proposal handler hands back: the task, the agent that took it, the agent's run id and how it ended.</summary>
public sealed record AxiTaskReceipt(string TaskId, string AgentId, string RunId, AxiOutcome Outcome);

/// <summary>The kinds of event an agent run goes through, in the order they happen.</summary>
public enum AxiEventType
{
    RunStarted,
    TurnStarted,
    TurnCompleted,
    RunCompleted,
}

/// <summary>Something that happened while an agent ran a task.</summary>
public sealed record AxiEvent(AxiEventType Type, string TaskId, string AgentId);

/// <summary>How an agent run ended.</summary>
public enum AxiRunStatus
{
    Succeeded,
    Failed,
}

/// <summary>What an agent reports when its run ends: its run id, its status, and its output or its error message.</summary>
public sealed record AxiRunResult(string RunId, AxiRunStatus Status, string? Output = null, string? Error = null);

/// <summary>The AXI outcome of a run. <see cref="Error"/> is the agent's error message exactly as it gave it.</summary>
public sealed record AxiOutcome(AxiRunStatus Status, string? Output, string? Error);

/// <summary>Where an agent reports its turns while it runs.</summary>
public interface IAxiTurnSink
{
    void TurnStarted();

    void TurnCompleted();
}

/// <summary>
/// An Agent Framework agent as AXI sees it: its id, the functions (<see cref="AIFunction"/> tools) it exposes, and a
/// way to run a task that reports its turns and ends with a result.
/// </summary>
public interface IAxiAgent
{
    string AgentId { get; }

    IReadOnlyList<AIFunction> Functions { get; }

    Task<AxiRunResult> RunAsync(AxiTaskProposal task, IAxiTurnSink turns, CancellationToken cancellationToken);
}

/// <summary>Turns an agent's exposed functions into AXI capability candidates.</summary>
public interface IAxiCapabilityMapper
{
    IReadOnlyList<AxiCapabilityCandidate> Map(IAxiAgent agent);
}

/// <summary>Hands a task proposal to an agent, records the task, and returns a receipt with the agent's run id.</summary>
public interface IAxiTaskProposalHandler
{
    /// <summary>Every task handed over so far, in order.</summary>
    IReadOnlyList<AxiTaskProposal> Tasks { get; }

    Task<AxiTaskReceipt> HandleAsync(IAxiAgent agent, AxiTaskProposal proposal, CancellationToken cancellationToken = default);
}

/// <summary>The AXI event stream: publish events, subscribe to receive them in the order they are published.</summary>
public interface IAxiEventPublisher
{
    void Publish(AxiEvent axiEvent);

    /// <summary>Receives every event published from now on until the returned handle is disposed.</summary>
    IDisposable Subscribe(Action<AxiEvent> handler);
}

/// <summary>Turns how an agent run ended into an AXI outcome.</summary>
public interface IAxiOutcomeMapper
{
    AxiOutcome Map(AxiRunResult result);
}

/// <summary>One candidate per exposed function, named and described as the function is.</summary>
public sealed class AxiCapabilityMapper : IAxiCapabilityMapper
{
    public IReadOnlyList<AxiCapabilityCandidate> Map(IAxiAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return [.. agent.Functions.Select(f => new AxiCapabilityCandidate(f.Name, f.Description))];
    }
}

/// <summary>Copies the status, output and error as they are; the error is never wrapped or reworded.</summary>
public sealed class AxiOutcomeMapper : IAxiOutcomeMapper
{
    public AxiOutcome Map(AxiRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Status == AxiRunStatus.Succeeded
            ? new AxiOutcome(AxiRunStatus.Succeeded, result.Output, null)
            : new AxiOutcome(AxiRunStatus.Failed, null, result.Error);
    }
}

/// <summary>An in-memory event stream: each event goes to every current subscriber, synchronously and in order.</summary>
public sealed class AxiEventPublisher : IAxiEventPublisher
{
    private readonly object _gate = new();
    private readonly List<Action<AxiEvent>> _handlers = [];

    public void Publish(AxiEvent axiEvent)
    {
        ArgumentNullException.ThrowIfNull(axiEvent);
        Action<AxiEvent>[] handlers;
        lock (_gate) handlers = [.. _handlers];
        foreach (var handler in handlers) handler(axiEvent);
    }

    public IDisposable Subscribe(Action<AxiEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate) _handlers.Add(handler);
        return new Subscription(this, handler);
    }

    private sealed class Subscription(AxiEventPublisher owner, Action<AxiEvent> handler) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate) owner._handlers.Remove(handler);
        }
    }
}

/// <summary>
/// Records the task, publishes <see cref="AxiEventType.RunStarted"/>, runs the agent (its turns are published as
/// <see cref="AxiEventType.TurnStarted"/> and <see cref="AxiEventType.TurnCompleted"/>), publishes
/// <see cref="AxiEventType.RunCompleted"/>, and returns a receipt with the agent's run id and the mapped outcome.
/// </summary>
public sealed class AxiTaskProposalHandler(IAxiEventPublisher events, IAxiOutcomeMapper outcomes) : IAxiTaskProposalHandler
{
    private readonly object _gate = new();
    private readonly List<AxiTaskProposal> _tasks = [];

    public IReadOnlyList<AxiTaskProposal> Tasks { get { lock (_gate) return [.. _tasks]; } }

    public async Task<AxiTaskReceipt> HandleAsync(IAxiAgent agent, AxiTaskProposal proposal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(proposal);

        lock (_gate) _tasks.Add(proposal);
        events.Publish(new AxiEvent(AxiEventType.RunStarted, proposal.Id, agent.AgentId));
        var result = await agent.RunAsync(proposal, new TurnSink(events, proposal.Id, agent.AgentId), cancellationToken);
        events.Publish(new AxiEvent(AxiEventType.RunCompleted, proposal.Id, agent.AgentId));
        return new AxiTaskReceipt(proposal.Id, agent.AgentId, result.RunId, outcomes.Map(result));
    }

    private sealed class TurnSink(IAxiEventPublisher events, string taskId, string agentId) : IAxiTurnSink
    {
        public void TurnStarted() => events.Publish(new AxiEvent(AxiEventType.TurnStarted, taskId, agentId));

        public void TurnCompleted() => events.Publish(new AxiEvent(AxiEventType.TurnCompleted, taskId, agentId));
    }
}

public static class AxiServiceCollectionExtensions
{
    /// <summary>Registers the AXI capability mapper, task proposal handler, event publisher and outcome mapper as singletons.</summary>
    public static IServiceCollection AddAxiAgentFrameworkIntegration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IAxiCapabilityMapper, AxiCapabilityMapper>();
        services.AddSingleton<IAxiOutcomeMapper, AxiOutcomeMapper>();
        services.AddSingleton<IAxiEventPublisher, AxiEventPublisher>();
        services.AddSingleton<IAxiTaskProposalHandler, AxiTaskProposalHandler>();
        return services;
    }
}
