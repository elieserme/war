using System.Security.Cryptography;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Platform;

/// <summary>
/// platform-operator --email &lt;e-mail&gt; --name &lt;name&gt;: creates an operator of the platform
/// (docs/10 §3.1), the first one above all, since only an operator creates the others. The
/// password comes from PLATFORM_OPERATOR_PASSWORD or, without it, is made and printed once; the
/// second factor is set up at the first signin.
/// </summary>
public static class PlatformOperatorCommand
{
    public const string Name = "platform-operator";

    /// <summary>The exit code</summary>
    public static async Task<int> Run(IServiceProvider services, string[] args)
    {
        string? email = null, name = null;
        for (var i = 0; i < args.Length; i++)
        {
            var (key, value) = args[i].Split('=', 2) is [var k, var v] ? (k, v) : (args[i], i + 1 < args.Length ? args[++i] : "");
            switch (key.TrimStart('-'))
            {
                case "email":
                    email = value;
                    break;
                case "name":
                    name = value;
                    break;
                default:
                    Console.Error.WriteLine($"{Name}: unknown flag {key}");
                    return 2;
            }
        }
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine($"usage: {Name} --email <e-mail> --name <name>");
            return 2;
        }
        var password = Environment.GetEnvironmentVariable("PLATFORM_OPERATOR_PASSWORD") ?? "";
        var made = password.Length == 0;
        if (made)
        {
            password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_');
        }
        var normalized = RuleExtensions.NormalizeEmail(email);
        var problems = Passwords.PolicyErrors(password, normalized);
        if (problems.Count > 0)
        {
            Console.Error.WriteLine("PLATFORM_OPERATOR_PASSWORD: " + string.Join(" ", problems));
            return 1;
        }
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var writes = scope.ServiceProvider.GetRequiredService<Writes>();
        Domain.Entities.PlatformAccount account;
        try
        {
            await using var write = await writes.BeginGlobal(null);
            account = await PlatformAccounts.Create(db, null, scope.ServiceProvider.GetRequiredService<Passwords>(), normalized,
                name.Trim(), password, PlatformClaims.Operator);
            await write.Commit();
        }
        catch (ProblemException e)
        {
            Console.Error.WriteLine($"{Name}: {e.Problem.Detail}");
            return 1;
        }
        Console.WriteLine($"Operator {normalized} ({account.Id}) created.");
        if (made)
        {
            Console.WriteLine($"Password: {password}\n(shown once; the authenticator app is set up at the first signin)");
        }
        return 0;
    }
}
