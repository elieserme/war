namespace Decisao.Core.Api.Infrastructure.Configuration;

/// <summary>
/// Environment-driven configuration matching api/internal/core/settings.go,
/// replacing ACBr HTTP API variables with local fiscal engine + FiscalWorker settings.
/// </summary>
public sealed class AppSettings
{
    public string DatabaseUrl { get; init; } = "postgres://decisao:decisao@localhost:5432/decisao";
    public string SyncGeneration { get; init; } = string.Empty;
    public int DatabaseMaxConnections { get; init; } = 20;
    public TimeSpan DatabaseAcquisitionTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public string JwtPrivateKeyLocation { get; init; } = "/run/secrets/jwt-private.pem";
    public string JwtPublicKeyLocation { get; init; } = "/run/secrets/jwt-public.pem";
    public string JwtIssuer { get; init; } = "https://decisao.net/issuer";
    public string JwtAudience { get; init; } = "decisao-clients";
    public long AccessTokenTtlSeconds { get; init; } = 900;
    public long RefreshTokenTtlDays { get; init; } = 30;
    public long InviteTtlHours { get; init; } = 72;
    public long PasswordResetTtlMinutes { get; init; } = 30;

    public string WebUrl { get; init; } = "http://localhost:5174";
    public string AdminUrl { get; init; } = "http://localhost:5173";
    public string WebsiteUrl { get; init; } = "http://localhost:1313";
    public bool CorsEnabled { get; init; }

    public long MaxUploadBytes { get; init; } = 10_485_760;
    public long MaxBodyBytes { get; init; } = 11_534_336;
    public int PasswordHashMaxConcurrent { get; init; } = 4;
    public int TenantWriteMaxConcurrent { get; init; } = 4;
    public bool JobsEnabled { get; init; } = true;

    public int TenantInactiveDays { get; init; } = 90;
    public bool TenantRetentionEnabled { get; init; } = true;

    public int Port { get; init; } = 8080;
    public string LogLevel { get; init; } = "info";
    public string MetricsAddr { get; init; } = string.Empty;
    public string TlsCertFile { get; init; } = string.Empty;
    public string TlsKeyFile { get; init; } = string.Empty;
    public string TlsClientCaFile { get; init; } = string.Empty;

    public string PlatformTotpKey { get; init; } = string.Empty;
    public int BillingTrialDays { get; init; } = 14;
    public int BillingInvoiceDaysBefore { get; init; } = 5;
    public int BillingGraceDays { get; init; } = 7;

    // Mail (SMTP or mock)
    public bool MailMock { get; init; } = true;
    public string MailFrom { get; init; } = "decisao.net <nao-responda@decisao.net>";
    public string SupportEmail { get; init; } = string.Empty;
    public string SmtpHost { get; init; } = string.Empty;
    public int SmtpPort { get; init; } = 587;
    public string SmtpUsername { get; init; } = string.Empty;
    public string SmtpPassword { get; init; } = string.Empty;
    public bool SmtpTls { get; init; } = true;

    // Mercado Pago + Expo Push + Social OAuth
    public string MercadoPagoAccessToken { get; init; } = string.Empty;
    public string MercadoPagoPublicKey { get; init; } = string.Empty;
    public string MercadoPagoWebhookSecret { get; init; } = string.Empty;
    public string MercadoPagoNotificationUrl { get; init; } = string.Empty;
    public string MercadoPagoApiUrl { get; init; } = "https://api.mercadopago.com";
    public string ExpoPushAccessToken { get; init; } = string.Empty;
    public string ExpoPushApiUrl { get; init; } = "https://exp.host/--/api/v2/push/send";
    public string GoogleClientId { get; init; } = string.Empty;
    public string AppleClientId { get; init; } = string.Empty;
    public string[] GoogleClientIds { get; init; } = [];
    public string[] AppleClientIds { get; init; } = [];
    public string GoogleJwksUrl { get; init; } = "https://www.googleapis.com/oauth2/v3/certs";
    public string AppleJwksUrl { get; init; } = "https://appleid.apple.com/auth/keys";

    // External lookups + SQL tenant guard
    public bool ExternalLookupsEnabled { get; init; } = true;
    public string BrasilApiUrl { get; init; } = "https://brasilapi.com.br/api";
    public string ViaCepUrl { get; init; } = "https://viacep.com.br";
    public string IbgeUrl { get; init; } = "https://servicodados.ibge.gov.br";
    public bool TenantSqlCheck { get; init; }

