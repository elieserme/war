from django.apps import AppConfig


class CoreConfig(AppConfig):
    name = "core"

    def ready(self):
        # The writes of the synced tables reach the event streams (core/events.py)
        from core import events

        events.connect()
