using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    [GeneratedRegex("^[0-9]{1,30}$")]
    private static partial Regex PaymentIdRegex();

    [GeneratedRegex("^[a-z_]{2,30}$")]
    private static partial Regex PaymentMethodRegex();

    [GeneratedRegex("^[A-Za-z0-9_-]{8,200}$")]
    private static partial Regex CardTokenRegex();

    [GeneratedRegex("^[0-9]{11}$|^[0-9]{14}$")]
    private static partial Regex DocumentRegex();

    private sealed record MpPaymentRequest(
        string PaymentMethodId,
        string Token,
        string IssuerId,
        string Email,
        string DocumentType,
        string DocumentNumber);

    private static MpPaymentRequest ParseAndValidatePaymentRequest(JsonObject body, string callerEmail)
    {
        var errors = new ValidationErrors();
        var method = string.Empty;
        var token = string.Empty;
        var issuer = string.Empty;
        var email = callerEmail;
        var documentType = string.Empty;
        var documentNumber = string.Empty;

        var rawMethod = GetString(body, "paymentMethodId");
        if (rawMethod is null || !PaymentMethodRegex().IsMatch(rawMethod))
            errors.Add("paymentMethodId", "deve ser pix ou a bandeira do cartão");
        else
            method = rawMethod;

        if (method != "pix" && method.Length > 0)
        {
            var rawToken = GetString(body, "token");
            if (rawToken is null || !CardTokenRegex().IsMatch(rawToken))
                errors.Add("token", "deve ser o token do cartão");
            else
                token = rawToken;

            var rawIssuer = GetString(body, "issuerId");
            if (!string.IsNullOrEmpty(rawIssuer))
            {
                if (!PaymentIdRegex().IsMatch(rawIssuer))
                    errors.Add("issuerId", "deve ser um número");
                issuer = rawIssuer;
            }
        }

        if (body.TryGetPropertyValue("payer", out var payerNode) && payerNode is JsonObject payerObj)
        {
            var rawEmail = GetString(payerObj, "email");
            if (!string.IsNullOrEmpty(rawEmail))
            {
                if (!rawEmail.Contains('@') || rawEmail.Length > 254)
                    errors.Add("payer.email", "deve ser um e-mail");
                email = rawEmail.Trim();
            }

            if (payerObj.TryGetPropertyValue("identification", out var idNode) && idNode is JsonObject idObj)
            {
                var rawNumber = GetString(idObj, "number");
                if (!string.IsNullOrEmpty(rawNumber))
                {
                    var digits = new string(rawNumber.Where(char.IsAsciiDigit).ToArray());
                    if (!DocumentRegex().IsMatch(digits))
                        errors.Add("payer.identification.number", "deve ser um CPF ou um CNPJ");
                    documentType = digits.Length == 14 ? "CNPJ" : "CPF";
                    documentNumber = digits;
                }
            }
        }

        errors.ThrowIfAny();
        return new MpPaymentRequest(method, token, issuer, email, documentType, documentNumber);
    }
}
