using System.Globalization;
using Npgsql;

namespace Decisao.Api.Common.Settings;

/// <summary>
/// The configuration of the API, read from the environment variables of the Go API
/// (docs/02-api.md §4). There are no profiles: dev and tests change only the variables. An
/// invalid value (number, boolean or duration) stops the API, with the name of the variable.
/// </summary>
public sealed class AppSettings
{
    public string DatabaseUrl { get; init; } = "";
    public int DatabaseMaxConnections { get; init; }
    public TimeSpan DatabaseAcquisitionTimeout { get; init; }
    public bool MigrateAtStart { get; init; }

    public string JwtPrivateKeyLocation { get; init; } = "";
    public string JwtPublicKeyLocation { get; init; } = "";
    public string JwtIssuer { get; init; } = "";
    public string JwtAudience { get; init; } = "";
    public long AccessTokenTtlSeconds { get; init; }
    public long RefreshTokenTtlDays { get; init; }
    public long InviteTtlHours { get; init; }
    public long PasswordResetTtlMinutes { get; init; }

    public string WebUrl { get; init; } = "";
    public string AdminUrl { get; init; } = "";

    /// <summary>
    /// EXPO_PUSH_ACCESS_TOKEN: the silent push to the phones (13 §3.4), by the push service of
    /// Expo; without it, off
    /// </summary>
    public string ExpoPushAccessToken { get; init; } = "";

    public string ExpoPushUrl { get; init; } = "";

    /// <summary>SUPPORT_EMAIL: who hears of the support tickets and of the contact form; empty for no one</summary>
    public string SupportEmail { get; init; } = "";
    public bool CorsEnabled { get; init; }
    public bool ExternalLookupsEnabled { get; init; }
    public string BrasilApiUrl { get; init; } = "";
    public string ViaCepUrl { get; init; } = "";
    public string IbgeUrl { get; init; } = "";

    public string MailFrom { get; init; } = "";
    public string SmtpHost { get; init; } = "";
    public int SmtpPort { get; init; }
    public string SmtpUsername { get; init; } = "";
    public string SmtpPassword { get; init; } = "";
    public bool SmtpTls { get; init; }
    public bool MailMock { get; init; }

    public string StorageBackend { get; init; } = "";
    public string S3Bucket { get; init; } = "";
    public string S3PublicBaseUrl { get; init; } = "";
    public string S3Endpoint { get; init; } = "";
    public string S3Region { get; init; } = "";
    public string S3AccessKeyId { get; init; } = "";
    public string S3SecretAccessKey { get; init; } = "";
    public bool S3ForcePathStyle { get; init; }
    public long S3PresignTtlSeconds { get; init; }

    public long MaxUploadBytes { get; init; }
    public long MaxBodyBytes { get; init; }
    public int ImageMaxConcurrent { get; init; }
    public int PasswordHashMaxConcurrent { get; init; }
    public int TenantWriteMaxConcurrent { get; init; }
    public bool JobsEnabled { get; init; }
    public int ReportMaxRows { get; init; }
    public int ReportTimeoutSeconds { get; init; }
    public int ReportMaxConcurrent { get; init; }
    public int TenantInactiveDays { get; init; }
    public bool TenantRetentionEnabled { get; init; }

    public int Port { get; init; }
    public string TlsCertFile { get; init; } = "";
    public string TlsKeyFile { get; init; } = "";
    public string LogLevel { get; init; } = "info";

    /// <summary>Where /metrics is served (METRICS_ADDR, host:port on the internal network); empty: off</summary>
    public string MetricsAddr { get; init; } = "";

    /// <summary>
    /// The PEM of the CA that signs the client certificates (TLS_CLIENT_CA_FILE): with it, a TLS
    /// connection from outside the host must present one (mutual TLS). For the Authenticated
    /// Origin Pulls of Cloudflare: its origin-pull CA, so only Cloudflare reaches the API.
    /// </summary>
    public string TlsClientCaFile { get; init; } = "";

