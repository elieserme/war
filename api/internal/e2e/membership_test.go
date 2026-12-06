package e2e_test

// Invitations, members, roles and permissions (02 §5, 04 §2)

import (
	"slices"
	"sort"
	"testing"
)

func TestAnInvitedUserJoinsWithTheRole(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	address := email("vendedor")
	tok := api.invite(owner, address, "seller")
	// A second pending invitation to the same e-mail is refused
	seller := api.roleID(owner, "seller")
	api.post("/v1/users/invitations", M{"email": address, "roleIds": A{seller}}, owner).Problem(409, "duplicate")
	eq(t, s(t, api.get("/v1/users/invitations", owner).Expect(200), "[0].status"), "pending")
	preview := api.get("/v1/auth/invitations/"+tok, nil).Expect(200)
	eqJSON(t, at(preview, "hasAccount"), `false`)
	eq(t, s(t, preview, "companyName"), "Loja A")
	accept := "/v1/auth/invitations/" + tok + "/accept"
	api.post(accept, M{"name": "Vendedor", "password": "fraca"}, nil).Invalid("password")
	api.post(accept, M{"password": password}, nil).Invalid("name")
	auth := api.post(accept, M{"name": "Vendedor", "password": password}, nil).Expect(200)
	eqJSON(t, at(auth, "roles"), `["seller"]`)
	eq(t, s(t, auth, "company.id"), owner.CompanyID)
	api.post(accept, M{"name": "Vendedor", "password": password}, nil).Problem(404, "not_found")
	eq(t, s(t, api.get("/v1/users/invitations", owner).Expect(200), "[0].status"), "accepted")
}

func TestInvitationsCanBeResentAndRevoked(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	address := email("convidado")
	first := api.invite(o, address, "seller")
	id := s(t, api.get("/v1/users/invitations", o).Expect(200), "[0].id")
	api.send("POST", "/v1/users/invitations/"+id+"/resend", rawJSON("null"), o.Access).Expect(200)
	second := api.mailedToken(address, "invite")
	truth(t, first != second, "a new token")
	api.get("/v1/auth/invitations/"+first, nil).Expect(404)
	api.get("/v1/auth/invitations/"+second, nil).Expect(200)
	api.delete("/v1/users/invitations/"+id, o).Expect(204)
	api.get("/v1/auth/invitations/"+second, nil).Expect(404)
	body := api.send("POST", "/v1/users/invitations/"+id+"/resend", rawJSON("null"), o.Access).Problem(409, "conflict")
	eq(t, s(t, body, "detail"), "Este convite já foi revogado.")
	api.post("/v1/users/invitations", M{"email": "x@e2e.test", "roleIds": A{}}, o).Invalid("roleIds")
	api.post("/v1/users/invitations", M{"email": "x@e2e.test", "roleIds": A{uuidV7()}}, o).Problem(422, "invalid_reference")
	api.post("/v1/users/invitations", M{"email": o.Email, "roleIds": A{api.roleID(o, "admin")}}, o).Problem(409, "duplicate")
}

func TestPermissionsComeFromTheRoles(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	sl := api.member(owner, "seller")
	api.get("/v1/colors", sl).Expect(200)
	api.post("/v1/colors", M{"name": "blue", "rgb": "#00f"}, sl).Problem(403, "forbidden")
	api.get("/v1/colors/trash", sl).Expect(403)
	api.get("/v1/users", sl).Expect(403)
	api.post("/v1/roles", M{"code": "x", "name": "x"}, sl).Expect(403)
	permissions := all(t, at(api.get("/v1/auth/me", sl).Expect(200), "permissions"), "")
	truth(t, slices.Contains(permissions, "colors.read"), permissions)
	truth(t, !slices.Contains(permissions, "colors.create"), permissions)
	// A custom role applies at once (the access cache is invalidated on every change)
	editor := s(t, api.post("/v1/roles", M{"code": "color_editor", "name": "Editor de cores",
		"permissionCodes": A{"colors.read", "colors.create", "colors.read"}}, owner).Expect(201), "id")
	role := api.get("/v1/roles/"+editor, owner).Expect(200)
	eqJSON(t, at(role, "permissionCodes"), `["colors.create", "colors.read"]`)
	eqJSON(t, at(role, "isSystem"), `false`)
	api.post("/v1/roles", M{"code": "bad", "name": "Bad", "permissionCodes": A{"nope.read"}}, owner).Invalid("permissionCodes")
	api.post("/v1/roles", M{"code": "Bad Code", "name": "Bad"}, owner).Invalid("code")
	member := api.memberID(owner, sl.Email)
	api.put("/v1/users/"+member, M{"roleIds": A{api.roleID(owner, "seller"), editor}, "status": "active"}, owner).Expect(200)
	api.post("/v1/colors", M{"name": "blue", "rgb": "#00f"}, sl).Expect(201)
}