    // Local Fiscal Worker (JIT isolated process for NF-e / NFC-e via Unimake.DFe)
    public string FiscalWorkerUrl { get; init; } = "http://127.0.0.1:8085";
    public string FiscalWorkerSecret { get; init; } = string.Empty;
    public string FiscalA1Key { get; init; } = string.Empty;
    public string FiscalA1RootsFile { get; init; } = string.Empty;
    public string FiscalSchemasPath { get; init; } = "schemas";

    public string FiscalTechCnpj { get; init; } = string.Empty;
    public string FiscalTechContact { get; init; } = string.Empty;
    public string FiscalTechEmail { get; init; } = string.Empty;
    public string FiscalTechPhone { get; init; } = string.Empty;

    // Storage (memory or S3-compatible via pure SigV4 HttpClient)
    public string StorageBackend { get; init; } = "memory";
    public string S3Bucket { get; init; } = "erp-files";
    public string S3PublicBaseUrl { get; init; } = string.Empty;
    public string S3Endpoint { get; init; } = "http://localhost:9000";
    public string S3Region { get; init; } = "us-east-1";
    public string S3AccessKeyId { get; init; } = string.Empty;
    public string S3SecretAccessKey { get; init; } = string.Empty;
    public bool S3ForcePathStyle { get; init; } = true;
    public long S3PresignTtlSeconds { get; init; } = 3600;

    public static AppSettings FromEnvironment() => FromLookup(Environment.GetEnvironmentVariable);

