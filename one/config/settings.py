"""
The settings of the API: read from the environment with the names of the Go API (docs/02 §4), so
the same compose files and .env work. No .env reading and no profiles: dev and tests change only
the variables. A value that does not parse stops the API with the name of the variable.
"""

import os
import re
from datetime import timedelta
from pathlib import Path
from urllib.parse import unquote, urlparse

BASE_DIR = Path(__file__).resolve().parent.parent


def env(name: str, default: str = "") -> str:
    return os.environ.get(name, default)


def env_bool(name: str, default: bool) -> bool:
    value = os.environ.get(name)
    if value is None or value == "":
        return default
    if value.lower() in ("true", "1", "yes"):
        return True
    if value.lower() in ("false", "0", "no"):
        return False
    raise ValueError(f"{name}: not a boolean: {value!r}")


def env_int(name: str, default: int) -> int:
    value = os.environ.get(name)
    if value is None or value == "":
        return default
    try:
        return int(value)
    except ValueError:
        raise ValueError(f"{name}: not a number: {value!r}") from None


def env_duration(name: str, default: timedelta) -> timedelta:
    """5S, 500MS, 2M, 1H (the format of DATABASE_ACQUISITION_TIMEOUT)"""
    value = os.environ.get(name)
    if value is None or value == "":
        return default
    match = re.fullmatch(r"(\d+)(MS|S|M|H)", value.strip().upper())
    if not match:
        raise ValueError(f"{name}: not a duration: {value!r}")
    n, unit = int(match[1]), match[2]
    return {
        "MS": timedelta(milliseconds=n),
        "S": timedelta(seconds=n),
        "M": timedelta(minutes=n),
        "H": timedelta(hours=n),
    }[unit]


def database(url: str) -> dict:
    """postgres://user:pass@host:port/name, or Host=...;Port=...;Database=...;Username=...;Password=..."""
    if "://" in url:
        u = urlparse(url)
        return {
            "HOST": u.hostname or "localhost",
            "PORT": u.port or 5432,
            "NAME": u.path.lstrip("/"),
            "USER": unquote(u.username or ""),
            "PASSWORD": unquote(u.password or ""),
        }
    parts = dict(p.split("=", 1) for p in url.split(";") if "=" in p)
    keys = {k.lower(): v for k, v in parts.items()}
    return {
        "HOST": keys.get("host", "localhost"),
        "PORT": int(keys.get("port", "5432")),
        "NAME": keys.get("database", ""),
        "USER": keys.get("username", ""),
        "PASSWORD": keys.get("password", ""),
    }


DEBUG = env_bool("DJANGO_DEBUG", False)
# Signs nothing the clients keep (the tokens are RS256 with the JWT keys): Django needs one for
# its own uses (the admin session, password reset keys of allauth)
SECRET_KEY = (
    env("DJANGO_SECRET_KEY", "dev-only-insecure-key")
    if DEBUG or env("DJANGO_COLLECTSTATIC")
    else env("DJANGO_SECRET_KEY")
)
if not SECRET_KEY:
    raise ValueError("DJANGO_SECRET_KEY: required outside of DJANGO_DEBUG")


def api_domains(value: str) -> list[str]:
    """The host names the API answers by: no scheme, port or path"""
    domains = []
    for part in value.split(","):
        name = part.strip().lower().rstrip(".")
        if not name:
            continue
        if not re.fullmatch(r"[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*", name):
            raise ValueError(f"API_DOMAIN: not a host name: {part.strip()!r}")
        domains.append(name)
    return domains


API_DOMAIN = api_domains(env("API_DOMAIN"))
ALLOWED_HOSTS = ["*"]  # the Host check is DomainMiddleware's (403 forbidden_host, docs/02 §3)

INSTALLED_APPS = [
    # django.contrib.admin, its login with the second factor (operators.admin_site)
    "operators.admin_apps.PlatformAdminConfig",
    "django.contrib.auth",
    "django.contrib.contenttypes",
    "django.contrib.sessions",
    "django.contrib.messages",
    "django.contrib.staticfiles",
    "django.contrib.postgres",
    "rest_framework",
    "drf_spectacular",
    "corsheaders",
    "allauth",
    "allauth.account",
    "allauth.headless",
    "allauth.mfa",
    "djmoney",
    "reversion",
    "reversion_compare",
    "django_celery_beat",
    "core",
    "accounts",
    "registers",
    "finance",
    "stock",
    "sales",
    "purchases",
    "services",
    "reports",
    "billing",
    "operators",
    "support",
    "fiscal",
]

