namespace Decisao.Domain;

public interface ITenantRow
{
    Guid TenantId { get; }
}

public interface ICompanyRow : ITenantRow
{
    Guid CompanyId { get; }
}

/// <summary>Identifies the subscription boundary shared by related companies.</summary>
public sealed class Tenant(Guid id, string name)
{
    public Guid Id { get; private set; } = id;
    public string Name { get; private set; } = name;
}

/// <summary>Identifies a legal entity under its tenant and owns the establishment directory.</summary>
public sealed class Company(Guid tenantId, Guid id, string document, string legalName) : ITenantRow
{
    public Guid TenantId { get; private set; } = tenantId;
    public Guid Id { get; private set; } = id;
    public string Document { get; private set; } = document.Trim().ToUpperInvariant();
    public string LegalName { get; private set; } = legalName;
}

/// <summary>Represents the establishment used to scope operations and user access within a company.</summary>
public sealed class Store(Guid tenantId, Guid companyId, string name) : ICompanyRow
{
    public Guid TenantId { get; private set; } = tenantId;
    public Guid CompanyId { get; private set; } = companyId;
    public Guid Id { get; private set; } = Ids.New();
    public string Name { get; private set; } = name;

    /// <summary>Rejects blank store names and trims surrounding whitespace.</summary>
    public void Rename(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Name = value.Trim();
    }
}

/// <summary>Identifies an inventory location within a store, separately from the company that owns its records.</summary>
public sealed class Warehouse(Guid tenantId, Guid companyId, Guid storeId, string name) : ICompanyRow
{
    public Guid TenantId { get; private set; } = tenantId;
    public Guid CompanyId { get; private set; } = companyId;
    public Guid Id { get; private set; } = Ids.New();
    public Guid StoreId { get; private set; } = storeId;
    public string Name { get; private set; } = name;
    public string Code { get; set; } = "PRINCIPAL";
    public bool IsDefault { get; set; } = true;
    public bool AllowSale { get; set; } = true;
    public bool Active { get; set; } = true;
    public bool Archived { get; set; }
    public string? Location { get; set; }
    /// <summary>Applies the supplied warehouse name without further normalization.</summary>
    public void Rename(string value) => Name = value;
}
