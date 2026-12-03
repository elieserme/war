"""Invitations, members, roles and permissions (docs/02 §5, docs/04 §2), from e2e/membership_test.go"""

from tests.conftest import PASSWORD, all_of, at, cnpj, email, s, uuid_v7


def test_an_invited_user_joins_with_the_role(api):
    owner = api.signup("Loja A")
    address = email("vendedor")
    token = api.invite(owner, address, "seller")
    # A second pending invitation to the same e-mail is refused
    seller = api.role_id(owner, "seller")
    api.post("/v1/users/invitations", {"email": address, "roleIds": [seller]}, owner).problem(409, "duplicate")
    assert s(api.get("/v1/users/invitations", owner).expect(200), "[0].status") == "pending"
    preview = api.get("/v1/auth/invitations/" + token).expect(200)
    assert at(preview, "hasAccount") is False
    assert s(preview, "companyName") == "Loja A"
    accept = f"/v1/auth/invitations/{token}/accept"
    api.post(accept, {"name": "Vendedor", "password": "fraca"}).invalid("password")
    api.post(accept, {"password": PASSWORD}).invalid("name")
    auth = api.post(accept, {"name": "Vendedor", "password": PASSWORD}).expect(200)
    assert at(auth, "roles") == ["seller"]
    assert s(auth, "company.id") == owner.company_id
    api.post(accept, {"name": "Vendedor", "password": PASSWORD}).problem(404, "not_found")
    assert s(api.get("/v1/users/invitations", owner).expect(200), "[0].status") == "accepted"


def test_invitations_can_be_resent_and_revoked(api):
    o = api.signup("Loja A")
    address = email("convidado")
    first = api.invite(o, address, "seller")
    id_ = s(api.get("/v1/users/invitations", o).expect(200), "[0].id")
    api.send("POST", f"/v1/users/invitations/{id_}/resend", raw="null", token=o.access).expect(200)
    second = api.mailed_token(address, "invite")
    assert first != second
    api.get("/v1/auth/invitations/" + first).expect(404)
    api.get("/v1/auth/invitations/" + second).expect(200)
    api.delete("/v1/users/invitations/" + id_, o).expect(204)
    api.get("/v1/auth/invitations/" + second).expect(404)
    body = api.send("POST", f"/v1/users/invitations/{id_}/resend", raw="null", token=o.access).problem(409, "conflict")
    assert s(body, "detail") == "Este convite já foi revogado."
    api.post("/v1/users/invitations", {"email": "x@e2e.test", "roleIds": []}, o).invalid("roleIds")
    api.post("/v1/users/invitations", {"email": "x@e2e.test", "roleIds": [uuid_v7()]}, o).problem(
        422, "invalid_reference"
    )
    api.post("/v1/users/invitations", {"email": o.email, "roleIds": [api.role_id(o, "admin")]}, o).problem(
        409, "duplicate"
    )


def test_permissions_come_from_the_roles(api):
    owner = api.signup("Loja A")
    sl = api.member(owner, "seller")
    api.get("/v1/colors", sl).expect(200)
    api.post("/v1/colors", {"name": "blue", "rgb": "#00f"}, sl).problem(403, "forbidden")
    api.get("/v1/colors/trash", sl).expect(403)
    api.get("/v1/users", sl).expect(403)
    api.post("/v1/roles", {"code": "x", "name": "x"}, sl).expect(403)
    permissions = at(api.get("/v1/auth/me", sl).expect(200), "permissions")
    assert "colors.read" in permissions
    assert "colors.create" not in permissions
    # A custom role applies at once
    editor = s(
        api.post(
            "/v1/roles",
            {
                "code": "color_editor",
                "name": "Editor de cores",
                "permissionCodes": ["colors.read", "colors.create", "colors.read"],
            },
            owner,
        ).expect(201),
        "id",
    )
    role = api.get("/v1/roles/" + editor, owner).expect(200)
    assert at(role, "permissionCodes") == ["colors.create", "colors.read"]
    assert at(role, "isSystem") is False
    api.post("/v1/roles", {"code": "bad", "name": "Bad", "permissionCodes": ["nope.read"]}, owner).invalid(
        "permissionCodes"
    )
    api.post("/v1/roles", {"code": "Bad Code", "name": "Bad"}, owner).invalid("code")
    member = api.member_id(owner, sl.email)
    api.put(
        "/v1/users/" + member, {"roleIds": [api.role_id(owner, "seller"), editor], "status": "active"}, owner
    ).expect(200)
    api.post("/v1/colors", {"name": "blue", "rgb": "#00f"}, sl).expect(201)