MIDDLEWARE = [
    "core.middleware.RequestIdMiddleware",
    "core.middleware.DomainMiddleware",
    "core.middleware.BodySizeMiddleware",
    "core.middleware.ProblemMiddleware",
    "corsheaders.middleware.CorsMiddleware",
    "django.middleware.gzip.GZipMiddleware",
    "django.middleware.security.SecurityMiddleware",
    "django.contrib.sessions.middleware.SessionMiddleware",
    "django.middleware.common.CommonMiddleware",
    "django.middleware.csrf.CsrfViewMiddleware",
    "django.contrib.auth.middleware.AuthenticationMiddleware",
    "django.contrib.messages.middleware.MessageMiddleware",
    "allauth.account.middleware.AccountMiddleware",
]

ROOT_URLCONF = "config.urls"
WSGI_APPLICATION = "config.wsgi.application"
APPEND_SLASH = False

TEMPLATES = [
    {
        "BACKEND": "django.template.backends.django.DjangoTemplates",
        "DIRS": [BASE_DIR / "templates"],
        "APP_DIRS": True,
        "OPTIONS": {
            "context_processors": [
                "django.template.context_processors.request",
                "django.contrib.auth.context_processors.auth",
                "django.contrib.messages.context_processors.messages",
            ],
        },
    },
]

DATABASES = {
    "default": {
        "ENGINE": "django.db.backends.postgresql",
        **database(env("DATABASE_URL", "postgres://decisao:decisao@localhost:5432/decisao")),
        "CONN_MAX_AGE": 0,
        "OPTIONS": {
            # One pool per process (gunicorn worker): DATABASE_MAX_CONNECTIONS each
            "pool": {
                "min_size": 0,
                "max_size": env_int("DATABASE_MAX_CONNECTIONS", 20),
                "timeout": env_duration("DATABASE_ACQUISITION_TIMEOUT", timedelta(seconds=5)).total_seconds(),
            },
        },
    }
}
DEFAULT_AUTO_FIELD = "django.db.models.BigAutoField"
MIGRATE_AT_START = env_bool("MIGRATE_AT_START", True)

AUTH_USER_MODEL = "accounts.User"
AUTHENTICATION_BACKENDS = [
    "accounts.backends.CompanyPermissionBackend",
    "allauth.account.auth_backends.AuthenticationBackend",
]
# Argon2id with the parameters of the Go API (m=19456 KiB, t=2, p=1): the hashes it wrote keep
# working; bcrypt ($2...) is read and replaced at the next sign-in (docs/02 §5.2)
PASSWORD_HASHERS = [
    "accounts.hashers.Argon2idHasher",
    "accounts.hashers.BcryptHasher",
]
AUTH_PASSWORD_VALIDATORS = [{"NAME": "accounts.passwords.PolicyValidator"}]

# allauth: e-mail login, no usernames, headless only; MFA by TOTP (the platform operators)
ACCOUNT_LOGIN_METHODS = {"email"}
ACCOUNT_SIGNUP_FIELDS = ["email*", "password1*"]
ACCOUNT_USER_MODEL_USERNAME_FIELD = None
ACCOUNT_EMAIL_VERIFICATION = "none"
ACCOUNT_UNIQUE_EMAIL = True
ACCOUNT_PASSWORD_RESET_BY_CODE_ENABLED = False
HEADLESS_ONLY = True
HEADLESS_FRONTEND_URLS = {
    "account_reset_password_from_key": env("WEB_URL", "http://localhost:5174") + "/auth/change-password?token={key}",
}
MFA_SUPPORTED_TYPES = ["totp"]
# The TOTP secrets sealed in the database (AES-256-GCM, core.sealer), not in the clear
MFA_ADAPTER = "accounts.mfa_adapter.MFAAdapter"
MFA_TOTP_ISSUER = "decisao.net"

LANGUAGE_CODE = "pt-br"
TIME_ZONE = "UTC"
USE_I18N = True
USE_TZ = True

