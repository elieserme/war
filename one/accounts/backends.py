"""
Django's authorization for the company of the request: user.has_perm("colors.read") answers
from the membership the access token names (core.access sets it on the user). The owner has
every permission of the catalog; the others, the permissions of the groups of their roles. A
user outside a company (the admin, the platform) falls back to Django's own (ModelBackend).
"""

from django.contrib.auth.backends import ModelBackend
from django.contrib.auth.models import Permission

from accounts import catalog


def company_permissions(membership) -> set[str]:
    """The codes the membership grants"""
    if membership.is_owner or any(r.code == catalog.OWNER for r in membership.roles.all()):
        return set(catalog.CODES)
    return set(
        Permission.objects.filter(
            content_type__app_label="accounts",
            content_type__model="catalog",
            group__role__memberships=membership,
        )
        .values_list("codename", flat=True)
        .distinct()
    )


class CompanyPermissionBackend(ModelBackend):
    """Authorization only: authentication is allauth's (e-mail and password)"""

    def authenticate(self, request, **credentials):
        return None

    def get_all_permissions(self, user_obj, obj=None):
        access = getattr(user_obj, "company_access", None)
        if access is None:
            return super().get_all_permissions(user_obj, obj)
        return access.permissions if access.active else set()

    def has_perm(self, user_obj, perm, obj=None):
        access = getattr(user_obj, "company_access", None)
        if access is None:
            return super().has_perm(user_obj, perm, obj)
        return access.active and perm in access.permissions
