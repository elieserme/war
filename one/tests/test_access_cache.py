"""The cache of the access of a caller (accounts/access_cache.py): a hit reads no membership, and
every change the access depends on is seen by the very next request"""

from django.db import connection
from django.test.utils import CaptureQueriesContext

from tests.conftest import operator


def queries(api, path, session) -> int:
    with CaptureQueriesContext(connection) as captured:
        api.get(path, session).expect(200)
    return len(captured)


def test_a_hit_reads_no_membership(api, settings):
    o = api.signup("Loja Cache")
    first = queries(api, "/v1/reports", o)
    second = queries(api, "/v1/reports", o)
    assert first > 0 and second == 0, (first, second)
    settings.ACCESS_CACHE_SECONDS = 0
    assert queries(api, "/v1/reports", o) == first


def test_a_change_of_the_permissions_of_a_role_is_seen_at_once(api):
    o = api.signup("Loja Papéis")
    body = {"code": "cores", "name": "Cores", "permissionCodes": ["colors.read"]}
    role = api.post("/v1/roles", body, o).expect(201)["id"]
    member = api.member(o, "seller")
    member_id = api.member_id(o, member.email)
    api.put("/v1/users/" + member_id, {"roleIds": [role], "status": "active"}, o).expect(200)
    api.get("/v1/colors", member).expect(200)
    api.post("/v1/colors", {"name": "Azul"}, member).problem(403, "forbidden")
    # The permissions of the role
    api.put("/v1/roles/" + role, body | {"permissionCodes": ["colors.read", "colors.create"]}, o).expect(204)
    api.post("/v1/colors", {"name": "Azul"}, member).expect(201)
    # The roles of the membership
    api.put("/v1/users/" + member_id, {"roleIds": [api.role_id(o, "seller")], "status": "active"}, o).expect(200)
    api.post("/v1/colors", {"name": "Verde"}, member).problem(403, "forbidden")
    # The status of the membership
    api.get("/v1/products", member).expect(200)
    roles = [api.role_id(o, "seller")]
    api.put("/v1/users/" + member_id, {"roleIds": roles, "status": "suspended"}, o).expect(200)
    api.get("/v1/products", member).problem(403, "membership_inactive")


def test_blocking_the_user_or_the_company_is_seen_at_once(api):
    op, _ = operator(api)
    o = api.signup("Loja Bloqueio")
    api.get("/v1/colors", o).expect(200)
    api.post(f"/v1/platform/users/{o.user_id}/block", {"reason": "Teste"}, op).expect(200)
    api.get("/v1/colors", o).problem(403, "membership_inactive")
    api.post(f"/v1/platform/users/{o.user_id}/unblock", None, op).expect(200)
    api.get("/v1/colors", o).expect(200)
    api.post(f"/v1/platform/companies/{o.company_id}/block", {"reason": "Teste"}, op).expect(200)
    api.get("/v1/colors", o).problem(403, "membership_inactive")
