using System.Text.Json.Nodes;

namespace Creatura.Worlds.Web;

/// <summary>What became of one write, told apart by cause.</summary>
public enum WriteOutcome
{
    /// <summary>The app took it and keeps what was meant.</summary>
    Landed,

    /// <summary>It never reached the app: no acknowledgement came, or the app acknowledged and keeps nothing for it.</summary>
    LostWrite,

    /// <summary>The app took it (it acknowledged) and keeps another value than the one meant.</summary>
    WrongWrite,
}

/// <summary>A write's outcome and, in words, why.</summary>
public sealed record WriteClassification(WriteOutcome Outcome, string Detail);

/// <summary>
/// One write, as the world saw it: the value meant, whether the app acknowledged it, and what the app's data holds for
/// it afterwards (null: nothing). A lost write and a wrong one both leave the data without what was meant, and a run
/// judged by the data alone cannot say which; this can, so a failed cell is put down to the network (lost) or to the
/// app or the input (wrong).
/// </summary>
public sealed record WriteAttempt(JsonNode? Intended, bool Acknowledged, JsonNode? Stored)
{
    /// <summary>
    /// Lost when no acknowledgement came, unless the data holds just what was meant (the answer went missing, the write
    /// did not); lost too when the app acknowledged and keeps nothing (a lie). Wrong only when the app acknowledged and
    /// keeps something else. Landed when the data holds what was meant.
    /// </summary>
    public WriteClassification Classify()
    {
        if (Stored is not null && JsonNode.DeepEquals(Stored, Intended))
            return new(WriteOutcome.Landed, Acknowledged ? $"stored {Show(Stored)}, as meant" : $"stored {Show(Stored)}, as meant; the acknowledgement never came");
        if (!Acknowledged)
            return new(WriteOutcome.LostWrite, $"the write of {Show(Intended)} never reached the app: no acknowledgement came");
        if (Stored is null)
            return new(WriteOutcome.LostWrite, $"the write of {Show(Intended)} never reached the app: it was acknowledged, and the app keeps nothing for it");
        return new(WriteOutcome.WrongWrite, $"wrong value: the app acknowledged {Show(Intended)} and stored {Show(Stored)}");
    }

    private static string Show(JsonNode? value) => value?.ToJsonString() ?? "null";
}
