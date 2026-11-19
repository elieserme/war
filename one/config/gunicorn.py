"""gunicorn: sync workers (WEB_CONCURRENCY, default 2 per CPU + 1), on SERVER_PORT"""

import multiprocessing
import os

bind = f"0.0.0.0:{os.environ.get('SERVER_PORT', '8080')}"
workers = int(os.environ.get("WEB_CONCURRENCY", multiprocessing.cpu_count() * 2 + 1))
worker_class = "sync"
timeout = int(os.environ.get("REQUEST_TIMEOUT_SECONDS", "60"))
graceful_timeout = 30
keepalive = 5
max_requests = 10000
max_requests_jitter = 1000
accesslog = "-" if os.environ.get("ACCESS_LOG", "false").lower() == "true" else None
errorlog = "-"
forwarded_allow_ips = "*"
