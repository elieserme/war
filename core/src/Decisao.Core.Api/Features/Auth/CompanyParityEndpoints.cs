using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Auth;

/// <summary>
/// Parity endpoints for /v1/companies/current/* (logo upload/delete and company rule settings).
/// 100% Native AOT compatible.
/// </summary>
public static class CompanyParityEndpoints
{
    private const decimal DefaultMaxDiscountPercentWithoutApproval = 10.00m;
    private const int DefaultQuoteValidityDays = 15;
    private const int DefaultWarrantyDays = 90;
    private const bool DefaultAllowNegativeStock = false;
    private const bool DefaultRequireCashSession = true;

    public static void MapCompanyParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var company = routes.MapGroup("/v1/companies/current").WithTags("Company");

        company.MapPut("/logo", PutLogoAsync)
            .WithSummary("Upload or replace current company logo");
        company.MapDelete("/logo", DeleteLogoAsync)
            .WithSummary("Remove current company logo");
        company.MapGet("/settings", GetSettingsAsync)
            .WithSummary("Get current company operational settings");
        company.MapPut("/settings", PutSettingsAsync)
            .WithSummary("Update current company operational settings");
    }

    // -------------------------------------------------------------------------
    // Company Logo
    // -------------------------------------------------------------------------

    private static async Task<IResult> PutLogoAsync(
        HttpContext ctx,
        DbSession db,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "company.update", ct);
        var bytes = await AuthParitySupport.ReadUploadBytesAsync(ctx.Request, settings.MaxUploadBytes, ct);
        var (ext, contentType) = ImageService.DetectImageFormat(bytes);

        var key = $"{caller.CompanyId}/company/logo/{Guid.CreateVersion7()}{ext}";
        await AuthParitySupport.UploadWithThumbAsync(images, key, bytes, contentType, ct);

        string? previousPath;
        CompanyRow updated;

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            await using (var lockCmd = tx.CreateCommand("""
                select id, legal_name, trade_name, status, logo_path
                from public.company
                where id = $1
                for update
                """))
            {
                lockCmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await lockCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound();

                previousPath = r.IsDBNull(4) ? null : r.GetString(4);
                updated = new CompanyRow
                {
                    Id = r.GetString(0),
                    LegalName = r.GetString(1),
                    TradeName = r.GetString(2),
                    Status = r.GetString(3),
                    LogoPath = key
                };
            }

            await using (var updCmd = tx.CreateCommand("""
                update public.company
                set logo_path = $1, updated_at = $2, updated_by = $3
                where id = $4
                """))
            {
                updCmd.Parameters.AddWithValue(key);
                updCmd.Parameters.AddWithValue(tx.Now);
                updCmd.Parameters.AddWithValue(caller.UserId);
                updCmd.Parameters.AddWithValue(caller.CompanyId);
                await updCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        if (!string.IsNullOrEmpty(previousPath) && previousPath != key)
            await AuthParitySupport.DeleteWithThumbSafeAsync(images, previousPath, ct);

        var summary = AuthMapper.ToSummary(updated, images.UrlOf(key), images.ThumbUrlOf(key));
        return Results.Json(summary, AppJsonContext.Default.CompanySummaryResponse);
    }

    private static async Task<IResult> DeleteLogoAsync(
        HttpContext ctx,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "company.update", ct);
        string? previousPath;

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            await using (var lockCmd = tx.CreateCommand("select logo_path from public.company where id = $1 for update"))
            {
                lockCmd.Parameters.AddWithValue(caller.CompanyId);
                var obj = await lockCmd.ExecuteScalarAsync(ct);
                previousPath = obj is string s ? s : null;
            }

            await using (var updCmd = tx.CreateCommand("""
                update public.company
                set logo_path = null, updated_at = $1, updated_by = $2
                where id = $3
                """))
            {
                updCmd.Parameters.AddWithValue(tx.Now);
                updCmd.Parameters.AddWithValue(caller.UserId);
                updCmd.Parameters.AddWithValue(caller.CompanyId);
                await updCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        if (!string.IsNullOrEmpty(previousPath))
            await AuthParitySupport.DeleteWithThumbSafeAsync(images, previousPath, ct);

        return Results.NoContent();
    }

    // -------------------------------------------------------------------------
    // Company Settings (company.settings JSONB)
    // -------------------------------------------------------------------------

    internal readonly record struct ParsedSettings(
        decimal MaxDiscountPercentWithoutApproval,
        int QuoteValidityDays,
        int DefaultWarrantyDays,
        bool AllowNegativeStock,
        bool RequireCashSession);

    /// <summary>The rules of the company of the transaction (Go's core.LoadCompanySettings).</summary>
    internal static async Task<ParsedSettings> LoadSettingsAsync(DbWriteTx tx, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("select settings::text from public.company where id = $1");
        cmd.Parameters.AddWithValue(tx.TenantId);
        return ParseSettings(await cmd.ExecuteScalarAsync(ct) as string);
    }

    private static async Task<IResult> GetSettingsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        if (!caller.Access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var raw = await db.GlobalAsync(async (conn, ct2) =>
        {
            await using var cmd = new NpgsqlCommand("select settings::text from public.company where id = $1", conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            return await cmd.ExecuteScalarAsync(ct2) as string;
        }, ct);

        var parsed = ParseSettings(raw);
        return AuthParitySupport.JsonResult(ToResponseJson(parsed));
    }

    private static async Task<IResult> PutSettingsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "settings.update", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);

        var maxDiscount = AuthParitySupport.GetOptionalDecimal(body, "maxDiscountPercentWithoutApproval");
        var quoteDays = AuthParitySupport.GetOptionalInt64(body, "quoteValidityDays");
        var warrantyDays = AuthParitySupport.GetOptionalInt64(body, "defaultWarrantyDays");
        var allowNegative = AuthParitySupport.GetOptionalBool(body, "allowNegativeStock");
        var requireCash = AuthParitySupport.GetOptionalBool(body, "requireCashSession");

        var errors = new ValidationErrors();
        if (maxDiscount.HasValue && (maxDiscount.Value < 0m || maxDiscount.Value > 100m || maxDiscount.Value != Math.Round(maxDiscount.Value, 2)))
            errors.Add("maxDiscountPercentWithoutApproval", "Informe um percentual de 0 a 100, com até 2 casas.");
        if (quoteDays.HasValue && (quoteDays.Value < 1 || quoteDays.Value > 365))
            errors.Add("quoteValidityDays", "Informe de 1 a 365 dias.");
        if (warrantyDays.HasValue && (warrantyDays.Value < 0 || warrantyDays.Value > 3650))
            errors.Add("defaultWarrantyDays", "Informe de 0 a 3650 dias.");
        errors.ThrowIfAny();

        ParsedSettings updated;
        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            string? existingRaw;
            await using (var lockCmd = tx.CreateCommand("select settings::text from public.company where id = $1 for update"))
            {
                lockCmd.Parameters.AddWithValue(caller.CompanyId);
                var obj = await lockCmd.ExecuteScalarAsync(ct);
                if (obj is null)
                    throw ProblemException.NotFound();
                existingRaw = obj as string;
            }

            var current = ParseSettings(existingRaw);
            updated = new ParsedSettings(
                MaxDiscountPercentWithoutApproval: maxDiscount ?? current.MaxDiscountPercentWithoutApproval,
                QuoteValidityDays: quoteDays.HasValue ? (int)quoteDays.Value : current.QuoteValidityDays,
                DefaultWarrantyDays: warrantyDays.HasValue ? (int)warrantyDays.Value : current.DefaultWarrantyDays,
                AllowNegativeStock: allowNegative ?? current.AllowNegativeStock,
                RequireCashSession: requireCash ?? current.RequireCashSession);

            var storedJson = AuthParitySupport.SerializeJson(ToStorageJson(updated));

            await using (var updCmd = tx.CreateCommand("""
                update public.company
                set settings = $1, updated_at = $2, updated_by = $3
                where id = $4
                """))
            {
                updCmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = storedJson });
                updCmd.Parameters.AddWithValue(tx.Now);
                updCmd.Parameters.AddWithValue(caller.UserId);
                updCmd.Parameters.AddWithValue(caller.CompanyId);
                await updCmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
        }

        return AuthParitySupport.JsonResult(ToResponseJson(updated));
    }

    private static ParsedSettings ParseSettings(string? raw)
    {
        var result = new ParsedSettings(
            DefaultMaxDiscountPercentWithoutApproval,
            DefaultQuoteValidityDays,
            DefaultWarrantyDays,
            DefaultAllowNegativeStock,
            DefaultRequireCashSession);

        if (string.IsNullOrWhiteSpace(raw))
            return result;

        JsonObject? obj;
        try
        {
            obj = JsonNode.Parse(raw) as JsonObject;
        }
        catch (JsonException)
        {
            return result;
        }

        if (obj is null)
            return result;

        if (TryReadDecimal(obj, "maxDiscountPercentWithoutApproval", out var max) && max is >= 0m and <= 100m)
            result = result with { MaxDiscountPercentWithoutApproval = max };
        if (TryReadInt(obj, "quoteValidityDays", out var quote) && quote is >= 1 and <= 365)
            result = result with { QuoteValidityDays = quote };
        if (TryReadInt(obj, "defaultWarrantyDays", out var warranty) && warranty is >= 0 and <= 3650)
            result = result with { DefaultWarrantyDays = warranty };
        if (TryReadBool(obj, "allowNegativeStock", out var allowNeg))
            result = result with { AllowNegativeStock = allowNeg };
        if (TryReadBool(obj, "requireCashSession", out var reqCash))
            result = result with { RequireCashSession = reqCash };

        return result;
    }

    private static bool TryReadDecimal(JsonObject obj, string key, out decimal value)
    {
        value = default;
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue v)
            return false;
        if (v.TryGetValue<decimal>(out var d))
        {
            value = d;
            return true;
        }
        if (v.TryGetValue<string>(out var s) && decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }
        return false;
    }

    private static bool TryReadInt(JsonObject obj, string key, out int value)
    {
        value = default;
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue v)
            return false;
        if (v.TryGetValue<int>(out var i))
        {
            value = i;
            return true;
        }
        if (v.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }
        if (v.TryGetValue<string>(out var s) && int.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }
        return false;
    }

    private static bool TryReadBool(JsonObject obj, string key, out bool value)
    {
        value = default;
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue v)
            return false;
        return v.TryGetValue<bool>(out value);
    }

    private static JsonObject ToStorageJson(ParsedSettings s) => new()
    {
        ["maxDiscountPercentWithoutApproval"] = s.MaxDiscountPercentWithoutApproval.ToString(CultureInfo.InvariantCulture),
        ["quoteValidityDays"] = s.QuoteValidityDays,
        ["defaultWarrantyDays"] = s.DefaultWarrantyDays,
        ["allowNegativeStock"] = s.AllowNegativeStock,
        ["requireCashSession"] = s.RequireCashSession
    };

    private static JsonObject ToResponseJson(ParsedSettings s) => new()
    {
        ["maxDiscountPercentWithoutApproval"] = Math.Round(s.MaxDiscountPercentWithoutApproval, 2, MidpointRounding.ToEven)
            .ToString("F2", CultureInfo.InvariantCulture),
        ["quoteValidityDays"] = s.QuoteValidityDays,
        ["defaultWarrantyDays"] = s.DefaultWarrantyDays,
        ["allowNegativeStock"] = s.AllowNegativeStock,
        ["requireCashSession"] = s.RequireCashSession
    };
}
