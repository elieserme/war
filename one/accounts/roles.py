"""
The roles of the company (docs/04 §2): a code, a name and permission codes of the catalog, kept
as the Django Permissions of the role's Group. The system roles of the seed keep their code and
cannot be deleted; owner cannot be changed.
"""

import re

from django.contrib.auth.models import Group

from accounts import catalog, seed
from accounts.models import Role
from core import problems
from core.hooks import NoHooks
from core.spec import F, Kind, Mode, Spec, max_len

ROLE_CODE = r"[a-z][a-z0-9_]{1,49}"


class RoleHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        code = record.get("code")
        if existing is not None:
            was = existing.get("code")
            if was == catalog.OWNER:
                raise problems.conflict("conflict", "O perfil owner não pode ser alterado.")
            if existing.get("isSystem") and was != code:
                raise problems.invalid("code", "O código de um perfil de sistema não pode ser alterado.")
        if not isinstance(code, str) or not re.fullmatch(ROLE_CODE, code):
            raise problems.invalid("code", "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra.")
        name = record.get("name")
        if not isinstance(name, str) or not name.strip():
            raise problems.invalid("name", "Informe o nome.")
        codes = sorted(set(record.get("permissionCodes") or []))
        unknown = [c for c in codes if not catalog.known(c)]
        if unknown:
            raise problems.invalid("permissionCodes", "Permissões desconhecidas: " + ", ".join(unknown))
        record.set("permissionCodes", codes)

    def before_delete(self, tx, record):
        if record.get("isSystem"):
            raise problems.conflict("cannot_delete", "Perfis de sistema não podem ser excluídos.")

    def load(self, records):
        """The permission codes of each role: the codenames of its Group's permissions"""
        groups = {r.instance.group_id: r for r in records}
        for record in records:
            record.set("permissionCodes", [])
        for group_id, codename in (
            Group.permissions.through.objects.filter(group_id__in=groups)
            .order_by("permission__codename")
            .values_list("group_id", "permission__codename")
        ):
            groups[group_id].values["permissionCodes"].append(codename)

    def prepare(self, tx, record, instance):
        """A new role gets its Group"""
        instance.group = Group.objects.create(name=f"{tx.tenant}/{record.id}")

    def store(self, tx, record, existing):
        if existing is not None and existing.get("permissionCodes") == record.get("permissionCodes"):
            return
        known = seed.catalog_permissions()
        group = record.instance.group
        group.permissions.set([known[c] for c in record.get("permissionCodes") or [] if c in known])

    def after_delete(self, tx, record):
        Group.objects.filter(id=record.instance.group_id).delete()


ROLE = Spec(
    entity="Role",
    model=Role,
    permission="roles",
    trash_permission="roles.delete",
    fields=[
        F("code"),
        F("name").with_(max_len(255)),
        F("description").with_(max_len(1000)),
        # Set only by the seed
        F("isSystem", Kind.BOOL).value(False).in_(Mode.READ_ONLY),
        F("permissionCodes", Kind.TEXT_LIST).or_empty().kept_by_hooks(),
    ],
    search=["code", "name"],
    hooks=RoleHooks(),
)