STATIC_URL = "static/"
STATIC_ROOT = BASE_DIR / "staticfiles"

REST_FRAMEWORK = {
    "DEFAULT_AUTHENTICATION_CLASSES": [],  # the handlers read the token (core.access.caller)
    "DEFAULT_PERMISSION_CLASSES": ["rest_framework.permissions.AllowAny"],
    "DEFAULT_RENDERER_CLASSES": ["core.json.JSONRenderer"],
    "DEFAULT_PARSER_CLASSES": ["core.json.JSONParser", "rest_framework.parsers.MultiPartParser"],
    "EXCEPTION_HANDLER": "core.problems.exception_handler",
    "UNAUTHENTICATED_USER": None,
    "DEFAULT_SCHEMA_CLASS": "core.openapi.Schema",
}
SPECTACULAR_SETTINGS = {
    "TITLE": "decisao.net API",
    "VERSION": "1",
    "DESCRIPTION": "A API do decisao.net (ERP multiempresa). Gerado das rotas (core/openapi.py).",
    "OAS_VERSION": "3.1.0",
    "SERVERS": [{"url": "/"}],
    "SERVE_INCLUDE_SCHEMA": False,
    "COMPONENT_SPLIT_REQUEST": True,
    "APPEND_COMPONENTS": {"securitySchemes": {"Bearer": {"type": "http", "scheme": "bearer", "bearerFormat": "JWT"}}},
}

# The shared cache (Redis): the accesses of the callers (accounts/access_cache.py) and the external
# lookups. Every process of every container reads the same, so an invalidation reaches all of them.
CACHES = {
    "default": {
        "BACKEND": "django.core.cache.backends.redis.RedisCache",
        "LOCATION": env("REDIS_CACHE_URL", env("REDIS_URL", "redis://localhost:6379/0")),
        "KEY_PREFIX": "decisao",
        "OPTIONS": {"socket_timeout": 1, "socket_connect_timeout": 1},
    }
}
# How long the access of a membership is kept (0: read on every request)
ACCESS_CACHE_SECONDS = env_int("ACCESS_CACHE_SECONDS", 300)

# JWT (RS256), refresh, invitation and reset (docs/02 §5.1)
JWT_ISSUER = env("JWT_ISSUER", "https://decisao.net/issuer")
JWT_AUDIENCE = env("JWT_AUDIENCE", "decisao-clients")
JWT_PRIVATE_KEY_LOCATION = env("JWT_PRIVATE_KEY_LOCATION", str(BASE_DIR / "dev/jwt/jwt-private.pem"))
JWT_PUBLIC_KEY_LOCATION = env("JWT_PUBLIC_KEY_LOCATION", str(BASE_DIR / "dev/jwt/jwt-public.pem"))
JWT_ACCESS_TTL_SECONDS = env_int("JWT_ACCESS_TTL_SECONDS", 900)
REFRESH_TOKEN_TTL_DAYS = env_int("REFRESH_TOKEN_TTL_DAYS", 30)
INVITE_TTL_HOURS = env_int("INVITE_TTL_HOURS", 72)
PASSWORD_RESET_TTL_MINUTES = env_int("PASSWORD_RESET_TTL_MINUTES", 30)
PASSWORD_RESET_TIMEOUT = PASSWORD_RESET_TTL_MINUTES * 60

WEB_URL = env("WEB_URL", "http://localhost:5174")
ADMIN_URL = env("ADMIN_URL", "http://localhost:5173")
CORS_ENABLED = env_bool("CORS_ENABLED", False)
CORS_ALLOWED_ORIGINS = [WEB_URL, ADMIN_URL] if CORS_ENABLED else []
CORS_ALLOW_CREDENTIALS = True
CORS_EXPOSE_HEADERS = ["Link", "X-Total-Count", "X-Request-Id", "Content-Disposition", "Retry-After"]
CORS_ALLOW_METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"]

MAX_UPLOAD_BYTES = env_int("MAX_UPLOAD_BYTES", 10 * 1024 * 1024)
MAX_BODY_BYTES = env_int("MAX_BODY_BYTES", 11 * 1024 * 1024)
DATA_UPLOAD_MAX_MEMORY_SIZE = MAX_BODY_BYTES
FILE_UPLOAD_MAX_MEMORY_SIZE = MAX_BODY_BYTES
TENANT_WRITE_MAX_CONCURRENT = env_int("TENANT_WRITE_MAX_CONCURRENT", 4)

