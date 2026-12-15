namespace Decisao.Api.Features.Stores;

public sealed record StoreResponse(Guid Id, string Name, string? Cnpj, string? OpeningHours, string? StateRegistration,
    string? Email, string? Phone, string? ZipCode, string? Street, string? Number, string? Complement, string? District,
    string? City, string? CityIbgeCode, string? State, bool IsHeadquarters, string? ImageUrl, string? ImageThumbUrl);

/// <summary>A store as the history keeps it (with the key of its photo)</summary>
public sealed record StoreSnapshot(Guid Id, string Name, string? Cnpj, string? OpeningHours, string? StateRegistration,
    string? Email, string? Phone, string? ZipCode, string? Street, string? Number, string? Complement, string? District,
    string? City, string? CityIbgeCode, string? State, bool IsHeadquarters, string? ImagePath);