    /// <summary>
    /// The key (32 bytes, base64) that seals the TOTP secrets of the platform accounts
    /// (PLATFORM_TOTP_KEY); empty: derived from the JWT private key, so it stays the same while
    /// that key does
    /// </summary>
    public string PlatformTotpKey { get; init; } = "";

    /// <summary>The days of the free trial of a new company (BILLING_TRIAL_DAYS)</summary>
    public int BillingTrialDays { get; init; }

    /// <summary>
    /// The cobrança (10 §3.4): the invoice is made this many days before the end of the period,
    /// and a company this many days past the due date of an invoice is read only
    /// </summary>
    public int BillingInvoiceDaysBefore { get; init; }

    public int BillingGraceDays { get; init; }

    /// <summary>
    /// Mercado Pago: without the access token and the public key (of the Payment Brick of the
    /// frontend) the payment is off (503 billing_unavailable); the secret checks the signature of
    /// the webhooks; the notification URL, when set, goes in each payment (otherwise the one of
    /// the panel of Mercado Pago)
    /// </summary>
    public string MercadoPagoAccessToken { get; init; } = "";

    public string MercadoPagoPublicKey { get; init; } = "";
    public string MercadoPagoWebhookSecret { get; init; } = "";
    public string MercadoPagoApiUrl { get; init; } = "";
    public string MercadoPagoNotificationUrl { get; init; } = "";

    /// <summary>
    /// The ACBr API, of the NF-e and NFS-e (docs/11 §2): the account of decisao.net. Without the id
    /// and the secret the emission is off (503 fiscal_unavailable)
    /// </summary>
    public string AcbrClientId { get; init; } = "";

    public string AcbrClientSecret { get; init; } = "";
    public string AcbrBaseUrl { get; init; } = "";
    public string AcbrAuthUrl { get; init; } = "";

    /// <summary>
    /// The sign in with Google and with Apple (02 §5.7): the client ids accepted as the audience of
    /// the ID tokens (GOOGLE_CLIENT_IDS: the web, Android and iOS; APPLE_CLIENT_IDS: the bundle id of
    /// the app and the Services ID of the web), separated by commas; without them the provider is
    /// off. The JWKS URLs change only in the tests.
    /// </summary>
    public IReadOnlyList<string> GoogleClientIds { get; init; } = [];

    public IReadOnlyList<string> AppleClientIds { get; init; } = [];
    public string GoogleJwksUrl { get; init; } = "";
    public string AppleJwksUrl { get; init; } = "";

    /// <summary>The responsável técnico of the NF-e (infRespTec), sent when the four are set</summary>
    public string FiscalTechCnpj { get; init; } = "";

    public string FiscalTechContact { get; init; } = "";
    public string FiscalTechEmail { get; init; } = "";
    public string FiscalTechPhone { get; init; } = "";

    /// <summary>Refuses any statement on a company table without tenant_id (tests and dev)</summary>
    public bool TenantSqlCheck { get; init; }

