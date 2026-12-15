namespace Decisao.Api.Demo;

/// <summary>The choices of a demonstration company (seed-demo [options])</summary>
public sealed record DemoOptions
{
    /// <summary>The CNPJ of the company; a fictitious alphanumeric one (DEMO...) when not given</summary>
    public string Cnpj { get; init; } = "";

    public string TradeName { get; init; } = "Loja Demo";

    /// <summary>The password of every user; a random one, printed once, when not given</summary>
    public string Password { get; init; } = "";

    /// <summary>The e-mail of the owner; dono.&lt;cnpj&gt;@&lt;email domain&gt; when not given</summary>
    public string OwnerEmail { get; init; } = "";

    public string EmailDomain { get; init; } = "demo.decisao.net";

    /// <summary>The seed of the random choices: the same seed makes the same company</summary>
    public ulong Seed { get; init; } = 2026;

    public bool Images { get; init; } = true;

    public static DemoOptions Parse(IReadOnlyList<string> args)
    {
        var o = new DemoOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string Value() => i + 1 < args.Count ? args[++i] : throw new ArgumentException($"{arg} needs a value");
            o = arg switch
            {
                "--cnpj" => o with { Cnpj = Value() },
                "--trade-name" => o with { TradeName = Value() },
                "--password" => o with { Password = Value() },
                "--owner-email" => o with { OwnerEmail = Value() },
                "--email-domain" => o with { EmailDomain = Value() },
                "--seed" => o with { Seed = ulong.TryParse(Value(), out var seed) ? seed : throw new ArgumentException("--seed needs a number") },
                "--no-images" => o with { Images = false },
                _ => throw new ArgumentException($"Unknown option {arg}"),
            };
        }
        return o;
    }
}

/// <summary>A user of the demonstration company</summary>
public sealed class DemoUser
{
    public required string Role { get; init; }
    public required string Name { get; init; }
    public required string Email { get; init; }
    public string UserId { get; set; } = "";
    internal string Token { get; set; } = "";
}

public sealed record DemoOutcome(string CompanyId, string TradeName, string Password, IReadOnlyList<DemoUser> Users, IReadOnlyDictionary<string, long> Counts);

/// <summary>What seed-demo cannot do (a CNPJ or e-mail in use, an invalid option, an answer of the API it did not expect)</summary>
public sealed class DemoException(string message) : Exception(message);
