using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Npgsql;

namespace Decisao.Api.Demo;

/// <summary>Runs the seed against this process, listening on the loopback only, and prints the users once</summary>
public static class DemoCommand
{
    public static async Task<int> Run(WebApplication app, DemoOptions options)
    {
        Mail.EmailOutbox.Held = true;
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(2) };
            var started = DateTime.UtcNow;
            var result = await new DemoSeed(http, app.Services.GetRequiredService<NpgsqlDataSource>(), options, Console.Out).Run();
            Console.WriteLine();
            Console.WriteLine($"Demo company {result.CompanyId} ({result.TradeName}) in {(DateTime.UtcNow - started).TotalSeconds:0}s");
            foreach (var (name, count) in result.Counts.OrderBy(c => c.Key))
            {
                Console.WriteLine($"  {name}: {count}");
            }
            Console.WriteLine();
            Console.WriteLine("Users (the password is shown only now):");
            foreach (var user in result.Users)
            {
                Console.WriteLine($"  {user.Role,-13} {user.Email}");
            }
            Console.WriteLine($"  password      {result.Password}");
            return 0;
        }
        catch (DemoException e)
        {
            Console.Error.WriteLine("seed-demo: " + e.Message);
            return 1;
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
