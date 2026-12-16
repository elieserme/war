using Decisao.Infrastructure;
using FastEndpoints;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddFastEndpoints();
builder.Services.AddPersistence(builder.Configuration.GetConnectionString("App"));
var app = builder.Build();
app.UseFastEndpoints();
app.MapGet("/health/ready", async (NpgsqlDataSource source, CancellationToken ct) =>
{
    try
    {
        await using var cmd = source.CreateCommand("SELECT 1 FROM organization.store LIMIT 0");
        await cmd.ExecuteNonQueryAsync(ct);
        return Results.Ok();
    }
    catch (NpgsqlException)
    {
        return Results.StatusCode(503);
    }
});
app.Run();

public sealed class Live : EndpointWithoutRequest
{
    public override void Configure()
    {
        Get("/health/live");
        AllowAnonymous();
    }

    public override Task HandleAsync(CancellationToken ct) => Send.OkAsync(ct);
}
