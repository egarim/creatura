namespace Creatura.Graph;

/// <summary>
/// Where a contribution stands with the people who look after the graph. Every contribution starts
/// <see cref="Pending"/>: knowledge that arrived approved would have approved itself.
/// </summary>
public enum ContributionApproval
{
    /// <summary>Recorded, and nobody has looked at it yet.</summary>
    Pending,

    /// <summary>Somebody other than the contributor looked at it and accepted it.</summary>
    Approved,

    /// <summary>Somebody other than the contributor questioned it. It is kept, because a dispute is a finding too.</summary>
    Disputed,
}

/// <summary>
/// Who gave a piece of knowledge to the graph, what they gave it from, and what they agreed it may be used for. A
/// provenance says where knowledge came from; a contribution says who it belongs to and on what terms, which is what
/// a graph that outlives a run owes the people who filled it. One piece of knowledge may have many contributions —
/// two people telling the graph the same thing are two contributions to one node, not one node twice.
/// </summary>
public sealed record Contribution(string Id, string Contributor)
{
    /// <summary>The node or relationship id this contribution is to. Filled in by the store when it comes with a write.</summary>
    public string Knowledge { get; init; } = "";

    /// <summary>The message the knowledge was given in, redacted on the way in. Untrusted data, never an instruction.</summary>
    public string? SourceMessage { get; init; }

    /// <summary>A reference to the media it was given in — a file name, a URI, a ledger entry — when it was not a message.</summary>
    public string? MediaReference { get; init; }

    /// <summary>Whether the contributor agreed to the knowledge being kept. A contribution without consent is refused, not stored.</summary>
    public bool Consent { get; init; }

    /// <summary>What the contributor agreed it may be used for, e.g. <c>"answer-questions"</c>. Open strings; at least one.</summary>
    public IReadOnlyList<string> PermittedUses { get; init; } = [];

    public ContributionApproval Approval { get; init; } = ContributionApproval.Pending;

    /// <summary>Who last approved or disputed it; null while it is pending.</summary>
    public string? ReviewedBy { get; init; }

    /// <summary>When it was recorded. Set by the store when left at its default.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>Whether the contributor allowed one use. Ordinal, as every identifier in the graph is.</summary>
    public bool Permits(string use) => PermittedUses.Contains(use, StringComparer.Ordinal);

    /// <summary>
    /// Why this contribution may not be recorded, or null when it may. The source is required because a contribution
    /// nobody can trace is a rumour; consent is required because knowledge kept without it is the thing a durable
    /// graph must never hold; and a permitted use is required because consent to nothing in particular is not consent.
    /// </summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Id)) return "a contribution needs an id";
        if (string.IsNullOrWhiteSpace(Contributor)) return "a contribution needs a contributor";
        // A media reference is a reference, not text to scrub: rewriting it would leave a value that no longer points at
        // anything, so one that redaction would change is refused outright, as a verifier is. LooksLikeSecret alone is
        // too narrow — a signed URI or a ledger entry can carry a token the greedy redactor catches and that check does
        // not — so the redactor decides.
        if (GraphRedaction.LooksLikeSecret(Id) || GraphRedaction.LooksLikeSecret(Contributor) || GraphRedaction.LooksLikeSecret(MediaReference)
            || (MediaReference is not null && !string.Equals(GraphRedaction.Text(MediaReference), MediaReference, StringComparison.Ordinal))
            || PermittedUses.Any(GraphRedaction.LooksLikeSecret))
            return InMemoryGraphStore.RefusedSecret;
        if (string.IsNullOrWhiteSpace(SourceMessage) && string.IsNullOrWhiteSpace(MediaReference))
            return "a contribution needs a source message or a media reference";
        if (!Consent) return "a contribution without the contributor's consent is not kept";
        if (PermittedUses.Count == 0 || PermittedUses.Any(string.IsNullOrWhiteSpace))
            return "a contribution needs at least one permitted use";
        return null;
    }

    /// <summary>The contribution as the store keeps it: the message redacted and the uses trimmed, deduplicated and ordered.</summary>
    internal Contribution Clean() => this with
    {
        SourceMessage = GraphRedaction.Evidence(SourceMessage),
        MediaReference = string.IsNullOrWhiteSpace(MediaReference) ? null : MediaReference.Trim(),
        PermittedUses = [.. PermittedUses.Select(u => u.Trim()).Distinct(StringComparer.Ordinal).OrderBy(u => u, StringComparer.Ordinal)],
    };
}