func TestSystemRolesAreProtected(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	eqList(t, all(t, api.get("/v1/roles?sort=code", o).Expect(200), "code"),
		"admin", "finance", "manager", "owner", "seller", "stock_keeper", "technician")
	seller := api.roleID(o, "seller")
	api.delete("/v1/roles/"+seller, o).Problem(409, "cannot_delete")
	ownerRole := api.roleID(o, "owner")
	api.put("/v1/roles/"+ownerRole, M{"code": "owner", "name": "Dono", "permissionCodes": A{}}, o).Problem(409, "conflict")
	api.put("/v1/roles/"+seller, M{"code": "vendedor", "name": "Vendedor"}, o).Invalid("code")
	// isSystem stays as it was
	api.put("/v1/roles/"+seller, M{"code": "seller", "name": "Vendas", "isSystem": false, "permissionCodes": A{"sales.read"}}, o).Expect(204)
	eqJSON(t, at(api.get("/v1/roles/"+seller, o).Expect(200), "isSystem"), `true`)
	modules := api.get("/v1/permissions", o).Expect(200)
	truth(t, slices.Contains(all(t, modules, "module"), "catalog"), "catalog")
	total := 0
	for _, m := range arr(t, modules) {
		total += len(arr(t, at(m, "permissions")))
	}
	eq(t, total, 173)
	for _, m := range arr(t, modules) {
		for _, p := range arr(t, at(m, "permissions")) {
			truth(t, at(p, "code") != "users.delete", "no users.delete")
		}
	}
}

func TestTheCompanyNeverLosesItsLastOwner(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	member := api.memberID(o, o.Email)
	admin := api.roleID(o, "admin")
	api.put("/v1/users/"+member, M{"roleIds": A{admin}, "status": "active"}, o).Problem(409, "last_owner")
	api.put("/v1/users/"+member, M{"roleIds": A{api.roleID(o, "owner")}, "status": "suspended"}, o).Problem(409, "last_owner")
	// Only an owner gives the owner role
	manager := api.member(o, "admin")
	seller := api.member(o, "seller")
	sellerMember := api.memberID(o, seller.Email)
	ownerRole := api.roleID(o, "owner")
	api.put("/v1/users/"+sellerMember, M{"roleIds": A{ownerRole}}, manager).Problem(403, "forbidden")
	api.put("/v1/users/"+sellerMember, M{"roleIds": A{ownerRole}}, o).Expect(200)
	// With two owners, one may step down
	api.put("/v1/users/"+member, M{"roleIds": A{admin}, "status": "active"}, o).Expect(200)
}

func TestASuspendedMemberLosesAccess(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	seller := api.member(owner, "seller")
	member := api.memberID(owner, seller.Email)
	roles := A{api.roleID(owner, "seller")}
	api.put("/v1/users/"+member, M{"roleIds": roles, "status": "suspended"}, owner).Expect(200)
	api.get("/v1/colors", seller).Problem(403, "membership_inactive")
	api.post("/v1/auth/refresh", M{"refreshToken": seller.Refresh}, nil).Expect(401)
	api.post("/v1/auth/signin", M{"email": seller.Email, "password": password}, nil).Problem(403, "membership_inactive")
	api.put("/v1/users/"+member, M{"roleIds": roles, "status": "gone"}, owner).Invalid("status")
}

