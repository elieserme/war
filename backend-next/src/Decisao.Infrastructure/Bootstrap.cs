using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Infrastructure;

public static class Bootstrap
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, string? connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        services.AddScoped<CompanySession>();
        return services;
    }
}