    public static AppSettings FromLookup(Func<string, string?> get)
    {
        string Text(string key, string fallback)
        {
            var value = get(key);
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        long Number(string key, long fallback)
        {
            var raw = Text(key, fallback.ToString(System.Globalization.CultureInfo.InvariantCulture)).Trim();
            if (!long.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                throw new InvalidOperationException($"{key} must be a number");
            return parsed;
        }

        int AtLeastOne(string key, long fallback) => (int)Math.Max(Number(key, fallback), 1);

        bool Flag(string key, bool fallback)
        {
            var raw = Text(key, fallback ? "true" : "false").Trim().ToLowerInvariant();
            return raw switch
            {
                "true" => true,
                "false" => false,
                _ => throw new InvalidOperationException($"{key} must be true or false")
            };
        }

        var acqRaw = Text("DATABASE_ACQUISITION_TIMEOUT", "5S").Trim();
        var acqTimeout = ParseDuration(acqRaw);

        var settings = new AppSettings
        {
            SyncGeneration = Text("SYNC_GENERATION", "").Trim(),
            DatabaseUrl = Text("DATABASE_URL", "postgres://decisao:decisao@localhost:5432/decisao"),
            DatabaseMaxConnections = (int)Number("DATABASE_MAX_CONNECTIONS", 20),
            DatabaseAcquisitionTimeout = acqTimeout,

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
            WebsiteUrl = Text("WEBSITE_URL", "http://localhost:1313"),
            CorsEnabled = Flag("CORS_ENABLED", false),

            MaxUploadBytes = Number("MAX_UPLOAD_BYTES", 10_485_760),
            MaxBodyBytes = Number("MAX_BODY_BYTES", 11_534_336),
            PasswordHashMaxConcurrent = AtLeastOne("PASSWORD_HASH_MAX_CONCURRENT", 4),
            TenantWriteMaxConcurrent = AtLeastOne("TENANT_WRITE_MAX_CONCURRENT", 4),
            JobsEnabled = Flag("JOBS_ENABLED", true),

            TenantInactiveDays = AtLeastOne("TENANT_INACTIVE_DAYS", 90),
            TenantRetentionEnabled = Flag("TENANT_RETENTION_ENABLED", true),

            Port = (int)Number("PORT", 8080),
            LogLevel = Text("LOG_LEVEL", "info").Trim().ToLowerInvariant(),
            MetricsAddr = (get("METRICS_ADDR") ?? string.Empty).Trim(),
            TlsCertFile = (get("TLS_CERT_FILE") ?? string.Empty).Trim(),
            TlsKeyFile = (get("TLS_KEY_FILE") ?? string.Empty).Trim(),
            TlsClientCaFile = (get("TLS_CLIENT_CA_FILE") ?? string.Empty).Trim(),

            PlatformTotpKey = (get("PLATFORM_TOTP_KEY") ?? string.Empty).Trim(),
            BillingTrialDays = AtLeastOne("BILLING_TRIAL_DAYS", 14),
            BillingInvoiceDaysBefore = AtLeastOne("BILLING_INVOICE_DAYS_BEFORE", 5),
            BillingGraceDays = AtLeastOne("BILLING_GRACE_DAYS", 7),

            MailMock = Flag("MAIL_MOCK", true),
            MailFrom = Text("MAIL_FROM", "decisao.net <nao-responda@decisao.net>"),
            SupportEmail = (get("SUPPORT_EMAIL") ?? string.Empty).Trim(),
            SmtpHost = (get("SMTP_HOST") ?? string.Empty).Trim(),
            SmtpPort = (int)Number("SMTP_PORT", 587),
            SmtpUsername = (get("SMTP_USERNAME") ?? string.Empty).Trim(),
            SmtpPassword = get("SMTP_PASSWORD") ?? string.Empty,
            SmtpTls = Flag("SMTP_TLS", true),

            MercadoPagoAccessToken = (get("MERCADOPAGO_ACCESS_TOKEN") ?? string.Empty).Trim(),
            MercadoPagoPublicKey = (get("MERCADOPAGO_PUBLIC_KEY") ?? string.Empty).Trim(),
            MercadoPagoWebhookSecret = (get("MERCADOPAGO_WEBHOOK_SECRET") ?? string.Empty).Trim(),
            MercadoPagoNotificationUrl = (get("MERCADOPAGO_NOTIFICATION_URL") ?? string.Empty).Trim(),
            MercadoPagoApiUrl = Text("MERCADOPAGO_API_URL", "https://api.mercadopago.com").TrimEnd('/'),
            ExpoPushAccessToken = (get("EXPO_PUSH_ACCESS_TOKEN") ?? string.Empty).Trim(),
            ExpoPushApiUrl = Text("EXPO_PUSH_API_URL", "https://exp.host/--/api/v2/push/send").TrimEnd('/'),
            GoogleClientId = (get("GOOGLE_CLIENT_IDS") ?? get("GOOGLE_CLIENT_ID") ?? string.Empty).Trim(),
            AppleClientId = (get("APPLE_CLIENT_IDS") ?? get("APPLE_CLIENT_ID") ?? string.Empty).Trim(),
            GoogleClientIds = ParseCsv(get("GOOGLE_CLIENT_IDS") ?? get("GOOGLE_CLIENT_ID")),
            AppleClientIds = ParseCsv(get("APPLE_CLIENT_IDS") ?? get("APPLE_CLIENT_ID")),
            GoogleJwksUrl = Text("GOOGLE_JWKS_URL", "https://www.googleapis.com/oauth2/v3/certs").Trim(),
            AppleJwksUrl = Text("APPLE_JWKS_URL", "https://appleid.apple.com/auth/keys").Trim(),

            ExternalLookupsEnabled = Flag("EXTERNAL_LOOKUPS_ENABLED", true),
            BrasilApiUrl = Text("BRASILAPI_URL", "https://brasilapi.com.br/api").TrimEnd('/'),
            ViaCepUrl = Text("VIACEP_URL", "https://viacep.com.br").TrimEnd('/'),
            IbgeUrl = Text("IBGE_URL", "https://servicodados.ibge.gov.br").TrimEnd('/'),
            TenantSqlCheck = Flag("TENANT_SQL_CHECK", false),

            FiscalWorkerUrl = Text("FISCAL_WORKER_URL", "http://127.0.0.1:8085").TrimEnd('/'),
            FiscalWorkerSecret = (get("FISCAL_WORKER_SECRET") ?? string.Empty).Trim(),
            FiscalA1Key = (get("FISCAL_A1_KEY") ?? string.Empty).Trim(),
            FiscalA1RootsFile = (get("FISCAL_A1_ROOTS_FILE") ?? string.Empty).Trim(),
            FiscalSchemasPath = Text("FISCAL_SCHEMAS_PATH", "schemas"),

            FiscalTechCnpj = (get("FISCAL_TECH_CNPJ") ?? string.Empty).Trim(),
            FiscalTechContact = (get("FISCAL_TECH_CONTACT") ?? string.Empty).Trim(),
            FiscalTechEmail = (get("FISCAL_TECH_EMAIL") ?? string.Empty).Trim(),
            FiscalTechPhone = (get("FISCAL_TECH_PHONE") ?? string.Empty).Trim(),

            StorageBackend = Text("STORAGE_BACKEND", "memory").Trim().ToLowerInvariant(),
            S3Bucket = Text("S3_BUCKET", "erp-files"),
            S3PublicBaseUrl = (get("S3_PUBLIC_BASE_URL") ?? string.Empty).Trim().TrimEnd('/'),
            S3Endpoint = Text("S3_ENDPOINT", "http://localhost:9000").Trim().TrimEnd('/'),
            S3Region = Text("S3_REGION", "us-east-1"),
            S3AccessKeyId = Text("S3_ACCESS_KEY_ID", get("AWS_ACCESS_KEY_ID") ?? string.Empty),
            S3SecretAccessKey = Text("S3_SECRET_ACCESS_KEY", get("AWS_SECRET_ACCESS_KEY") ?? string.Empty),
            S3ForcePathStyle = Flag("S3_FORCE_PATH_STYLE", true),
            S3PresignTtlSeconds = Number("S3_PRESIGN_TTL_SECONDS", 3600),
        };

        if (string.IsNullOrEmpty(settings.TlsCertFile) != string.IsNullOrEmpty(settings.TlsKeyFile))
            throw new InvalidOperationException("TLS_CERT_FILE and TLS_KEY_FILE must be set together");

        if (!string.IsNullOrEmpty(settings.TlsClientCaFile) && string.IsNullOrEmpty(settings.TlsCertFile))
            throw new InvalidOperationException("TLS_CLIENT_CA_FILE requires TLS_CERT_FILE and TLS_KEY_FILE");

        if (settings.TenantInactiveDays < 15)
            throw new InvalidOperationException("TENANT_INACTIVE_DAYS must be at least 15");

        return settings;
    }

    public string[] AllowedCorsOrigins()
    {
        var origins = new List<string>();
        foreach (var raw in new[] { AdminUrl, WebUrl, WebsiteUrl })
        {
            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = part.Trim().TrimEnd('/');
                if (!string.IsNullOrEmpty(trimmed))
                    origins.Add(trimmed);
            }
        }
        return [.. origins];
    }

    private static string[] ParseCsv(string? raw) =>
        string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Where(s => s.Length > 0)
                 .ToArray();

    public string BuildNpgsqlConnectionString()
    {
        Npgsql.NpgsqlConnectionStringBuilder builder;
        if (DatabaseUrl.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            DatabaseUrl.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(DatabaseUrl);
            var userInfo = uri.UserInfo.Split(':', 2);
            builder = new Npgsql.NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Database = uri.AbsolutePath.TrimStart('/'),
                Username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : string.Empty,
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
            };

            if (!string.IsNullOrEmpty(uri.Query))
            {
                foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = pair.Split('=', 2);
                    if (kv.Length == 2 && kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Enum.TryParse<Npgsql.SslMode>(kv[1], ignoreCase: true, out var mode))
                            builder.SslMode = mode;
                    }
                }
            }
        }
        else
        {
            builder = new Npgsql.NpgsqlConnectionStringBuilder(DatabaseUrl);
        }

        builder.MaxPoolSize = Math.Max(DatabaseMaxConnections, 1);
        builder.Timeout = Math.Max((int)Math.Ceiling(DatabaseAcquisitionTimeout.TotalSeconds), 1);
        builder.NoResetOnClose = true;
        // Prepare a statement on a connection from its second use, as pgx does by default: without
        // it PostgreSQL plans every statement on every request (up to half the time of the dashboard).
        // Keep offset/limit as literals in the text: PostgreSQL never caches a generic plan for a
        // parameter offset, and a page seen once is never prepared (min usages 2), so they do not churn it.
        builder.MaxAutoPrepare = 256;
        builder.AutoPrepareMinUsages = 2;
        builder.IncludeErrorDetail = false;

        return builder.ConnectionString;
    }

    public static TimeSpan ParseDuration(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Duration cannot be empty");

        var upper = value.Trim().ToUpperInvariant();
        if (upper.StartsWith("PT", StringComparison.Ordinal))
            upper = upper[2..];

        if (upper.EndsWith("MS", StringComparison.Ordinal) &&
            double.TryParse(upper[..^2], System.Globalization.CultureInfo.InvariantCulture, out var ms))
            return TimeSpan.FromMilliseconds(ms);

        if (upper.EndsWith('S') &&
            double.TryParse(upper[..^1], System.Globalization.CultureInfo.InvariantCulture, out var s))
            return TimeSpan.FromSeconds(s);

        if (upper.EndsWith('M') &&
            double.TryParse(upper[..^1], System.Globalization.CultureInfo.InvariantCulture, out var m))
            return TimeSpan.FromMinutes(m);

        if (upper.EndsWith('H') &&
            double.TryParse(upper[..^1], System.Globalization.CultureInfo.InvariantCulture, out var h))
            return TimeSpan.FromHours(h);

        throw new InvalidOperationException($"Invalid duration '{value}' (expected e.g. 5S, 500MS, 2M)");
    }
}
