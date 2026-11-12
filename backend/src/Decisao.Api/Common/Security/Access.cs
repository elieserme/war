namespace Decisao.Api.Common.Security;

/// <summary>What a membership may do in its company: its roles, their permissions and its stores</summary>
public sealed record Access(bool Active, bool Owner, IReadOnlyList<string> Roles, IReadOnlySet<string> Permissions,
    IReadOnlyList<Guid> StoreIds)
{
    public const string OwnerRole = "owner";

    public static readonly Access None = new(false, false, [], new HashSet<string>(), []);

    /// <summary>The permissions shown to the client: * for the owner</summary>
    public IReadOnlyList<string> VisiblePermissions() =>
        Owner ? ["*"] : Permissions.Order(StringComparer.Ordinal).ToList();
}
