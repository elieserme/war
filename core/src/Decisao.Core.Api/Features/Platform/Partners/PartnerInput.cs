using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private sealed record PartnerInput(
        string Kind,
        string Name,
        string? Document,
        string? Email,
        string? Phone,
        string? ReferralCode,
        decimal CommissionPercent,
        int? CommissionMonths,
        string? PixKey,
        string Status,
        string? Notes);

    private static PartnerInput ParseAndValidatePartner(JsonObject body)
    {
        var errors = new ValidationErrors();
        var kind = PlatformShared.GetString(body, "kind") ?? "other";
        var status = PlatformShared.GetString(body, "status") ?? "active";
        var name = PlatformShared.GetString(body, "name");
        var email = PlatformShared.BlankNull(PlatformShared.GetString(body, "email"));
        var pixKey = PlatformShared.BlankNull(PlatformShared.GetString(body, "pixKey"));
        var notes = PlatformShared.BlankNull(PlatformShared.GetString(body, "notes"));
        var doc = PlatformShared.BlankNull(PlatformShared.GetString(body, "document"));
        var phone = PlatformShared.BlankNull(PlatformShared.GetString(body, "phone"));
        var referral = PlatformShared.BlankNull(PlatformShared.GetString(body, "referralCode"));

        if (kind is not ("consultant" or "accountant" or "other"))
            errors.Add("kind", "deve corresponder a \"consultant|accountant|other\"");
        if (status is not ("active" or "inactive"))
            errors.Add("status", "deve corresponder a \"active|inactive\"");

        PlatformShared.CheckText(errors, "name", name, 255);

        if (email is not null)
        {
            if (!DocumentValidator.IsValidEmail(email))
                errors.Add("email", "deve ser um endereço de e-mail bem formado");
            else if (email.Length > 255)
                errors.Add("email", "tamanho deve ser entre 0 e 255");
            else
                email = DocumentValidator.NormalizeEmail(email);
        }

        if (pixKey is { Length: > 255 })
            errors.Add("pixKey", "tamanho deve ser entre 0 e 255");
        if (notes is { Length: > 2000 })
            errors.Add("notes", "tamanho deve ser entre 0 e 2000");

        if (doc is not null)
        {
            var normalized = DocumentValidator.NormalizeCnpj(doc);
            if (!(normalized.Length == 11 && DocumentValidator.IsValidCpf(normalized)) &&
                !(normalized.Length == 14 && DocumentValidator.IsValidCnpj(normalized)))
            {
                errors.Add("document", "CPF ou CNPJ inválido.");
            }
            doc = normalized;
        }

        if (phone is not null)
        {
            var digits = DocumentValidator.DigitsOnly(phone);
            if (digits.Length is < 10 or > 13)
                errors.Add("phone", "Telefone com DDD.");
            phone = digits;
        }

        if (referral is not null)
        {
            referral = referral.Trim().ToUpperInvariant();
            if (!ReferralCodeRegex().IsMatch(referral))
                errors.Add("referralCode", "De 3 a 30 letras, números ou hífens.");
        }

        if (!PlatformShared.TryGetDecimal(body, "commissionPercent", out var pct))
            errors.Add("commissionPercent", "Valor inválido.");
        else
        {
            pct ??= 0m;
            if (pct is < 0m or > 100m)
                errors.Add("commissionPercent", "De 0 a 100.");
            else if (pct != Math.Round(pct.Value, 2))
                errors.Add("commissionPercent", "no máximo 2 casas decimais");
        }

        if (!PlatformShared.TryGetInt(body, "commissionMonths", out var months))
            errors.Add("commissionMonths", "Valor inválido.");
        else if (months is < 1 or > 120)
            errors.Add("commissionMonths", "De 1 a 120 meses, ou vazio (sempre).");

        errors.ThrowIfAny();
        return new PartnerInput(kind, name!.Trim(), doc, email, phone, referral, pct!.Value, months, pixKey, status, notes);
    }
}
