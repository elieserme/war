using System.Globalization;

namespace Decisao.Api.Core;

/// <summary>
/// The configuration, with the environment variables of the Java API (02 §3.1) and its
/// defaults. Every value can also come from appsettings.json under the same name.
/// </summary>
public sealed class Settings
{
    public required string DatabaseUrl { get; init; }
    public int DatabaseMaxConnections { get; init; }
    public TimeSpan DatabaseAcquisitionTimeout { get; init; }
    public bool MigrateAtStart { get; init; }

    public required string JwtPrivateKeyLocation { get; init; }
    public required string JwtPublicKeyLocation { get; init; }
    public string JwtIssuer { get; init; } = "https://decisao.net/issuer";
    public required string JwtAudience { get; init; }
    public int AccessTokenTtlSeconds { get; init; }
    public int RefreshTokenTtlDays { get; init; }
    public int InviteTtlHours { get; init; }
    public int PasswordResetTtlMinutes { get; init; }

    public required string WebUrl { get; init; }
    public required string AdminUrl { get; init; }

    public bool ExternalLookupsEnabled { get; init; }
    public required string BrasilApiUrl { get; init; }
    public required string ViaCepUrl { get; init; }
    public required string IbgeUrl { get; init; }

    public required string MailFrom { get; init; }
    public required string SmtpHost { get; init; }
    public int SmtpPort { get; init; }
    public string? SmtpUsername { get; init; }
    public string? SmtpPassword { get; init; }
    public bool SmtpTls { get; init; }
    public bool MailMock { get; init; }

    public required string StorageBackend { get; init; }
    public required string S3Bucket { get; init; }
    public string? S3PublicBaseUrl { get; init; }
    public required string S3Endpoint { get; init; }
    public required string S3Region { get; init; }
    public string? S3AccessKeyId { get; init; }
    public string? S3SecretAccessKey { get; init; }
    public bool S3ForcePathStyle { get; init; }
    public int S3PresignTtlSeconds { get; init; }
    public long MaxUploadBytes { get; init; }

    // Every request body, JSON or upload: above MaxUploadBytes plus the multipart envelope,
    // so an image a little too large gets the 413 of Images rather than this one
    public long MaxBodyBytes { get; init; }
    public int ImageMaxConcurrent { get; init; }

    public bool JobsEnabled { get; init; }
    public int ReportMaxRows { get; init; }
    public int ReportTimeoutSeconds { get; init; }
    public int ReportMaxConcurrent { get; init; }

    public static Settings From(IConfiguration config)
    {
        string Text(string name, string fallback) => config[name] is { Length: > 0 } value ? value : fallback;
        string? Optional(string name) => config[name] is { Length: > 0 } value ? value : null;
        int Int(string name, int fallback) => int.Parse(Text(name, fallback.ToString(CultureInfo.InvariantCulture)),
            CultureInfo.InvariantCulture);
        bool Bool(string name, bool fallback) => bool.Parse(Text(name, fallback ? "true" : "false"));

        return new Settings
        {
            DatabaseUrl = Text("DATABASE_URL", "Host=localhost;Port=5432;Database=decisao;Username=decisao;Password=decisao"),
            DatabaseMaxConnections = Int("DATABASE_MAX_CONNECTIONS", 20),
            DatabaseAcquisitionTimeout = Duration(Text("DATABASE_ACQUISITION_TIMEOUT", "5S")),
            MigrateAtStart = Bool("MIGRATE_AT_START", true),
            JwtPrivateKeyLocation = Text("JWT_PRIVATE_KEY_LOCATION", "/run/secrets/jwt-private.pem"),
            JwtPublicKeyLocation = Text("JWT_PUBLIC_KEY_LOCATION", "/run/secrets/jwt-public.pem"),
            JwtIssuer = Text("JWT_ISSUER", "https://decisao.net/issuer"),
            JwtAudience = Text("JWT_AUDIENCE", "decisao-clients"),
            AccessTokenTtlSeconds = Int("JWT_ACCESS_TTL_SECONDS", 900),
            RefreshTokenTtlDays = Int("REFRESH_TOKEN_TTL_DAYS", 30),
            InviteTtlHours = Int("INVITE_TTL_HOURS", 72),
            PasswordResetTtlMinutes = Int("PASSWORD_RESET_TTL_MINUTES", 30),
            WebUrl = Text("WEB_URL", "http://localhost:5174"),
            AdminUrl = Text("ADMIN_URL", "http://localhost:5173"),
            ExternalLookupsEnabled = Bool("EXTERNAL_LOOKUPS_ENABLED", true),
            BrasilApiUrl = Text("BRASILAPI_URL", "https://brasilapi.com.br/api"),
            ViaCepUrl = Text("VIACEP_URL", "https://viacep.com.br"),
            IbgeUrl = Text("IBGE_URL", "https://servicodados.ibge.gov.br"),
            MailFrom = Text("MAIL_FROM", "decisao.net <nao-responda@decisao.net>"),
            SmtpHost = Text("SMTP_HOST", "localhost"),
            SmtpPort = Int("SMTP_PORT", 1025),
            SmtpUsername = Optional("SMTP_USERNAME"),
            SmtpPassword = Optional("SMTP_PASSWORD"),
            SmtpTls = Bool("SMTP_TLS", false),
            MailMock = Bool("MAIL_MOCK", false),
            StorageBackend = Text("STORAGE_BACKEND", "s3"),
            S3Bucket = Text("S3_BUCKET", "erp-files"),
            S3PublicBaseUrl = Optional("S3_PUBLIC_BASE_URL"),
            S3Endpoint = Text("S3_ENDPOINT", "http://localhost:9000"),
            S3Region = Text("S3_REGION", "us-east-1"),
            S3AccessKeyId = Optional("S3_ACCESS_KEY_ID"),
            S3SecretAccessKey = Optional("S3_SECRET_ACCESS_KEY"),
            S3ForcePathStyle = Bool("S3_FORCE_PATH_STYLE", true),
            S3PresignTtlSeconds = Int("S3_PRESIGN_TTL_SECONDS", 3600),
            MaxUploadBytes = long.Parse(Text("MAX_UPLOAD_BYTES", "10485760"), CultureInfo.InvariantCulture),
            MaxBodyBytes = long.Parse(Text("MAX_BODY_BYTES", "11534336"), CultureInfo.InvariantCulture),
            ImageMaxConcurrent = Int("IMAGE_MAX_CONCURRENT", 4),
            JobsEnabled = Bool("JOBS_ENABLED", true),
            ReportMaxRows = Int("REPORT_MAX_ROWS", 20000),
            ReportTimeoutSeconds = Int("REPORT_TIMEOUT_SECONDS", 60),
            ReportMaxConcurrent = Int("REPORT_MAX_CONCURRENT", 4),
        };
    }

    // 5S, 500MS, 2M, as Quarkus writes durations
    private static TimeSpan Duration(string text)
    {
        var upper = text.Trim().ToUpperInvariant();
        if (upper.EndsWith("MS"))
        {
            return TimeSpan.FromMilliseconds(double.Parse(upper[..^2], CultureInfo.InvariantCulture));
        }
        var number = double.Parse(upper[..^1], CultureInfo.InvariantCulture);
        return upper[^1] switch
        {
            'S' => TimeSpan.FromSeconds(number),
            'M' => TimeSpan.FromMinutes(number),
            'H' => TimeSpan.FromHours(number),
            _ => TimeSpan.FromSeconds(double.Parse(upper, CultureInfo.InvariantCulture)),
        };
    }
}
