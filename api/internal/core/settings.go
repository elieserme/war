package core

import (
	"fmt"
	"net/netip"
	"os"
	"strconv"
	"strings"
	"time"
)

// Settings come from environment variables (02 §4), among them the tenancy ones
// (TENANT_INACTIVE_DAYS, TENANT_RETENTION_ENABLED)
type Settings struct {
	DatabaseURL                string
	DatabaseMaxConnections     int32
	DatabaseAcquisitionTimeout time.Duration
	MigrateAtStart             bool
	ShutdownDelay              time.Duration
	JWTPrivateKeyLocation      string
	JWTPublicKeyLocation       string
	JWTIssuer                  string
	JWTAudience                string
	AccessTokenTTLSeconds      int64
	RefreshTokenTTLDays        int64
	InviteTTLHours             int64
	PasswordResetTTLMinutes    int64
	WebURL                     string
	AdminURL                   string
	WebsiteURL                 string
	CORSEnabled                bool
	ExternalLookupsEnabled     bool
	BrasilAPIURL               string
	ViaCEPURL                  string
	IBGEURL                    string
	MailFrom                   string
	// Where the support team hears of a ticket opened or answered by a company (empty: no e-mail)
	SupportEmail              string
	SMTPHost                  string
	SMTPPort                  int
	SMTPUsername              string
	SMTPPassword              string
	SMTPTLS                   bool
	MailMock                  bool
	StorageBackend            string
	S3Bucket                  string
	S3PublicBaseURL           string
	S3Endpoint                string
	S3Region                  string
	S3AccessKeyID             string
	S3SecretAccessKey         string
	S3ForcePathStyle          bool
	S3PresignTTLSeconds       int64
	MaxUploadBytes            int64
	MaxBodyBytes              int64
	ImageMaxConcurrent        int
	PasswordHashMaxConcurrent int
	TenantWriteMaxConcurrent  int
	// Max public auth requests per IP per minute (AUTH_RATE_LIMIT_PER_MINUTE; 0 disables)
	AuthRateLimitPerMinute int
	JobsEnabled            bool
	ReportMaxRows          int
	ReportTimeoutSeconds   int
	ReportMaxConcurrent    int
	// A company nobody signed in to for this many days is deleted, schema and all
	TenantInactiveDays    int
	TenantRetentionEnable bool
	Port                  int
	// The internal listener of /metrics (host:port); empty serves none
	MetricsAddr string
	// HTTPS (HTTP/1.1) when both are set (the PEM files of the certificate chain and its key);
	// otherwise clear text HTTP/1.1, for a proxy in front that terminates TLS
	TLSCertFile string
	TLSKeyFile  string
	// The PEM of the CA that signs the client certificates (TLS_CLIENT_CA_FILE): with it, a TLS
	// connection from outside the host must present one (mutual TLS). For the Authenticated
	// Origin Pulls of Cloudflare: its origin-pull CA, so only Cloudflare reaches the API.
	TLSClientCAFile string
	// The hosts the API answers for (API_DOMAIN, comma-separated, lower case, without the
	// port); a request to another Host is refused with 403. Empty: any host (dev and tests)
	APIDomains []string
	// TRUSTED_PROXIES: the peers whose forwarding headers are believed (core.ClientIP)
	TrustedProxies []netip.Prefix
	// The key (32 bytes, base64) that seals the TOTP secrets of the platform accounts
	// (PLATFORM_TOTP_KEY); empty: derived from the JWT private key, so it stays the same while
	// that key does
	PlatformTOTPKey string
	// The days of the free trial of a new company (BILLING_TRIAL_DAYS)
	BillingTrialDays int
	// The cobrança (10 §3.4): the invoice is made this many days before the end of the period, and
	// a company this many days past the due date of an invoice is read only
	BillingInvoiceDaysBefore int
	BillingGraceDays         int
	// Mercado Pago: without the access token and the public key (of the Payment Brick of the
	// frontend) the payment is off (503 billing_unavailable); the secret checks the signature of
	// the webhooks; the notification URL, when set, goes in each payment (otherwise the one of
	// the panel of Mercado Pago)
	// The silent push to the phones (docs/13 §3.4), by the push service of Expo: without the
	// access token it is off
	ExpoPushAccessToken        string
	ExpoPushURL                string
	MercadoPagoAccessToken     string
	MercadoPagoPublicKey       string
	MercadoPagoWebhookSecret   string
	MercadoPagoAPIURL          string
	MercadoPagoNotificationURL string
	// The ACBr API, of the NF-e and NFS-e (11 §2): the account of decisao.net. Without the id and
	// the secret the fiscal routes answer 503 fiscal_unavailable
	ACBrClientID     string
	ACBrClientSecret string
	ACBrBaseURL      string
	ACBrAuthURL      string
	// The responsável técnico of the NF-e (infRespTec, 11 §5): decisao.net; empty, left out
	FiscalTechCNPJ, FiscalTechContact, FiscalTechEmail, FiscalTechPhone string
}

