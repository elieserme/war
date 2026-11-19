"""GET /v1/permissions: the catalog by module (roles.read)"""

from accounts import catalog
from core import access
from core.http import ok
from core.resources import View


class Permissions(View):
    def get(self, request):
        caller = access.authenticate(request)
        caller.require("roles.read")
        modules: list[dict] = []
        for code, module, description in sorted(catalog.PERMISSIONS, key=lambda p: (p[1], p[0])):
            if not modules or modules[-1]["module"] != module:
                modules.append({"module": module, "permissions": []})
            modules[-1]["permissions"].append({"code": code, "description": description})
        return ok(modules)
