using System.Text.Json;
using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Platform;

// The API of who runs the SaaS (docs/10): the operators and, later, the partners. Its routes
// live under /v1/platform with tokens of their own (JwtTokens.IssuePlatform). The platform
// reads and writes the global tables across the companies, never the tables of a company.
// Every change made by an account is written to platform_audit in the same transaction.

/// <summary>The platform account of a request</summary>
public sealed record PlatformCaller(Guid AccountId, string Email, string Role, Guid? PartnerId, Guid SessionId, string? Ip)
{
    /// <summary>Nothing for an operator, 403 otherwise</summary>
    public void Operator()
    {
        if (Role != PlatformClaims.Operator)
        {
            throw Problem.Forbidden("forbidden", "Só para operadores da plataforma.").ToException();
        }
    }
}

/// <summary>
/// The platform account of the request. Every request reads the account and its session again
/// (the platform is used by few people): a blocked account, or a session signed out, stops at
/// once, not when its access token expires.
/// </summary>
public sealed class PlatformAuthenticator(IHttpContextAccessor http, JwtTokens tokens, AppDbContext db)
{
    public async Task<PlatformCaller> Caller()
    {
        var context = http.HttpContext!;
        var header = context.Request.Headers.Authorization.ToString();
        var token = header.Length >= 7 && header[..7].Equals("bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : "";
        if (token.Length == 0)
        {
            throw Problem.Unauthorized("unauthorized", "Autenticação necessária.").ToException();
        }
        var (claims, code) = await tokens.ValidatePlatform(token, false);
        if (claims is null)
        {
            throw Problem.Unauthorized(code, "Token de acesso inválido ou expirado.").ToException();
        }
        var now = Clock.Now();
        var states = await db.Sql.Rows($"""
            select a.status, a.role, a.partner_id, exists (select 1 from platform_session s where s.family_id = {claims.SessionId}
                and s.account_id = a.id and s.revoked_at is null and s.expires_at > {now})
            from platform_account a where a.id = {claims.AccountId}
            """, r => (Status: r.GetString(0), Role: r.GetString(1), PartnerId: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2), Live: r.GetBoolean(3)),
            context.RequestAborted);
        var state = states is [var one] ? one : default;
        if (states.Count == 0 || !state.Live)
        {
            throw Problem.Unauthorized("token_invalid", "Sessão encerrada. Entre de novo.").ToException();
        }
        if (state.Status != "active")
        {
            throw Problem.Forbidden("account_blocked", "Esta conta está bloqueada.").ToException();
        }
        return new PlatformCaller(claims.AccountId, claims.Email, state.Role, state.PartnerId, claims.SessionId, ClientIp.Of(context));
    }

    /// <summary>The caller when it is an operator</summary>
    public async Task<PlatformCaller> Operator()
    {
        var caller = await Caller();
        caller.Operator();
        return caller;
    }
}

public static class PlatformAuditLog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, TypeInfoResolver = Common.Json.ApiJsonContext.Default,
    };

    /// <summary>Records an action of a platform account, in the transaction of the change (saved with it)</summary>
    public static Task Add(AppDbContext db, PlatformCaller? caller, string action, string targetType, string targetId,
        IReadOnlyDictionary<string, object?>? data = null) =>
        db.Sql.Insert(new PlatformAudit
        {
            Id = Ids.New(), AccountId = caller?.AccountId, Action = action, TargetType = targetType.Length == 0 ? null : targetType,
            TargetId = targetId.Length == 0 ? null : targetId, Data = Common.Json.JsonConventions.Serialize(data ?? new Dictionary<string, object?>(), Options),
            Ip = caller?.Ip, CreatedAt = Clock.Now(),
        });
}
