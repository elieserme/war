"""The app of django.contrib.admin with the site of the platform (settings.INSTALLED_APPS), apart from
operators.apps: there it would be a second default AppConfig of the module"""

from django.contrib.admin.apps import AdminConfig


class PlatformAdminConfig(AdminConfig):
    """django.contrib.admin with operators.admin_site: its login asks for the code of the authenticator
    app too"""

    default_site = "operators.admin_site.PlatformAdminSite"
