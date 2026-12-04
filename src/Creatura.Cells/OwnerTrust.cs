namespace Creatura.Cells;

/// <summary>
/// Thrown when an entry is offered to a home's ledger under an owner key the home does not trust, or under a key
/// that did not endorse it. An <see cref="InvalidOperationException"/>, like every other refusal of the ledger.
/// </summary>
public sealed class InvalidSignatureException(string message) : InvalidOperationException(message);

/// <summary>
/// The owner keys a cell trusts: its own owner's and its teammates', each by its owner id (the fingerprint of the key,
/// <see cref="CellKey.FingerprintOf"/>: an owner is named by its key, as a cell is). Public keys only; a private key
/// never enters this set. A ledger built from it (<see cref="Ledger"/>) accepts entries whose cell any of them endorsed.
/// </summary>
public sealed class Keys
{
    private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
    private readonly Action<string>? _keep;

    /// <param name="ownerPublicKeys">The owner keys trusted from the start: the cell's own owner's first.</param>
    public Keys(params IEnumerable<string> ownerPublicKeys) : this(ownerPublicKeys, null) { }

    /// <param name="keep">Called with each teammate key added, so a home keeps it across restarts.</param>
    internal Keys(IEnumerable<string> ownerPublicKeys, Action<string>? keep)
    {
        foreach (var key in ownerPublicKeys) _owners.TryAdd(OwnerIdOf(key), key);
        _keep = keep;
    }

    /// <summary>The id of the owner whose public key this is.</summary>
    public static string OwnerIdOf(string publicKey) => CellKey.FingerprintOf(publicKey);

    /// <summary>The trusted owners: owner id to public key.</summary>
    public IReadOnlyDictionary<string, string> TrustedOwners => _owners;

    public IReadOnlyCollection<string> PublicKeys => _owners.Values;

    public bool Trusts(string ownerPublicKey) => _owners.TryGetValue(OwnerIdOf(ownerPublicKey), out var held) && held == ownerPublicKey;

    /// <summary>
    /// Trusts a teammate's owner key: entries whose cell it endorsed are accepted from now on. Returns false when it was
    /// trusted already. Throws when the key is not an ECDSA P-256 public key or <paramref name="ownerId"/> is not its id.
    /// </summary>
    public bool AddTrustedOwner(string ownerId, string publicKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKey);
        var key = publicKey.Trim();
        if (!OwnerPublicKeys.IsPublicKey(key)) throw new ArgumentException("not an ECDSA P-256 owner public key", nameof(publicKey));
        if (OwnerIdOf(key) != ownerId.Trim()) throw new ArgumentException($"{ownerId.Trim()} is not the id of that key, {OwnerIdOf(key)} is", nameof(ownerId));
        if (Trusts(key)) return false;
        _keep?.Invoke(key);
        _owners[OwnerIdOf(key)] = key;
        return true;
    }

    /// <summary>An empty ledger that trusts these owners.</summary>
    public WorkLedger Ledger() => new(PublicKeys);
}
