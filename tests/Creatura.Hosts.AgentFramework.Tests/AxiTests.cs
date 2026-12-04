using System.Text.Json;

namespace Creatura.Hosts.AgentFramework.Axi.Tests;

/// <summary>
/// T-CRE-13: the AXI models on the Agent Framework host round-trip through System.Text.Json, the recorder keeps them
/// in order and by proposal, and the middleware records a run's start and how it ended. Offline; no model is called.
/// </summary>
public class AxiTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CapabilityCandidate Candidate() => new()
    {
        Id = "cap-1", Name = "summarize", Description = "Summarizes text", InputSchema = "object", OutputSchema = "string",
    };

    private static TaskProposal Proposal() => new()
    {
        ProposalId = "p-1", AgentId = "agent-1", CapabilityId = "cap-1", Reason = "needs summary", CreatedAtUtc = T0,
    };

    private static AgentEvent Event() => new()
    {
        EventId = "e-1", ProposalId = "p-1", EventType = "thinking-started", PayloadJson = "payload", Sequence = 1,
        TimestampUtc = T0.AddSeconds(1),
    };

    private static Outcome DoneOutcome() => new()
    {
        ProposalId = "p-1", Status = "completed", Summary = "done", ResultJson = "result", StartedAtUtc = T0,
        FinishedAtUtc = T0.AddSeconds(2),
    };

    private static T RoundTrip<T>(T value, out JsonElement json)
    {
        var text = JsonSerializer.Serialize(value);
        json = JsonDocument.Parse(text).RootElement;
        return JsonSerializer.Deserialize<T>(text)!;
    }

    [Fact]
    public void CapabilityCandidate_round_trips()
    {
        var back = RoundTrip(Candidate(), out _);

        Assert.Equal("cap-1", back.Id);
        Assert.Equal("summarize", back.Name);
        Assert.Equal("Summarizes text", back.Description);
        Assert.Equal("object", back.InputSchema);
        Assert.Equal("string", back.OutputSchema);
        Assert.Equal(Candidate(), back);
    }

    [Fact]
    public void TaskProposal_round_trips_and_names_proposalId_in_camel_case()
    {
        var back = RoundTrip(Proposal(), out var json);

        Assert.Equal("p-1", back.ProposalId);
        Assert.Equal("agent-1", back.AgentId);
        Assert.Equal("cap-1", back.CapabilityId);
        Assert.Equal("needs summary", back.Reason);
        Assert.Equal(DateTimeOffset.Parse("2026-01-01T00:00:00Z"), back.CreatedAtUtc);
        Assert.Equal(Proposal(), back);
        Assert.Equal("p-1", json.GetProperty("proposalId").GetString());
    }

    [Fact]
    public void AgentEvent_round_trips_and_names_eventType_in_camel_case()
    {
        var back = RoundTrip(Event(), out var json);

        Assert.Equal("e-1", back.EventId);
        Assert.Equal("p-1", back.ProposalId);
        Assert.Equal("thinking-started", back.EventType);
        Assert.Equal("payload", back.PayloadJson);
        Assert.Equal(1, back.Sequence);
        Assert.Equal(DateTimeOffset.Parse("2026-01-01T00:00:01Z"), back.TimestampUtc);
        Assert.Equal(Event(), back);
        Assert.Equal("thinking-started", json.GetProperty("eventType").GetString());
    }

    [Fact]
    public void Outcome_completed_is_a_success_and_round_trips()
    {
        var outcome = DoneOutcome();
        Assert.True(outcome.IsSuccess);

        var back = RoundTrip(outcome, out _);

        Assert.Equal("p-1", back.ProposalId);
        Assert.Equal("completed", back.Status);
        Assert.Equal("done", back.Summary);
        Assert.Equal("result", back.ResultJson);
        Assert.Equal(DateTimeOffset.Parse("2026-01-01T00:00:00Z"), back.StartedAtUtc);
        Assert.Equal(DateTimeOffset.Parse("2026-01-01T00:00:02Z"), back.FinishedAtUtc);
        Assert.True(back.IsSuccess);
        Assert.Equal(outcome, back);
    }

    [Fact]
    public void Outcome_failed_is_not_a_success()
    {
        Assert.False((DoneOutcome() with { Status = "failed" }).IsSuccess);
    }

    [Fact]
    public void Recorder_keeps_entries_in_order_and_groups_them_by_proposal()
    {
        var recorder = new AxiRecorder();
        recorder.Add(Candidate());
        recorder.Add(Proposal());
        recorder.Add(Event());
        recorder.Add(DoneOutcome());

        Assert.Equal(
            [typeof(CapabilityCandidate), typeof(TaskProposal), typeof(AgentEvent), typeof(Outcome)],
            recorder.Entries.Select(e => e.GetType()).ToArray());

        var record = recorder.GetProposal("p-1");
        Assert.NotNull(record);
        Assert.Equal(Proposal(), record.Proposal);
        Assert.Equal(Event(), Assert.Single(record.Events));
        Assert.Equal(DoneOutcome(), Assert.Single(record.Outcomes));
    }

    [Fact]
    public void Recorder_returns_null_for_an_unknown_proposal()
    {
        var recorder = new AxiRecorder();
        recorder.Add(Proposal());

        Assert.Null(recorder.GetProposal("p-2"));
    }

    [Fact]
    public async Task Middleware_records_started_before_the_run_and_completed_after_it()
    {
        var recorder = new AxiRecorder();
        var clock = new StepClock(T0);
        var middleware = new AxiAgentMiddleware(recorder, "p-1", clock);
        int entriesSeenByRun = -1;

        await middleware.RunAsync(_ =>
        {
            entriesSeenByRun = recorder.Entries.Count;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.Equal(1, entriesSeenByRun);
        Assert.Collection(recorder.Entries,
            e =>
            {
                var started = Assert.IsType<AgentEvent>(e);
                Assert.Equal("started", started.EventType);
                Assert.Equal("p-1", started.ProposalId);
                Assert.Equal(1, started.Sequence);
            },
            e =>
            {
                var outcome = Assert.IsType<Outcome>(e);
                Assert.Equal("completed", outcome.Status);
                Assert.Equal("p-1", outcome.ProposalId);
                Assert.True(outcome.IsSuccess);
                Assert.True(outcome.FinishedAtUtc > outcome.StartedAtUtc);
            });
    }

    [Fact]
    public async Task Middleware_records_failed_and_rethrows_when_the_run_throws()
    {
        var recorder = new AxiRecorder();
        var middleware = new AxiAgentMiddleware(recorder, "p-1", new StepClock(T0));
        var thrown = new InvalidOperationException("model unavailable");

        var caught = await Assert.ThrowsAsync<InvalidOperationException>(
            () => middleware.RunAsync(_ => throw thrown, CancellationToken.None));

        Assert.Same(thrown, caught);
        Assert.Collection(recorder.Entries,
            e => Assert.Equal("started", Assert.IsType<AgentEvent>(e).EventType),
            e =>
            {
                var outcome = Assert.IsType<Outcome>(e);
                Assert.Equal("failed", outcome.Status);
                Assert.Equal("model unavailable", outcome.Summary);
                Assert.False(outcome.IsSuccess);
            });
    }

    [Fact]
    public async Task Middleware_passes_the_cancellation_token_to_the_run()
    {
        var middleware = new AxiAgentMiddleware(new AxiRecorder(), "p-1");
        using var cts = new CancellationTokenSource();
        CancellationToken seen = default;

        await middleware.RunAsync(ct => { seen = ct; return Task.CompletedTask; }, cts.Token);

        Assert.Equal(cts.Token, seen);
    }

    /// <summary>A clock that moves one second each time it is read, so start and finish differ without waiting.</summary>
    private sealed class StepClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow()
        {
            var now = _now;
            _now = _now.AddSeconds(1);
            return now;
        }
    }
}