def test_system_roles_are_protected(api):
    o = api.signup("Loja A")
    assert all_of(api.get("/v1/roles?sort=code", o).expect(200), "code") == [
        "admin",
        "finance",
        "manager",
        "owner",
        "seller",
        "stock_keeper",
        "technician",
    ]
    seller = api.role_id(o, "seller")
    api.delete("/v1/roles/" + seller, o).problem(409, "cannot_delete")
    owner_role = api.role_id(o, "owner")
    api.put("/v1/roles/" + owner_role, {"code": "owner", "name": "Dono", "permissionCodes": []}, o).problem(
        409, "conflict"
    )
    api.put("/v1/roles/" + seller, {"code": "vendedor", "name": "Vendedor"}, o).invalid("code")
    # isSystem stays as it was
    api.put(
        "/v1/roles/" + seller,
        {"code": "seller", "name": "Vendas", "isSystem": False, "permissionCodes": ["sales.read"]},
        o,
    ).expect(204)
    assert at(api.get("/v1/roles/" + seller, o).expect(200), "isSystem") is True
    modules = api.get("/v1/permissions", o).expect(200)
    assert "catalog" in all_of(modules, "module")
    assert sum(len(m["permissions"]) for m in modules) == 167
    assert all(p["code"] != "users.delete" for m in modules for p in m["permissions"])


def test_the_company_never_loses_its_last_owner(api):
    o = api.signup("Loja A")
    member = api.member_id(o, o.email)
    admin = api.role_id(o, "admin")
    api.put("/v1/users/" + member, {"roleIds": [admin], "status": "active"}, o).problem(409, "last_owner")
    api.put("/v1/users/" + member, {"roleIds": [api.role_id(o, "owner")], "status": "suspended"}, o).problem(
        409, "last_owner"
    )
    # Only an owner gives the owner role
    manager = api.member(o, "admin")
    seller = api.member(o, "seller")
    seller_member = api.member_id(o, seller.email)
    owner_role = api.role_id(o, "owner")
    api.put("/v1/users/" + seller_member, {"roleIds": [owner_role]}, manager).problem(403, "forbidden")
    api.put("/v1/users/" + seller_member, {"roleIds": [owner_role]}, o).expect(200)
    # With two owners, one may step down
    api.put("/v1/users/" + member, {"roleIds": [admin], "status": "active"}, o).expect(200)


def test_a_suspended_member_loses_access(api):
    owner = api.signup("Loja A")
    seller = api.member(owner, "seller")
    member = api.member_id(owner, seller.email)
    roles = [api.role_id(owner, "seller")]
    api.put("/v1/users/" + member, {"roleIds": roles, "status": "suspended"}, owner).expect(200)
    api.get("/v1/colors", seller).problem(403, "membership_inactive")
    api.post("/v1/auth/refresh", {"refreshToken": seller.refresh}).expect(401)
    api.post("/v1/auth/signin", {"email": seller.email, "password": PASSWORD}).problem(403, "membership_inactive")
    api.put("/v1/users/" + member, {"roleIds": roles, "status": "gone"}, owner).invalid("status")


