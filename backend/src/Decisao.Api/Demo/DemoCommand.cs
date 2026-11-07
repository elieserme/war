using System.Diagnostics;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Settings;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Decisao.Api.Demo;

/// <summary>
/// seed-demo [options]: runs the seed against this process, listening on the loopback only and
/// without the jobs, and prints the users once
/// </summary>
public static class DemoCommand
{
    public const string Name = "seed-demo";

    /// <summary>The settings of the command: no jobs, and no API_DOMAIN (the seed calls 127.0.0.1)</summary>
    public static void PrepareEnvironment()
    {
        Environment.SetEnvironmentVariable("JOBS_ENABLED", "false");
        Environment.SetEnvironmentVariable("API_DOMAIN", null);
    }

    public static async Task<int> Run(WebApplication app, DemoOptions options, AppSettings settings)
    {
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(2) };
            MailOutbox.Held = true;
            var started = Stopwatch.StartNew();
            var outcome = await DemoSeed.Run(http, settings.ConnectionString(), options, verbose: true);
            Console.WriteLine($"\nDemo company {outcome.CompanyId} ({outcome.TradeName}) in {(int)started.Elapsed.TotalSeconds}s");
            foreach (var (name, count) in outcome.Counts)
            {
                Console.WriteLine($"  {name}: {count}");
            }
            Console.WriteLine("\nUsers (the password is shown only now):");
            foreach (var user in outcome.Users)
            {
                Console.WriteLine($"  {user.Role,-13} {user.Email}");
            }
            Console.WriteLine($"  {"password",-13} {outcome.Password}");
            return 0;
        }
        catch (DemoException e)
        {
            await Console.Error.WriteLineAsync($"{Name}: {e.Message}");
            return 1;
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
