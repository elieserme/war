using System.Text.Json;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Platform;

// The platform accounts, for the operators (docs/10 §3.1): an operator creates another with a
// first password, which it signs in with and turns its second factor on. An account is
// blocked, never deleted (its audit stays); there is always an active operator; reset-mfa takes
// the second factor off (a lost phone), so the next signin sets it up again.

public static class PlatformAccounts
{
    /// <summary>Writes a platform account (the CLI makes the first operator with it)</summary>
    public static async Task<PlatformAccount> Create(AppDbContext db, PlatformCaller? caller, Passwords passwords, string email,
        string name, string password, string role, CancellationToken ct = default, Guid? partner = null)
    {
        if (await db.Sql.Exists<PlatformAccount>($"t.email = {email}", ct))
        {
            throw Problem.Conflict("email_already_registered", "E-mail já cadastrado.").ToException();
        }
        var account = new PlatformAccount
        {
            Id = Ids.New(), Email = email, Name = name, PasswordHash = await passwords.Hash(password), Role = role, PartnerId = partner,
            CreatedAt = Clock.Now(), CreatedBy = caller?.AccountId,
        };
        await db.Sql.Insert(account, ct);
        await PlatformAuditLog.Add(db, caller, "account.created", "account", account.Id.ToString(),
            new Dictionary<string, object?> { ["email"] = email, ["role"] = role, ["partnerId"] = partner });
        return account;
    }

    /// <summary>Runs the change on the account of the path, audits it and answers the account</summary>
    public static async Task<AccountView> Change(AppDbContext db, Writes writes, PlatformCaller caller, string? path, string action,
        Func<PlatformAccount, DateTime, Task> change, CancellationToken ct)
    {
        var id = Ids.FromPath(path);
        await using var write = await writes.BeginGlobal(caller.AccountId, ct);
        var a = await PlatformSessions.Locked(db, id, ct) ?? throw Problem.NotFound().ToException();
        await change(a, Clock.Now());
        await db.Sql.Update(a, ct);
        await PlatformAuditLog.Add(db, caller, action, "account", id.ToString());
        await write.Commit(ct);
        return AccountView.Of(a);
    }

    /// <summary>Ends the sessions of the account</summary>
    public static Task EndSessions(AppDbContext db, Guid account, DateTime now, CancellationToken ct = default) =>
        db.Sql.Execute($"update platform_session set revoked_at = {now} where account_id = {account} and revoked_at is null", ct);
}

/// <summary>GET /v1/platform/accounts</summary>
public sealed class ListAccounts(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<AccountView>>
{
    public override void Configure()
    {
        Get("/v1/platform/accounts");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var list = await db.Sql.List<PlatformAccount>(order: "t.status, t.name", ct: ct);
        await Send.OkAsync(list.Select(AccountView.Of).ToList(), ct);
    }
}

public sealed class AccountRequest
{
    public string? Email { get; set; }
    public string? Name { get; set; }
    public string? Password { get; set; }

    /// <summary>operator (default) or partner, with the partner it is of (docs/10 §3.5)</summary>
    public string? Role { get; set; }

    public string? PartnerId { get; set; }
}

/// <summary>POST /v1/platform/accounts: an operator</summary>
public sealed class CreateAccount(AppDbContext db, Writes writes, Passwords passwords, PlatformAuthenticator authenticator)
    : Endpoint<AccountRequest, AccountView>
{
    public override void Configure()
    {
        Post("/v1/platform/accounts");
    }

    public override async Task HandleAsync(AccountRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var errors = new FieldErrors();
        if (string.IsNullOrWhiteSpace(r.Email))
        {
            errors.Add("email", RuleExtensions.BlankMessage);
        }
        else if (!RuleExtensions.IsEmail(r.Email))
        {
            errors.Add("email", RuleExtensions.EmailMessage);
        }
        else if (r.Email.Length > 255)
        {
            errors.Add("email", "tamanho deve ser entre 0 e 255");
        }
        if (string.IsNullOrWhiteSpace(r.Name))
        {
            errors.Add("name", RuleExtensions.BlankMessage);
        }
        else if (r.Name.Length > 255)
        {
            errors.Add("name", "tamanho deve ser entre 0 e 255");
        }
        if (r.Password is null)
        {
            errors.Add("password", RuleExtensions.NullMessage);
        }
        var role = PlatformClaims.Operator;
        Guid? partner = null;
        if (r.Role == PlatformClaims.Partner)
        {
            role = PlatformClaims.Partner;
            if (Guid.TryParse(r.PartnerId, out var id))
            {
                partner = id;
            }
            else
            {
                errors.Add("partnerId", "Informe o parceiro da conta.");
            }
        }
        else if (r.Role is not null && r.Role != PlatformClaims.Operator)
        {
            errors.Add("role", "operator ou partner");
        }
        errors.ThrowIfAny();
        var email = RuleExtensions.NormalizeEmail(r.Email!);
        foreach (var message in Passwords.PolicyErrors(r.Password, email))
        {
            errors.Add("password", message);
        }
        errors.ThrowIfAny();
        PlatformAccount account;
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            if (partner is { } of && !await db.Sql.Exists<PlatformPartner>($"t.id = {of}", ct))
            {
                throw Problem.Invalid("partnerId", "Parceiro não encontrado.").ToException();
            }
            account = await PlatformAccounts.Create(db, caller, passwords, email, r.Name!.Trim(), r.Password!, role, ct, partner);
            await write.Commit(ct);
        }
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/platform/accounts/" + account.Id;
        await Send.ResponseAsync(AccountView.Of(account), 201, ct);
    }
}