    /// <summary>The values of a variable separated by commas, without the blank ones</summary>
    private static List<string> CommaList(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    public static AppSettings FromEnvironment() => From(Environment.GetEnvironmentVariable);

    public static AppSettings From(Func<string, string?> get)
    {
        string Text(string name, string fallback)
        {
            var v = get(name);
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        long Number(string name, long fallback)
        {
            var text = Text(name, fallback.ToString(CultureInfo.InvariantCulture)).Trim();
            if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                throw new InvalidOperationException($"{name} must be a number");
            }
            return n;
        }

        int AtLeastOne(string name, long fallback) => (int)Math.Max(Number(name, fallback), 1);

        bool Flag(string name, bool fallback) =>
            Text(name, fallback ? "true" : "false").Trim().ToLowerInvariant() switch
            {
                "true" => true,
                "false" => false,
                _ => throw new InvalidOperationException($"{name} must be true or false"),
            };

        var acquisition = ParseDuration(Text("DATABASE_ACQUISITION_TIMEOUT", "5S"))
            ?? throw new InvalidOperationException("DATABASE_ACQUISITION_TIMEOUT must be a duration such as 5S");

        var settings = new AppSettings
        {
            DatabaseUrl = Text("DATABASE_URL", "postgres://decisao:decisao@localhost:5432/decisao"),
            DatabaseMaxConnections = (int)Number("DATABASE_MAX_CONNECTIONS", 20),
            DatabaseAcquisitionTimeout = acquisition,
            MigrateAtStart = Flag("MIGRATE_AT_START", true),
            JwtPrivateKeyLocation = Text("JWT_PRIVATE_KEY_LOCATION", "/run/secrets/jwt-private.pem"),
            JwtPublicKeyLocation = Text("JWT_PUBLIC_KEY_LOCATION", "/run/secrets/jwt-public.pem"),
            JwtIssuer = Text("JWT_ISSUER", "https://decisao.net/issuer"),
            JwtAudience = Text("JWT_AUDIENCE", "decisao-clients"),
            AccessTokenTtlSeconds = Number("JWT_ACCESS_TTL_SECONDS", 900),
            RefreshTokenTtlDays = Number("REFRESH_TOKEN_TTL_DAYS", 30),
            InviteTtlHours = Number("INVITE_TTL_HOURS", 72),
            PasswordResetTtlMinutes = Number("PASSWORD_RESET_TTL_MINUTES", 30),
            WebUrl = Text("WEB_URL", "http://localhost:5174"),
            AdminUrl = Text("ADMIN_URL", "http://localhost:5173"),
            SupportEmail = Text("SUPPORT_EMAIL", ""),
            ExpoPushAccessToken = Text("EXPO_PUSH_ACCESS_TOKEN", "").Trim(),
            ExpoPushUrl = Text("EXPO_PUSH_URL", "https://exp.host/--/api/v2/push/send"),
            CorsEnabled = Flag("CORS_ENABLED", false),
            ExternalLookupsEnabled = Flag("EXTERNAL_LOOKUPS_ENABLED", true),
            BrasilApiUrl = Text("BRASILAPI_URL", "https://brasilapi.com.br/api"),
            ViaCepUrl = Text("VIACEP_URL", "https://viacep.com.br"),
            IbgeUrl = Text("IBGE_URL", "https://servicodados.ibge.gov.br"),
            MailFrom = Text("MAIL_FROM", "decisao.net <nao-responda@decisao.net>"),
            SmtpHost = Text("SMTP_HOST", "localhost"),
            SmtpPort = (int)Number("SMTP_PORT", 1025),
            SmtpUsername = get("SMTP_USERNAME") ?? "",
            SmtpPassword = get("SMTP_PASSWORD") ?? "",
            SmtpTls = Flag("SMTP_TLS", false),
            MailMock = Flag("MAIL_MOCK", false),
            StorageBackend = Text("STORAGE_BACKEND", "s3"),
            S3Bucket = Text("S3_BUCKET", "erp-files"),
            S3PublicBaseUrl = (get("S3_PUBLIC_BASE_URL") ?? "").TrimEnd('/'),
            S3Endpoint = Text("S3_ENDPOINT", "http://localhost:9000"),
            S3Region = Text("S3_REGION", "us-east-1"),
            S3AccessKeyId = Text("S3_ACCESS_KEY_ID", get("AWS_ACCESS_KEY_ID") ?? ""),
            S3SecretAccessKey = Text("S3_SECRET_ACCESS_KEY", get("AWS_SECRET_ACCESS_KEY") ?? ""),
            S3ForcePathStyle = Flag("S3_FORCE_PATH_STYLE", true),
            S3PresignTtlSeconds = Number("S3_PRESIGN_TTL_SECONDS", 3600),
            MaxUploadBytes = Number("MAX_UPLOAD_BYTES", 10_485_760),
            MaxBodyBytes = Number("MAX_BODY_BYTES", 11_534_336),
            ImageMaxConcurrent = AtLeastOne("IMAGE_MAX_CONCURRENT", 4),
            PasswordHashMaxConcurrent = AtLeastOne("PASSWORD_HASH_MAX_CONCURRENT", 4),
            TenantWriteMaxConcurrent = AtLeastOne("TENANT_WRITE_MAX_CONCURRENT", 4),
            JobsEnabled = Flag("JOBS_ENABLED", true),
            ReportMaxRows = AtLeastOne("REPORT_MAX_ROWS", 20_000),
            ReportTimeoutSeconds = AtLeastOne("REPORT_TIMEOUT_SECONDS", 60),
            ReportMaxConcurrent = AtLeastOne("REPORT_MAX_CONCURRENT", 4),
            TenantInactiveDays = AtLeastOne("TENANT_INACTIVE_DAYS", 90),
            TenantRetentionEnabled = Flag("TENANT_RETENTION_ENABLED", true),
            Port = (int)Number("PORT", 8080),
            TlsCertFile = (get("TLS_CERT_FILE") ?? "").Trim(),
            TlsKeyFile = (get("TLS_KEY_FILE") ?? "").Trim(),
            LogLevel = Text("LOG_LEVEL", "info").Trim().ToLowerInvariant(),
            MetricsAddr = (get("METRICS_ADDR") ?? "").Trim(),
            TenantSqlCheck = Flag("TENANT_SQL_CHECK", false),
            TlsClientCaFile = (get("TLS_CLIENT_CA_FILE") ?? "").Trim(),
            PlatformTotpKey = (get("PLATFORM_TOTP_KEY") ?? "").Trim(),
            BillingTrialDays = AtLeastOne("BILLING_TRIAL_DAYS", 14),
            BillingInvoiceDaysBefore = AtLeastOne("BILLING_INVOICE_DAYS_BEFORE", 5),
            BillingGraceDays = AtLeastOne("BILLING_GRACE_DAYS", 7),
            MercadoPagoAccessToken = (get("MERCADOPAGO_ACCESS_TOKEN") ?? "").Trim(),
            MercadoPagoPublicKey = (get("MERCADOPAGO_PUBLIC_KEY") ?? "").Trim(),
            MercadoPagoWebhookSecret = (get("MERCADOPAGO_WEBHOOK_SECRET") ?? "").Trim(),
            MercadoPagoApiUrl = Text("MERCADOPAGO_API_URL", "https://api.mercadopago.com").TrimEnd('/'),
            MercadoPagoNotificationUrl = (get("MERCADOPAGO_NOTIFICATION_URL") ?? "").Trim(),
            AcbrClientId = (get("ACBR_CLIENT_ID") ?? "").Trim(),
            AcbrClientSecret = (get("ACBR_CLIENT_SECRET") ?? "").Trim(),
            AcbrBaseUrl = Text("ACBR_BASE_URL", "https://prod.acbr.api.br").TrimEnd('/'),
            AcbrAuthUrl = Text("ACBR_AUTH_URL", "https://auth.acbr.api.br/realms/ACBrAPI/protocol/openid-connect/token"),
            GoogleClientIds = CommaList(get("GOOGLE_CLIENT_IDS")),
            AppleClientIds = CommaList(get("APPLE_CLIENT_IDS")),
            GoogleJwksUrl = Text("GOOGLE_JWKS_URL", "https://www.googleapis.com/oauth2/v3/certs"),
            AppleJwksUrl = Text("APPLE_JWKS_URL", "https://appleid.apple.com/auth/keys"),
            FiscalTechCnpj = (get("FISCAL_TECH_CNPJ") ?? "").Trim(),
            FiscalTechContact = (get("FISCAL_TECH_CONTACT") ?? "").Trim(),
            FiscalTechEmail = (get("FISCAL_TECH_EMAIL") ?? "").Trim(),
            FiscalTechPhone = (get("FISCAL_TECH_PHONE") ?? "").Trim(),
        };
        if ((settings.TlsCertFile.Length == 0) != (settings.TlsKeyFile.Length == 0))
        {
            throw new InvalidOperationException(
                "TLS_CERT_FILE and TLS_KEY_FILE go together: set both for HTTPS, or neither");
        }
        if (settings.TlsClientCaFile.Length > 0 && settings.TlsCertFile.Length == 0)
        {
            throw new InvalidOperationException(
                "TLS_CLIENT_CA_FILE needs TLS_CERT_FILE and TLS_KEY_FILE: client certificates are asked by the TLS of the API");
        }
        if (settings.TenantInactiveDays < 15)
        {
            throw new InvalidOperationException(
                "TENANT_INACTIVE_DAYS must be at least 15 (the warnings go 14 and 7 days before)");
        }
        return settings;
    }

    /// <summary>A duration as 5S, 500MS, 2M or 1H (seconds without a unit)</summary>
    public static TimeSpan? ParseDuration(string text)
    {
        var upper = text.Trim().ToUpperInvariant();
        var unit = TimeSpan.FromSeconds(1);
        if (upper.EndsWith("MS", StringComparison.Ordinal))
        {
            (upper, unit) = (upper[..^2], TimeSpan.FromMilliseconds(1));
        }
        else if (upper.EndsWith('S'))
        {
            upper = upper[..^1];
        }
        else if (upper.EndsWith('M'))
        {
            (upper, unit) = (upper[..^1], TimeSpan.FromMinutes(1));
        }
        else if (upper.EndsWith('H'))
        {
            (upper, unit) = (upper[..^1], TimeSpan.FromHours(1));
        }
        if (!double.TryParse(upper.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return null;
        }
        return unit * value;
    }

    /// <summary>
    /// The Npgsql connection string of DATABASE_URL, given as a postgres:// URL or as
    /// Host=...;Port=...;Database=...;Username=...;Password=..., with the pool of the settings
    /// </summary>
    public string ConnectionString()
    {
        var url = DatabaseUrl.Trim();
        var builder = new NpgsqlConnectionStringBuilder();
        if (url.StartsWith("postgres://", StringComparison.Ordinal) || url.StartsWith("postgresql://", StringComparison.Ordinal))
        {
            var uri = new Uri(url);
            builder.Host = uri.Host;
            builder.Port = uri.Port > 0 ? uri.Port : 5432;
            builder.Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
            var user = uri.UserInfo.Split(':', 2);
            builder.Username = Uri.UnescapeDataString(user[0]);
            if (user.Length > 1)
            {
                builder.Password = Uri.UnescapeDataString(user[1]);
            }
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) && kv.Length == 2
                    && Enum.TryParse<SslMode>(kv[1].Replace("-", ""), true, out var mode))
                {
                    builder.SslMode = mode;
                }
            }
        }
        else
        {
            builder.ConnectionString = url;
        }
        builder.MaxPoolSize = Math.Max(DatabaseMaxConnections, 1);
        builder.Timeout = Math.Max((int)Math.Ceiling(DatabaseAcquisitionTimeout.TotalSeconds), 1);
        // Npgsql prepares the repeated statements by itself, as pgx does
        builder.MaxAutoPrepare = 256;
        builder.AutoPrepareMinUsages = 2;
        // No DISCARD/RESET round trip each time a connection goes back to the pool (it was one
        // per query of a request). Nothing here sets session state that outlives its use: the
        // session advisory locks of the jobs are released in a finally, the others are of the
        // transaction, and LISTEN runs on a connection of its own. Code that starts to SET
        // something on a pooled connection must undo it itself
        builder.NoResetOnClose = true;
        return builder.ConnectionString;
    }
}
