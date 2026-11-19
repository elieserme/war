"""Celery: the broker is Redis (REDIS_URL); the periodic tasks are django-celery-beat's"""

import os

from celery import Celery

os.environ.setdefault("DJANGO_SETTINGS_MODULE", "config.settings")

app = Celery("decisao")
app.config_from_object("django.conf:settings", namespace="CELERY")
app.autodiscover_tasks()
