using System.Text.Json.Nodes;
using Creatura.Worlds.Web;

namespace Creatura.Worlds.Web.Tests;

/// <summary>A lost write against a wrong one: the cause of a cell that is not done. No browser.</summary>
public class WriteOutcomeTests
{
    private static readonly JsonNode Milk = JsonValue.Create("Buy milk")!;

    [Fact]
    public void LostWrite_ClassifiesDroppedWrite()
    {
        // Acknowledged, never stored: the browser is told saved and the app never sees it.
        var result = new WriteAttempt(Milk, Acknowledged: true, Stored: null).Classify();

        Assert.Equal(WriteOutcome.LostWrite, result.Outcome);
        Assert.Contains("never reached the app", result.Detail);
        Assert.DoesNotContain("wrong value", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WrongWrite_ClassifiesIncorrectValue()
    {
        // Acknowledged and stored, with a letter gone.
        var result = new WriteAttempt(Milk, Acknowledged: true, Stored: JsonValue.Create("Bu milk")).Classify();

        Assert.Equal(WriteOutcome.WrongWrite, result.Outcome);
        Assert.Equal("""wrong value: the app acknowledged "Buy milk" and stored "Bu milk" """.TrimEnd(), result.Detail);
    }

    [Fact]
    public void AWriteWhoseAcknowledgementNeverArrivesIsLostNotWrong()
    {
        var result = new WriteAttempt(Milk, Acknowledged: false, Stored: null).Classify();

        Assert.Equal(WriteOutcome.LostWrite, result.Outcome);
        Assert.Contains("no acknowledgement came", result.Detail);
    }

    [Fact]
    public void AnUnacknowledgedWriteWithSomethingElseStoredIsStillLostNotWrong()
    {
        // The data holds another note, but nothing says this write reached the app: it is not the app's wrong value.
        var result = new WriteAttempt(Milk, Acknowledged: false, Stored: JsonValue.Create("Call mum")).Classify();

        Assert.Equal(WriteOutcome.LostWrite, result.Outcome);
        Assert.DoesNotContain("wrong value", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AWriteStoredAsMeantLanded()
    {
        Assert.Equal(WriteOutcome.Landed, new WriteAttempt(Milk, true, JsonValue.Create("Buy milk")).Classify().Outcome);
        // The answer went missing, the write did not.
        Assert.Equal(WriteOutcome.Landed, new WriteAttempt(Milk, false, JsonValue.Create("Buy milk")).Classify().Outcome);
        var note = JsonNode.Parse("""{"text":"Buy milk","done":false}""");
        Assert.Equal(WriteOutcome.Landed, new WriteAttempt(note, true, JsonNode.Parse("""{"done":false,"text":"Buy milk"}""")).Classify().Outcome);
    }

    [Fact]
    public async Task AWriteHeldByTheSlowBarrierIsLostBeforeTheReleaseAndLandedAfter()
    {
        // Read the data while the barrier still holds the write: nothing acknowledged, nothing stored, lost (not wrong).
        var clock = new VirtualBarrierClock();
        var pass = new SlowBarrier("save-slow", 50, clock).PassAsync();
        WriteAttempt Read() => new(Milk, pass.IsCompleted, pass.IsCompleted ? Milk.DeepClone() : null);

        clock.Advance(49);
        Assert.Equal(WriteOutcome.LostWrite, Read().Classify().Outcome);

        clock.Advance(1);
        await pass;
        Assert.Equal(WriteOutcome.Landed, Read().Classify().Outcome);
    }
}