// A member is never deleted: there is no DELETE, trash nor restore of users (nor a
// users.delete permission); someone leaves the company by being blocked, and comes back by
// being approved again, with the same roles and history.
func TestAMemberIsNeverDeletedOnlyBlocked(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	member := api.memberID(o, seller.Email)
	api.delete("/v1/users/"+member, o).Problem(405, "method_not_allowed")
	api.send("POST", "/v1/users/"+member+"/restore", rawJSON("null"), o.Access).Problem(404, "not_found")
	adminCodes := arr(t, at(api.get("/v1/roles/"+api.roleID(o, "admin"), o).Expect(200), "permissionCodes"))
	truth(t, slices.Contains(adminCodes, any("users.update")) && !slices.Contains(adminCodes, any("users.delete")), "admin without users.delete")
	roles := A{api.roleID(o, "seller")}
	api.put("/v1/users/"+member, M{"roleIds": roles, "status": "suspended"}, o).Expect(200)
	api.get("/v1/colors", seller).Problem(403, "membership_inactive")
	approved := api.put("/v1/users/"+member, M{"roleIds": roles, "status": "active"}, o).Expect(200)
	eqList(t, all(t, at(approved, "roles"), "code"), "seller")
	eqList(t, all(t, api.get("/v1/users/"+member+"/revisions", o).Expect(200), "type"), "create", "update", "update")
	api.get("/v1/users/"+uuidV7()+"/revisions", o).Problem(404, "not_found")
	api.signin(seller.Email, password)
}

func TestOneUserWorksForTwoCompanies(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	tok := api.invite(b, a.Email, "admin")
	eqJSON(t, at(api.get("/v1/auth/invitations/"+tok, nil).Expect(200), "hasAccount"), `true`)
	// An existing account accepts signed in as that user (or with its password)
	accept := "/v1/auth/invitations/" + tok + "/accept"
	api.post(accept, M{}, nil).Problem(401, "invalid_credentials")
	joined := api.post(accept, M{}, a).Expect(200)
	eq(t, s(t, joined, "company.id"), b.CompanyID)
	eqJSON(t, at(joined, "roles"), `["admin"]`)
	tenants := all(t, at(joined, "companies"), "tenantId")
	sort.Strings(tenants)
	expected := []string{a.CompanyID, b.CompanyID}
	sort.Strings(expected)
	eqList(t, tenants, expected...)
	access := s(t, joined, "accessToken")
	switched := api.send("POST", "/v1/auth/switch-tenant", M{"tenantId": a.CompanyID}, access).Expect(200)
	eq(t, s(t, switched, "company.id"), a.CompanyID)
	// The previous session was revoked by switch-tenant and cannot mint another session
	api.send("POST", "/v1/auth/switch-tenant", M{"tenantId": a.CompanyID}, access).Problem(401, "token_invalid")
	api.send("POST", "/v1/auth/switch-tenant", M{"tenantId": cnpj()}, s(t, switched, "accessToken")).Problem(403, "membership_inactive")
	signin := api.post("/v1/auth/signin", M{"email": a.Email, "password": password, "tenantId": b.CompanyID}, nil).Expect(200)
	eq(t, s(t, signin, "company.id"), b.CompanyID)
	// Without tenantId, the last one used
	last := api.post("/v1/auth/signin", M{"email": a.Email, "password": password}, nil).Expect(200)
	eq(t, s(t, last, "company.id"), b.CompanyID)
}

// Decimals travel as strings with the scale of their column (01 §5)
func TestDecimalsAreStrings(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	member := api.memberID(o, seller.Email)
	roles := A{api.roleID(o, "seller")}
	api.put("/v1/users/"+member, M{"roleIds": roles, "status": "active", "commissionPercent": "12.5"}, o).Expect(200)
	eq(t, s(t, api.get("/v1/users/"+member, o).Expect(200), "commissionPercent"), "12.5000")
	// A number is taken too
	api.put("/v1/users/"+member, M{"roleIds": roles, "status": "active", "commissionPercent": 7}, o).Expect(200)
	eq(t, s(t, api.get("/v1/users/"+member, o).Expect(200), "commissionPercent"), "7.0000")
	api.put("/v1/users/"+member, M{"roleIds": roles, "commissionPercent": "101"}, o).Invalid("commissionPercent")
	eq(t, len(arr(t, api.get("/v1/users", o).Expect(200))), 2)
}