public sealed class AccountNameRequest
{
    public string? Name { get; set; }
}

public sealed class AccountNameValidator : Validator<AccountNameRequest>
{
    public AccountNameValidator() => RuleFor(r => r.Name).NotBlank().MaxLength(255);
}

/// <summary>PUT /v1/platform/accounts/{id}: the name</summary>
public sealed class UpdateAccount(AppDbContext db, Writes writes, PlatformAuthenticator authenticator)
    : Endpoint<AccountNameRequest, AccountView>
{
    public override void Configure()
    {
        Put("/v1/platform/accounts/{id}");
    }

    public override async Task HandleAsync(AccountNameRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformAccounts.Change(db, writes, caller, Route<string>("id", isRequired: false), "account.updated",
            (a, now) =>
            {
                a.Name = r.Name!.Trim();
                a.UpdatedAt = now;
                return Task.CompletedTask;
            }, ct), ct);
    }
}

/// <summary>POST /v1/platform/accounts/{id}/block: its sessions end</summary>
public sealed class BlockAccount(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : EndpointWithoutRequest<AccountView>
{
    public override void Configure()
    {
        Post("/v1/platform/accounts/{id}/block");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformAccounts.Change(db, writes, caller, Route<string>("id", isRequired: false), "account.blocked",
            async (a, now) =>
            {
                if (a.Id == caller.AccountId)
                {
                    throw Problem.Conflict("self", "Você não pode bloquear a própria conta.").ToException();
                }
                if (a.Role == PlatformClaims.Operator && a.Status == "active"
                    && !await db.Sql.Exists<PlatformAccount>($"t.role = {PlatformClaims.Operator} and t.status = 'active' and t.id <> {a.Id}", ct))
                {
                    throw Problem.Conflict("last_operator", "A plataforma precisa de ao menos um operador ativo.").ToException();
                }
                a.Status = "blocked";
                a.UpdatedAt = now;
                await PlatformAccounts.EndSessions(db, a.Id, now, ct);
            }, ct), ct);
    }
}

/// <summary>POST /v1/platform/accounts/{id}/unblock</summary>
public sealed class UnblockAccount(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : EndpointWithoutRequest<AccountView>
{
    public override void Configure()
    {
        Post("/v1/platform/accounts/{id}/unblock");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformAccounts.Change(db, writes, caller, Route<string>("id", isRequired: false), "account.unblocked",
            (a, now) =>
            {
                a.Status = "active";
                a.FailedLoginCount = 0;
                a.LockedUntil = null;
                a.UpdatedAt = now;
                return Task.CompletedTask;
            }, ct), ct);
    }
}

/// <summary>POST /v1/platform/accounts/{id}/reset-mfa: its sessions end too</summary>
public sealed class ResetAccountMfa(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : EndpointWithoutRequest<AccountView>
{
    public override void Configure()
    {
        Post("/v1/platform/accounts/{id}/reset-mfa");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformAccounts.Change(db, writes, caller, Route<string>("id", isRequired: false), "mfa.reset",
            async (a, now) =>
            {
                a.TotpSecret = null;
                a.TotpEnabledAt = null;
                a.TotpLastStep = 0;
                a.UpdatedAt = now;
                await PlatformAccounts.EndSessions(db, a.Id, now, ct);
            }, ct), ct);
    }
}

public sealed record AuditView(Guid Id, Guid? AccountId, string? AccountName, string? AccountEmail, string Action, string? TargetType,
    string? TargetId, JsonElement Data, string? Ip, DateTime CreatedAt);

/// <summary>GET /v1/platform/audit?accountId=&amp;targetType=&amp;targetId=: the newest first</summary>
public sealed class ListAudit(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<AuditView>>
{
    public override void Configure()
    {
        Get("/v1/platform/audit");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var account = parameters.Uuid("accountId");
        var targetType = parameters.Get("targetType") ?? "";
        var targetId = parameters.Get("targetId") ?? "";
        FormattableString where = $"({account}::uuid is null or l.account_id = {account}) and ({targetType} = '' or l.target_type = {targetType}) and ({targetId} = '' or l.target_id = {targetId})";
        var total = await db.Sql.Scalar<long>(new SqlText("select count(*) from platform_audit l where ").Append(where), ct);
        var rows = await db.Sql.Rows(new SqlText("select ").Push(Table<PlatformAudit>.Map.Select("l"))
            .Push(", a.name, a.email from platform_audit l left join platform_account a on a.id = l.account_id where ").Append(where)
            .Append($" order by l.created_at desc, l.id desc limit {size} offset {page * size}"),
            r => (l: Table<PlatformAudit>.Map.Read(r, 0), Name: r.IsDBNull(Table<PlatformAudit>.Map.Width) ? null : r.GetString(Table<PlatformAudit>.Map.Width),
                Email: r.IsDBNull(Table<PlatformAudit>.Map.Width + 1) ? null : r.GetString(Table<PlatformAudit>.Map.Width + 1)), ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(rows.Select(r => new AuditView(r.l.Id, r.l.AccountId, r.Name, r.Email, r.l.Action, r.l.TargetType,
            r.l.TargetId, JsonDocument.Parse(r.l.Data).RootElement.Clone(), r.l.Ip, r.l.CreatedAt)).ToList(), ct);
    }
}