# Files: S3 (RustFS, MinIO, R2) or memory (tests)
STORAGE_BACKEND = env("STORAGE_BACKEND", "s3")
S3_PRESIGN_TTL_SECONDS = env_int("S3_PRESIGN_TTL_SECONDS", 3600)
if STORAGE_BACKEND == "memory":
    _files = {"BACKEND": "core.images.MemoryStorage"}
else:
    _files = {
        "BACKEND": "storages.backends.s3.S3Storage",
        "OPTIONS": {
            "endpoint_url": env("S3_ENDPOINT", "http://localhost:9000"),
            "region_name": env("S3_REGION", "us-east-1"),
            "bucket_name": env("S3_BUCKET", "erp-files"),
            "access_key": env("S3_ACCESS_KEY_ID"),
            "secret_key": env("S3_SECRET_ACCESS_KEY"),
            "addressing_style": "path" if env_bool("S3_FORCE_PATH_STYLE", True) else "auto",
            "custom_domain": urlparse(env("S3_PUBLIC_BASE_URL")).netloc + urlparse(env("S3_PUBLIC_BASE_URL")).path
            if env("S3_PUBLIC_BASE_URL")
            else None,
            "querystring_expire": env_int("S3_PRESIGN_TTL_SECONDS", 3600),
            "file_overwrite": True,
        },
    }
STORAGES = {
    "default": _files,
    "staticfiles": {"BACKEND": "django.contrib.staticfiles.storage.StaticFilesStorage"},
}

# Mail: MAIL_MOCK logs instead of sending (dev and tests)
MAIL_MOCK = env_bool("MAIL_MOCK", False)
EMAIL_BACKEND = (
    "django.core.mail.backends.locmem.EmailBackend" if MAIL_MOCK else "django.core.mail.backends.smtp.EmailBackend"
)
EMAIL_HOST = env("SMTP_HOST", "localhost")
EMAIL_PORT = env_int("SMTP_PORT", 1025)
EMAIL_HOST_USER = env("SMTP_USERNAME")
EMAIL_HOST_PASSWORD = env("SMTP_PASSWORD")
EMAIL_USE_TLS = env_bool("SMTP_TLS", False)
DEFAULT_FROM_EMAIL = env("MAIL_FROM", "taligent.com.br <nao-responda@taligent.com.br>")
# The brand of the e-mails (core/mail.py): its name over the card, its site and its color
MAIL_BRAND_NAME = env("MAIL_BRAND_NAME", "taligent.com.br")
MAIL_BRAND_URL = env("MAIL_BRAND_URL", "https://taligent.com.br")
MAIL_BRAND_COLOR = env("MAIL_BRAND_COLOR", "#223170")
# The team of support: a new ticket and each answer of a user (empty: none is sent)
SUPPORT_EMAIL = env("SUPPORT_EMAIL", "")

# Money (django-money): the company's currency
DEFAULT_CURRENCY = "BRL"
CURRENCIES = ("BRL",)

# Tasks (Celery on Redis, the schedule in django-celery-beat)
CELERY_BROKER_URL = env("REDIS_URL", "redis://localhost:6379/0")
# The changes of the synced tables, to the events service (core/events.py, docs/12 §3.3)
SYNC_REDIS_URL = env("REDIS_URL", "redis://localhost:6379/0")
CELERY_TASK_ALWAYS_EAGER = env_bool("CELERY_TASK_ALWAYS_EAGER", False)
CELERY_TIMEZONE = "UTC"
CELERY_BEAT_SCHEDULER = "django_celery_beat.schedulers:DatabaseScheduler"
# The jobs of the API (the scheduler copies them into its tables; an operator can pause one in the
# Django admin), as the Go API's hourly jobs
JOBS_ENABLED = env_bool("JOBS_ENABLED", True)
CELERY_BEAT_SCHEDULE = {
    name: {"task": task, "schedule": 3600.0}
    for name, task in (
        ("cleanup", "accounts.tasks.cleanup"),
        ("company-retention", "accounts.tasks.retain"),
        ("quote-expiry", "sales.tasks.expire_quotes"),
        ("billing", "billing.tasks.run_billing"),
        ("fiscal-certificates", "fiscal.tasks.warn_certificates"),
    )
    if JOBS_ENABLED
}
if JOBS_ENABLED:
    # The fiscal documents are followed every 30 s, as the Go API's job (docs/11 §4)
    CELERY_BEAT_SCHEDULE["fiscal-documents"] = {"task": "fiscal.tasks.poll_documents", "schedule": 30.0}

