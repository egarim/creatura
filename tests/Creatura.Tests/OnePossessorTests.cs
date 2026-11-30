using Creatura;
using Creatura.Worlds;

namespace Creatura.Tests;

/// <summary>
/// V1 (docs/reading-one-spirit-one-vessel.md): one possessor of the world per tick. The loop asks the seat once,
/// admits at most one action, acts and judges it; whatever proposed that action — the design's frame, an extension's
/// no-route suggestion, the seat — only one reaches the world in a tick. The falsifier is two applied actions in one
/// tick. The trace writes a row for the design and a row for the layer when both have something to say about the same
/// action; the tick that reaches the contract also writes an <c>acted</c> row named "contract met". So the invariant is
/// counted over the distinct tool ids in the tick, not over the rows. This is regression
/// insurance over an invariant the loop already has, not a discovery: it is what keeps a future join, extension or host
/// from quietly sharing the body.
/// </summary>
public class OnePossessorTests
{
    public static IEnumerable<object[]> Designs => AgentCatalog.Designs.Select(d => new object[] { d });

    [Theory]
    [MemberData(nameof(Designs))]
    public async Task ADesignPutsAtMostOneActionIntoTheWorldPerTick(string design)
    {
        var world = RestoreServiceDomain.NewWorld();
        var run = await AgentCatalog.Make(design).RunAsync(world, maxTicks: 20);

        foreach (var tick in run.Trace.GroupBy(e => e.Tick))
        {
            var acted = tick.Where(e => e.Kind == TraceKind.Acted && world.Tool(e.Action) is not null).Select(e => e.Action).ToList();
            Assert.True(acted.Distinct().Count() <= 1,
                $"{design} put {acted.Distinct().Count()} actions into the world in tick {tick.Key}: {string.Join(", ", acted)}");
        }

        // A run that acted at all, so the assertion above cannot pass on an empty trace.
        Assert.Contains(run.Trace, e => e.Kind == TraceKind.Acted);
    }

    /// <summary>A seat that never finds a route, so the layer asks the extensions' no-route hook on every tick.</summary>
    private sealed class SilentSeat : IPolicy
    {
        public string Name => "silent seat";

        public Task<PolicySuggestion> NextAsync(PolicyContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PolicySuggestion(null, "nothing to do"));
    }

    /// <summary>An extension that always proposes the first visible tool when the seat sees no route.</summary>
    private sealed class AlwaysProposes : IAgentExtension
    {
        public string Name => "always proposes something";

        public PolicySuggestion? NoRoute(TickContext context) =>
            context.Visible.Count == 0 ? null : new PolicySuggestion(context.Visible[0].Id, "exploring anyway");
    }

    /// <summary>
    /// The seat names nothing and an extension proposes: the extension's suggestion becomes the tick's action or it
    /// does not, and either way only one action reaches the world. Two proposals, one possession.
    /// </summary>
    [Fact]
    public async Task ASeatAndAnExtensionThatBothProposeStillActOncePerTick()
    {
        var world = RestoreServiceDomain.NewWorld();
        var run = await AgentCatalog.Make("bach", new SilentSeat(), options: AgentOptions.With(new AlwaysProposes()))
            .RunAsync(world, maxTicks: 12);

        foreach (var tick in run.Trace.GroupBy(e => e.Tick))
        {
            var acted = tick.Where(e => e.Kind == TraceKind.Acted && world.Tool(e.Action) is not null).Select(e => e.Action).ToList();
            Assert.True(acted.Distinct().Count() <= 1,
                $"the seat and the extension put {acted.Distinct().Count()} actions into the world in tick {tick.Key}: {string.Join(", ", acted)}");
        }

        Assert.Contains(run.Trace, e => e.Kind == TraceKind.Acted);
    }
}