// SettingsFromEnv reads the environment
func SettingsFromEnv() (*Settings, error) { return SettingsFrom(os.Getenv) }

// SettingsFrom reads any source of variables (the environment, or a map in the tests)
func SettingsFrom(get func(string) string) (*Settings, error) {
	var failure error
	text := func(name, fallback string) string {
		if v := get(name); v != "" {
			return v
		}
		return fallback
	}
	number := func(name string, fallback int64) int64 {
		v, err := strconv.ParseInt(strings.TrimSpace(text(name, strconv.FormatInt(fallback, 10))), 10, 64)
		if err != nil && failure == nil {
			failure = fmt.Errorf("%s must be a number", name)
		}
		return v
	}
	atLeastOne := func(name string, fallback int64) int {
		return int(max(number(name, fallback), 1))
	}
	flag := func(name string, fallback bool) bool {
		switch strings.ToLower(strings.TrimSpace(text(name, strconv.FormatBool(fallback)))) {
		case "true":
			return true
		case "false":
			return false
		}
		if failure == nil {
			failure = fmt.Errorf("%s must be true or false", name)
		}
		return fallback
	}
	acquisition, ok := ParseDuration(text("DATABASE_ACQUISITION_TIMEOUT", "5S"))
	if !ok {
		return nil, fmt.Errorf("DATABASE_ACQUISITION_TIMEOUT must be a duration such as 5S")
	}
	shutdownDelay, ok := ParseDuration(text("SHUTDOWN_DELAY", "0S"))
	if !ok {
		return nil, fmt.Errorf("SHUTDOWN_DELAY must be a duration such as 5S")
	}
	s := &Settings{
		DatabaseURL:                text("DATABASE_URL", "postgres://decisao:decisao@localhost:5432/decisao"),
		DatabaseMaxConnections:     int32(number("DATABASE_MAX_CONNECTIONS", 20)),
		DatabaseAcquisitionTimeout: acquisition,
		MigrateAtStart:             flag("MIGRATE_AT_START", true),
		ShutdownDelay:              shutdownDelay,
		JWTPrivateKeyLocation:      text("JWT_PRIVATE_KEY_LOCATION", "/run/secrets/jwt-private.pem"),
		JWTPublicKeyLocation:       text("JWT_PUBLIC_KEY_LOCATION", "/run/secrets/jwt-public.pem"),
		JWTIssuer:                  text("JWT_ISSUER", "https://decisao.net/issuer"),
		JWTAudience:                text("JWT_AUDIENCE", "decisao-clients"),
		AccessTokenTTLSeconds:      number("JWT_ACCESS_TTL_SECONDS", 900),
		RefreshTokenTTLDays:        number("REFRESH_TOKEN_TTL_DAYS", 30),
		InviteTTLHours:             number("INVITE_TTL_HOURS", 72),
		PasswordResetTTLMinutes:    number("PASSWORD_RESET_TTL_MINUTES", 30),
		WebURL:                     text("WEB_URL", "http://localhost:5174"),
		AdminURL:                   text("ADMIN_URL", "http://localhost:5173"),
		WebsiteURL:                 text("WEBSITE_URL", "http://localhost:1313"),
		CORSEnabled:                flag("CORS_ENABLED", false),
		ExternalLookupsEnabled:     flag("EXTERNAL_LOOKUPS_ENABLED", true),
		BrasilAPIURL:               text("BRASILAPI_URL", "https://brasilapi.com.br/api"),
		ViaCEPURL:                  text("VIACEP_URL", "https://viacep.com.br"),
		IBGEURL:                    text("IBGE_URL", "https://servicodados.ibge.gov.br"),
		MailFrom:                   text("MAIL_FROM", "decisao.net <nao-responda@decisao.net>"),
		SupportEmail:               text("SUPPORT_EMAIL", ""),
		SMTPHost:                   text("SMTP_HOST", "localhost"),
		SMTPPort:                   int(number("SMTP_PORT", 1025)),
		SMTPUsername:               get("SMTP_USERNAME"),
		SMTPPassword:               get("SMTP_PASSWORD"),
		SMTPTLS:                    flag("SMTP_TLS", false),
		MailMock:                   flag("MAIL_MOCK", false),
		StorageBackend:             text("STORAGE_BACKEND", "s3"),
		S3Bucket:                   text("S3_BUCKET", "erp-files"),
		S3PublicBaseURL:            strings.TrimRight(get("S3_PUBLIC_BASE_URL"), "/"),
		S3Endpoint:                 text("S3_ENDPOINT", "http://localhost:9000"),
		S3Region:                   text("S3_REGION", "us-east-1"),
		S3AccessKeyID:              text("S3_ACCESS_KEY_ID", get("AWS_ACCESS_KEY_ID")),
		S3SecretAccessKey:          text("S3_SECRET_ACCESS_KEY", get("AWS_SECRET_ACCESS_KEY")),
		S3ForcePathStyle:           flag("S3_FORCE_PATH_STYLE", true),
		S3PresignTTLSeconds:        number("S3_PRESIGN_TTL_SECONDS", 3600),
		MaxUploadBytes:             number("MAX_UPLOAD_BYTES", 10_485_760),
		MaxBodyBytes:               number("MAX_BODY_BYTES", 11_534_336),
		ImageMaxConcurrent:         atLeastOne("IMAGE_MAX_CONCURRENT", 4),
		PasswordHashMaxConcurrent:  atLeastOne("PASSWORD_HASH_MAX_CONCURRENT", 4),
		TenantWriteMaxConcurrent:   atLeastOne("TENANT_WRITE_MAX_CONCURRENT", 4),
		AuthRateLimitPerMinute:     int(max(number("AUTH_RATE_LIMIT_PER_MINUTE", 30), 0)),
		JobsEnabled:                flag("JOBS_ENABLED", true),
		ReportMaxRows:              atLeastOne("REPORT_MAX_ROWS", 20_000),
		ReportTimeoutSeconds:       atLeastOne("REPORT_TIMEOUT_SECONDS", 60),
		ReportMaxConcurrent:        atLeastOne("REPORT_MAX_CONCURRENT", 4),
		TenantInactiveDays:         atLeastOne("TENANT_INACTIVE_DAYS", 90),
		TenantRetentionEnable:      flag("TENANT_RETENTION_ENABLED", true),
		Port:                       int(number("PORT", 8080)),
		MetricsAddr:                strings.TrimSpace(get("METRICS_ADDR")),
		TLSCertFile:                strings.TrimSpace(get("TLS_CERT_FILE")),
		TLSKeyFile:                 strings.TrimSpace(get("TLS_KEY_FILE")),
		TLSClientCAFile:            strings.TrimSpace(get("TLS_CLIENT_CA_FILE")),
		PlatformTOTPKey:            strings.TrimSpace(get("PLATFORM_TOTP_KEY")),
		BillingTrialDays:           atLeastOne("BILLING_TRIAL_DAYS", 14),
		BillingInvoiceDaysBefore:   atLeastOne("BILLING_INVOICE_DAYS_BEFORE", 5),
		BillingGraceDays:           atLeastOne("BILLING_GRACE_DAYS", 7),
		ExpoPushAccessToken:        strings.TrimSpace(get("EXPO_PUSH_ACCESS_TOKEN")),
		ExpoPushURL:                text("EXPO_PUSH_URL", "https://exp.host/--/api/v2/push/send"),
		MercadoPagoAccessToken:     strings.TrimSpace(get("MERCADOPAGO_ACCESS_TOKEN")),
		MercadoPagoPublicKey:       strings.TrimSpace(get("MERCADOPAGO_PUBLIC_KEY")),
		MercadoPagoWebhookSecret:   strings.TrimSpace(get("MERCADOPAGO_WEBHOOK_SECRET")),
		MercadoPagoAPIURL:          strings.TrimRight(text("MERCADOPAGO_API_URL", "https://api.mercadopago.com"), "/"),
		MercadoPagoNotificationURL: strings.TrimSpace(get("MERCADOPAGO_NOTIFICATION_URL")),
		ACBrClientID:               strings.TrimSpace(get("ACBR_CLIENT_ID")),
		ACBrClientSecret:           strings.TrimSpace(get("ACBR_CLIENT_SECRET")),
		ACBrBaseURL:                strings.TrimRight(text("ACBR_BASE_URL", "https://prod.acbr.api.br"), "/"),
		ACBrAuthURL:                text("ACBR_AUTH_URL", "https://auth.acbr.api.br/realms/ACBrAPI/protocol/openid-connect/token"),
		FiscalTechCNPJ:             strings.TrimSpace(get("FISCAL_TECH_CNPJ")),
		FiscalTechContact:          strings.TrimSpace(get("FISCAL_TECH_CONTACT")),
		FiscalTechEmail:            strings.TrimSpace(get("FISCAL_TECH_EMAIL")),
		FiscalTechPhone:            strings.TrimSpace(get("FISCAL_TECH_PHONE")),
	}
	if failure != nil {
		return nil, failure
	}
	proxies, err := ParseTrustedProxies(text("TRUSTED_PROXIES", DefaultTrustedProxies))
	if err != nil {
		return nil, err
	}
	s.TrustedProxies = proxies
	for _, domain := range strings.Split(get("API_DOMAIN"), ",") {
		domain = strings.TrimSuffix(strings.ToLower(strings.TrimSpace(domain)), ".")
		if domain == "" {
			continue
		}
		if strings.ContainsAny(domain, "/:@ ") {
			return nil, fmt.Errorf("API_DOMAIN takes host names only (api.example.com), without scheme, port or path: %q", domain)
		}
		s.APIDomains = append(s.APIDomains, domain)
	}
	if (s.TLSCertFile == "") != (s.TLSKeyFile == "") {
		return nil, fmt.Errorf("TLS_CERT_FILE and TLS_KEY_FILE go together: set both for HTTPS, or neither")
	}
	if s.TLSClientCAFile != "" && s.TLSCertFile == "" {
		return nil, fmt.Errorf("TLS_CLIENT_CA_FILE needs TLS_CERT_FILE and TLS_KEY_FILE: client certificates are asked by the TLS of the API")
	}
	if s.TenantInactiveDays < 15 {
		return nil, fmt.Errorf("TENANT_INACTIVE_DAYS must be at least 15 (the warnings go 14 and 7 days before)")
	}
	return s, nil
}

