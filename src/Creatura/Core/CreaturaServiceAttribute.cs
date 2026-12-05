namespace Creatura;

/// <summary>
/// Marks a provider of an outside-facing service: one that reaches the disk, the machine or the network. Callers
/// depend on <see cref="Contract"/>, never on the class, so a host swaps the provider in its container without
/// changing them (docs/replaceable-services.md). Every contract named here has a default provider registered by
/// <c>Creatura.Cells.Sqlite.CreaturaServices.AddCreaturaServices</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class CreaturaServiceAttribute(Type contract) : Attribute
{
    /// <summary>The public interface callers depend on.</summary>
    public Type Contract { get; } = contract;
}
