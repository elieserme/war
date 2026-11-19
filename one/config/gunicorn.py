"""
gunicorn: threaded workers (gthread) on SERVER_PORT.

A worker is a process with GUNICORN_THREADS threads: while a thread waits on PostgreSQL or Redis
another runs, so the CPUs stay busy with fewer processes (and less memory) than sync workers. The
workers default to 2 per CPU of the container (its cgroup quota, not the CPUs of the host, which
os.cpu_count gives); WEB_CONCURRENCY sets them. Each worker keeps its own pool of connections
(DATABASE_MAX_CONNECTIONS), which must be at least the threads.
"""

import os


def cpus() -> float:
    """The CPUs the container may use: its cgroup v2 quota, else those of the machine"""
    try:
        with open("/sys/fs/cgroup/cpu.max") as f:
            quota, period = f.read().split()
        if quota != "max":
            return max(int(quota) / int(period), 1)
    except OSError, ValueError:
        pass
    return len(os.sched_getaffinity(0)) if hasattr(os, "sched_getaffinity") else os.cpu_count() or 1


bind = f"0.0.0.0:{os.environ.get('SERVER_PORT', '8080')}"
workers = int(os.environ.get("WEB_CONCURRENCY", max(round(cpus() * 2), 2)))
worker_class = "gthread"
threads = int(os.environ.get("GUNICORN_THREADS", "4"))
timeout = int(os.environ.get("REQUEST_TIMEOUT_SECONDS", "60"))
graceful_timeout = 30
keepalive = 5
max_requests = 10000
max_requests_jitter = 1000
accesslog = "-" if os.environ.get("ACCESS_LOG", "false").lower() == "true" else None
errorlog = "-"
forwarded_allow_ips = "*"
# The control socket wants a writable home; the image's user has none
control_socket_disable = True