// ParseDuration takes 5S, 500MS, 2M, 1H, as the settings write durations; a bare number is
// seconds
func ParseDuration(text string) (time.Duration, bool) {
	upper := strings.ToUpper(strings.TrimSpace(text))
	unit := time.Second
	switch {
	case strings.HasSuffix(upper, "MS"):
		upper, unit = strings.TrimSuffix(upper, "MS"), time.Millisecond
	case strings.HasSuffix(upper, "S"):
		upper = strings.TrimSuffix(upper, "S")
	case strings.HasSuffix(upper, "M"):
		upper, unit = strings.TrimSuffix(upper, "M"), time.Minute
	case strings.HasSuffix(upper, "H"):
		upper, unit = strings.TrimSuffix(upper, "H"), time.Hour
	}
	value, err := strconv.ParseFloat(strings.TrimSpace(upper), 64)
	if err != nil || value < 0 {
		return 0, false
	}
	return time.Duration(value * float64(unit)), true
}

// ConnString is DATABASE_URL as a postgres:// URL, or in the keyword form of Npgsql
// (Host=db;Port=5432;Database=decisao;Username=decisao;Password=...)
func (s *Settings) ConnString() (string, error) {
	url := strings.TrimSpace(s.DatabaseURL)
	if strings.HasPrefix(url, "postgres://") || strings.HasPrefix(url, "postgresql://") {
		return url, nil
	}
	var parts []string
	for _, part := range strings.Split(url, ";") {
		if strings.TrimSpace(part) == "" {
			continue
		}
		key, value, ok := strings.Cut(part, "=")
		if !ok {
			return "", fmt.Errorf("DATABASE_URL: '%s' is not key=value", part)
		}
		value = strings.TrimSpace(value)
		quoted := "'" + strings.ReplaceAll(strings.ReplaceAll(value, `\`, `\\`), "'", `\'`) + "'"
		switch strings.ReplaceAll(strings.ToLower(strings.TrimSpace(key)), " ", "") {
		case "host", "server":
			parts = append(parts, "host="+quoted)
		case "port":
			parts = append(parts, "port="+quoted)
		case "database", "db":
			parts = append(parts, "dbname="+quoted)
		case "username", "userid", "user":
			parts = append(parts, "user="+quoted)
		case "password", "pwd":
			parts = append(parts, "password="+quoted)
		case "sslmode":
			parts = append(parts, "sslmode="+strings.ToLower(quoted))
		}
	}
	return strings.Join(parts, " "), nil
}