def test_a_member_is_never_deleted_only_blocked(api):
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    member = api.member_id(o, seller.email)
    api.delete("/v1/users/" + member, o).problem(405, "method_not_allowed")
    api.send("POST", f"/v1/users/{member}/restore", raw="null", token=o.access).problem(404, "not_found")
    admin_codes = at(api.get("/v1/roles/" + api.role_id(o, "admin"), o).expect(200), "permissionCodes")
    assert "users.update" in admin_codes and "users.delete" not in admin_codes
    roles = [api.role_id(o, "seller")]
    api.put("/v1/users/" + member, {"roleIds": roles, "status": "suspended"}, o).expect(200)
    api.get("/v1/colors", seller).problem(403, "membership_inactive")
    approved = api.put("/v1/users/" + member, {"roleIds": roles, "status": "active"}, o).expect(200)
    assert all_of(at(approved, "roles"), "code") == ["seller"]
    assert all_of(api.get(f"/v1/users/{member}/revisions", o).expect(200), "type") == ["create", "update", "update"]
    api.get(f"/v1/users/{uuid_v7()}/revisions", o).problem(404, "not_found")
    api.signin(seller.email, PASSWORD)


def test_one_user_works_for_two_companies(api):
    a, b = api.signup("Loja A"), api.signup("Loja B")
    token = api.invite(b, a.email, "admin")
    assert at(api.get("/v1/auth/invitations/" + token).expect(200), "hasAccount") is True
    # An existing account accepts signed in as that user (or with its password)
    accept = f"/v1/auth/invitations/{token}/accept"
    api.post(accept, {}).problem(401, "invalid_credentials")
    joined = api.post(accept, {}, a).expect(200)
    assert s(joined, "company.id") == b.company_id
    assert at(joined, "roles") == ["admin"]
    assert sorted(all_of(at(joined, "companies"), "tenantId")) == sorted([a.company_id, b.company_id])
    access = s(joined, "accessToken")
    switched = api.send("POST", "/v1/auth/switch-tenant", {"tenantId": a.company_id}, token=access).expect(200)
    assert s(switched, "company.id") == a.company_id
    api.send("POST", "/v1/auth/switch-tenant", {"tenantId": cnpj()}, token=access).problem(403, "membership_inactive")
    signin = api.post("/v1/auth/signin", {"email": a.email, "password": PASSWORD, "tenantId": b.company_id}).expect(200)
    assert s(signin, "company.id") == b.company_id
    # Without tenantId, the last one used
    last = api.post("/v1/auth/signin", {"email": a.email, "password": PASSWORD}).expect(200)
    assert s(last, "company.id") == b.company_id


def test_decimals_are_strings(api):
    """Decimals travel as strings with the scale of their column (docs/01 §5)"""
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    member = api.member_id(o, seller.email)
    roles = [api.role_id(o, "seller")]
    api.put("/v1/users/" + member, {"roleIds": roles, "status": "active", "commissionPercent": "12.5"}, o).expect(200)
    assert s(api.get("/v1/users/" + member, o).expect(200), "commissionPercent") == "12.5000"
    # A number is taken too
    api.put("/v1/users/" + member, {"roleIds": roles, "status": "active", "commissionPercent": 7}, o).expect(200)
    assert s(api.get("/v1/users/" + member, o).expect(200), "commissionPercent") == "7.0000"
    api.put("/v1/users/" + member, {"roleIds": roles, "commissionPercent": "101"}, o).invalid("commissionPercent")
    assert len(api.get("/v1/users", o).expect(200)) == 2


def test_registers_need_their_permissions(api):
    """From e2e/registers_test.go"""
    owner = api.signup("Loja A")
    seller = api.member(owner, "seller")
    api.get("/v1/units", seller).expect(200)
    api.post("/v1/units", {"code": "DZ", "description": "Dúzia"}, seller).problem(403, "forbidden")
    api.get("/v1/units/trash", seller).expect(403)
    api.get(f"/v1/units/{uuid_v7()}/revisions", seller).expect(403)
