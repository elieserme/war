using System.Globalization;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Xunit;

namespace Decisao.Core.Api.Tests;

public sealed class ParityTests
{
    [Fact]
    public void Totp_Generates_And_Verifies_Within_Skew_Window()
    {
        var secret = TotpHelper.GenerateSecretBase32();
        Assert.True(TotpHelper.TryDecodeBase32(secret, out var key));
        Assert.Equal(20, key.Length);

        var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        var step = now.ToUnixTimeSeconds() / TotpHelper.StepSeconds;
        var currentCode = TotpHelper.ComputeTotp(key, step);
        var prevCode = TotpHelper.ComputeTotp(key, step - 1);
        var oldCode = TotpHelper.ComputeTotp(key, step - 3);

        Assert.Equal(6, currentCode.Length);
        Assert.True(TotpHelper.VerifyCode(secret, currentCode, now));
        Assert.True(TotpHelper.VerifyCode(secret, prevCode, now));
        Assert.False(TotpHelper.VerifyCode(secret, oldCode, now));
        Assert.StartsWith("otpauth://totp/", TotpHelper.BuildOtpAuthUri("decisao.net", "user@example.com", secret));
    }

    [Fact]
    public void Totp_RecoveryCodes_Generate_And_Hash_Deterministically()
    {
        var (plain, hashed) = TotpHelper.GenerateRecoveryCodes();
        Assert.Equal(TotpHelper.RecoveryCodeCount, plain.Length);
        Assert.Equal(TotpHelper.RecoveryCodeCount, hashed.Length);
        for (var i = 0; i < plain.Length; i++)
        {
            Assert.Equal(9, plain[i].Length);
            Assert.Equal('-', plain[i][4]);
            Assert.Equal(hashed[i], TotpHelper.HashRecoveryCode(plain[i].ToLowerInvariant()));
        }
    }

    [Fact]
    public void ReportsCatalog_Has_Full_Backend_Parity_Set()
    {
        var ids = ReportsEndpoints.Catalog.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        string[] required =
        [
            "price-list", "stock-position", "stock-valuation", "stock-movements", "low-stock",
            "inventory-count-sheet", "abc-curve", "sales", "sales-orders", "commissions",
            "service-orders", "financial-titles", "cash-flow", "dre", "aging", "cash-session"
        ];
        foreach (var id in required)
            Assert.Contains(id, ids);
    }

    [Fact]
    public void AppSettings_Npgsql_Enables_NoResetOnClose()
    {
        var settings = AppSettings.FromLookup(k => k switch
        {
            "DATABASE_URL" => "postgres://user:pass@localhost:5432/testdb",
            "LOG_LEVEL" => "WARN",
            "METRICS_ADDR" => "127.0.0.1:9090",
            _ => null
        });

        Assert.Equal("warn", settings.LogLevel);
        Assert.Equal("127.0.0.1:9090", settings.MetricsAddr);
        Assert.Contains("No Reset On Close=True", settings.BuildNpgsqlConnectionString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DurationBucketsIncludeBoundariesAndOverflow()
    {
        var metrics = new CoreMetrics();
        foreach (var ms in new[] { 5, 6, 10000, 10001 })
            metrics.Observe("GET", "/test", 200, TimeSpan.FromMilliseconds(ms));
        var text = metrics.FormatPrometheus();
        const string prefix = "http_request_duration_seconds_bucket{method=\"GET\",route=\"/test\",le=";
        Assert.Contains(prefix + "\"0.005\"} 1\n", text);
        Assert.Contains(prefix + "\"0.01\"} 2\n", text);
        Assert.Contains(prefix + "\"10\"} 3\n", text);
        Assert.Contains(prefix + "\"+Inf\"} 4\n", text);
        Assert.Contains("http_request_duration_seconds_count{method=\"GET\",route=\"/test\"} 4\n", text);
    }

    [Fact]
    public void CoreMetrics_Formats_Prometheus_Text()
    {
        CoreMetrics.Process.Observe("GET", "/v1/products", 200, TimeSpan.FromMilliseconds(4.2));
        var text = CoreMetrics.Process.FormatPrometheus();
        Assert.Contains("http_requests_total", text);
        Assert.Contains("http_request_duration_seconds_bucket", text);
        Assert.Contains("process_working_set_bytes", text);
    }
}
