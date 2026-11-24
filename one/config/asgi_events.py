"""
The events service (docs/12 §3.3): GET /v1/sync/events only, a stream per desktop, on uvicorn
(the same image as the API: `uvicorn config.asgi_events:application`). The rest of the API stays
on gunicorn; the proxy sends /v1/sync/events here.
"""

import os

import django

os.environ.setdefault("DJANGO_SETTINGS_MODULE", "config.settings")
django.setup()

from core.events import application  # noqa: E402

__all__ = ["application"]