# Reports (reportlab), external lookups, billing (docs/02 §4, docs/10)
REPORT_MAX_ROWS = env_int("REPORT_MAX_ROWS", 20000)
REPORT_TIMEOUT_SECONDS = env_int("REPORT_TIMEOUT_SECONDS", 60)
EXTERNAL_LOOKUPS_ENABLED = env_bool("EXTERNAL_LOOKUPS_ENABLED", True)
BRASILAPI_URL = env("BRASILAPI_URL", "https://brasilapi.com.br/api")
VIACEP_URL = env("VIACEP_URL", "https://viacep.com.br")
IBGE_URL = env("IBGE_URL", "https://servicodados.ibge.gov.br")
BILLING_TRIAL_DAYS = env_int("BILLING_TRIAL_DAYS", 14)
BILLING_INVOICE_DAYS_BEFORE = env_int("BILLING_INVOICE_DAYS_BEFORE", 5)
BILLING_GRACE_DAYS = env_int("BILLING_GRACE_DAYS", 7)
MERCADOPAGO_ACCESS_TOKEN = env("MERCADOPAGO_ACCESS_TOKEN")
MERCADOPAGO_PUBLIC_KEY = env("MERCADOPAGO_PUBLIC_KEY")
MERCADOPAGO_WEBHOOK_SECRET = env("MERCADOPAGO_WEBHOOK_SECRET")
MERCADOPAGO_API_URL = env("MERCADOPAGO_API_URL", "https://api.mercadopago.com")
MERCADOPAGO_NOTIFICATION_URL = env("MERCADOPAGO_NOTIFICATION_URL")
# The silent push to the phones (docs/13 §3.4, core/push.py), by the push service of Expo: without
# the access token it is off
EXPO_PUSH_ACCESS_TOKEN = env("EXPO_PUSH_ACCESS_TOKEN").strip()
EXPO_PUSH_URL = env("EXPO_PUSH_URL", "https://exp.host/--/api/v2/push/send")
# The responsável técnico of the NF-e (infRespTec, docs/11 §5): decisao.net; empty, left out
FISCAL_TECH_CNPJ = env("FISCAL_TECH_CNPJ", "").strip()
FISCAL_TECH_CONTACT = env("FISCAL_TECH_CONTACT", "").strip()
FISCAL_TECH_EMAIL = env("FISCAL_TECH_EMAIL", "").strip()
FISCAL_TECH_PHONE = env("FISCAL_TECH_PHONE", "").strip()

# The ACBr API, of the NF-e and NFS-e (docs/11 §2): without the id and the secret the fiscal routes
# answer 503 fiscal_unavailable
ACBR_CLIENT_ID = env("ACBR_CLIENT_ID")
ACBR_CLIENT_SECRET = env("ACBR_CLIENT_SECRET")
ACBR_BASE_URL = env("ACBR_BASE_URL", "https://prod.acbr.api.br")
ACBR_AUTH_URL = env("ACBR_AUTH_URL", "https://auth.acbr.api.br/realms/ACBrAPI/protocol/openid-connect/token")
TENANT_INACTIVE_DAYS = max(env_int("TENANT_INACTIVE_DAYS", 90), 15)
TENANT_RETENTION_ENABLED = env_bool("TENANT_RETENTION_ENABLED", True)

LOGGING = {
    "version": 1,
    "disable_existing_loggers": False,
    "formatters": {"plain": {"format": "%(asctime)s %(levelname)s %(name)s %(message)s"}},
    "handlers": {"console": {"class": "logging.StreamHandler", "formatter": "plain"}},
    "root": {
        "handlers": ["console"],
        "level": {"warn": "WARNING"}.get(env("LOG_LEVEL", "info").lower(), env("LOG_LEVEL", "info").upper()),
    },
}
