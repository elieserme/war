using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>Connects queued messages to the configured mail transport and fiscal recipient settings.</summary>
internal sealed class MailWorker(IServiceScopeFactory scopes, MailQueue queue, FiscalAlertSettings alerts, IConfiguration config, ILogger<MailWorker> log) : BackgroundService
{
    /// <summary>Requires a configured mail delivery setting.</summary>
    private string Required(string name) => config["Mail:" + name] is string value && !string.IsNullOrWhiteSpace(value)
        ? value : throw new InvalidOperationException($"Missing Mail:{name}");

    /// <summary>Polls the mail queue until cancellation.</summary>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var protector = DataProtectionProvider.Create(new DirectoryInfo(Required("KeyDirectory")))
            .CreateProtector(MailMessageData.Purpose);
        var web = new Uri(Required("WebUrl"));
        if (web.Scheme != "https" && !web.IsLoopback) throw new InvalidOperationException("HTTPS required.");
        var host = Required("Host");
        var from = Required("From");
        var credentials = new NetworkCredential(Required("User"), Required("Password"));
        // Delivers a prepared message through the configured mail transport.
        async Task Deliver(string payload, CancellationToken token)
        {
            var m = JsonSerializer.Deserialize<MailMessageData>(protector.Unprotect(payload))!;
            using var smtp = new SmtpClient(host, config.GetValue("Mail:Port", 587))
                { EnableSsl = true, Credentials = credentials };
            if (m.Template=="fiscal_alert" && m.Alert!=null)
            {
                var target=alerts.Targets.SingleOrDefault(t=>t.TenantId==m.Alert.TenantId &&
                    t.CompanyId==m.Alert.CompanyId && t.StoreId==m.Alert.StoreId);
                if (target==null) throw new InvalidOperationException("Alert destination disabled.");
                using var scope=scopes.CreateScope();
                var scanner=new FiscalNotifications(scope.ServiceProvider.GetRequiredService<CompanySession>(),TimeProvider.System);
                using var notice=await scanner.Prepare(target,alerts.WorkerId,m.Alert,m.Recipient,from,token);
                if (notice==null) throw new SuppressedFiscalAlert();
                await smtp.SendMailAsync(notice,token);
                return;
            }
            if (m.Template=="restricted_nfse")
            {
                if (!config.GetValue<bool>("Mail:EnableRestrictedNfse") || m.Invoice==null)
                    throw new InvalidOperationException("Restricted mail disabled.");
                using var invoice=m.Invoice.Compose(from,m.Recipient,config["Mail:RestrictedRecipient"]);
                await smtp.SendMailAsync(invoice,token);
                return;
            }
            var (subject, text) = m.Template switch
            {
                "invite" => ("Convite para o decisao.net", $"Aceite seu convite em {new Uri(web, "/auth/accept-invite?token=" + m.Token)}"),
                "reset" => ("Redefinição de senha", $"Para escolher uma nova senha, acesse {new Uri(web, "/auth/change-password?token=" + m.Token)}"),
                "changed" => ("Senha alterada", "Sua senha foi alterada. Se não reconhece a alteração, entre em contato com o suporte."),
                "welcome" => ("Boas-vindas ao decisao.net", "Seu cadastro foi concluído."),
                _ => throw new InvalidOperationException("Unknown template.")
            };
            using var message = new MailMessage(from, m.Recipient, subject, text);
            await smtp.SendMailAsync(message, token);
        }

        while (!ct.IsCancellationRequested)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (await queue.Dispatch(Deliver, ct))
                {
                    log.LogInformation("Processed mail job in {ElapsedMs} ms",
                        System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    continue;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Mail dispatch failed ({Type}) after {ElapsedMs} ms", e.GetType().Name,
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            await Task.Delay(2000, ct);
        }
    }
}
