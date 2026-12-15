package users

import (
	"context"
	"slices"
	"strconv"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/billing"
	"decisao/internal/core"
	"decisao/internal/dbq"
)

// The routes of the users of a company. A "user" here is a membership: the link of a global
// user (the table custom_user, shared by every company) to this company, with its roles, stores
// and status. A membership is not a core.Spec because it joins the global user (name,
// e-mail) and writes its roles and stores in tables of their own; it still keeps its
// history, as a Spec does (members.go).
//
// A membership is never deleted: someone leaves the company by being blocked (status
// suspended), which ends their sessions in it and keeps who did what in the history. There is
// no DELETE, trash nor restore of users, and no users.delete permission.
//
// Every write that changes what someone may do calls h.app.Accesses.Invalidate() after the
// commit: the access of a membership is cached for 60 s (core.Accesses), and this instance
// must not answer with the old one.
//
// The owner rules: only an owner gives or takes the owner role, and the company always keeps
// one active owner (RequireOtherOwner), so it can never be left without someone who can
// manage it.

type handlers struct{ app *core.App }

// Routes adds /v1/users, /v1/roles and /v1/permissions
func Routes(app *core.App, e *core.Router) {
	h := &handlers{app: app}
	g := e.Group("/v1/users")
	g.GET("", h.list)
	g.GET("/invitations", h.invitations)
	g.POST("/invitations", h.invite)
	g.POST("/invitations/:id/resend", h.resend)
	g.DELETE("/invitations/:id", h.revoke)
	g.GET("/:id", h.one)
	g.PUT("/:id", h.update)
	g.GET("/:id/revisions", h.revisions)
	g.POST("/:id/reset-mfa", h.resetMFA)
	g.POST("/:id/disable-social-login", h.disableSocialLogin)
	g.POST("/:id/enable-social-login", h.enableSocialLogin)
	core.Routes(app, e.Group("/v1/roles"), &RoleSpec)
	e.GET("/v1/permissions", h.permissions)
}

// ---- memberships

func views(ctx context.Context, db core.Querier, list []Membership) ([]any, error) {
	ids := make([]uuid.UUID, len(list))
	for i, m := range list {
		ids[i] = m.UserID
	}
	rows, err := dbq.New(db).UsersByIDs(ctx, ids)
	if err != nil {
		return nil, core.DBErr(err)
	}
	users := map[uuid.UUID]dbq.UsersByIDsRow{}
	for _, u := range rows {
		users[u.ID] = u
	}
	items := make([]any, 0, len(list))
	for _, m := range list {
		var user any
		if u, ok := users[m.UserID]; ok {
			socialProviders := u.SocialProviders
			if socialProviders == nil {
				socialProviders = []string{}
			}
			user = core.Obj("id", m.UserID.String(), "name", u.Name, "email", u.Email, "mfaEnabled", u.MfaEnabled,
				"socialLoginEnabled", u.SocialLoginEnabled, "socialProviders", socialProviders)
		}
		stores := []any{}
		for _, s := range m.StoreIDs {
			stores = append(stores, s.String())
		}
		items = append(items, core.Obj("id", m.ID.String(), "user", user, "roles", roleViews(m.Roles),
			"storeIds", stores, "status", m.Status, "isOwner", m.IsOwner, "jobTitle", m.JobTitle,
			"commissionPercent", core.Scaled(m.CommissionPercent, 4), "defaultStoreId", uuidJSON(m.DefaultStoreID),
			"joinedAt", core.Instant(m.JoinedAt)))
	}
	return items, nil
}

// answer is the membership as stored after a write
func (h *handlers) answer(c fiber.Ctx, tenant string, id uuid.UUID) error {
	ctx := c.Context()
	var item any
	err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		m, err := Find(ctx, q, id, false)
		if err != nil {
			return err
		}
		if m == nil {
			return core.NotFound()
		}
		items, err := views(ctx, q, []Membership{*m})
		if err == nil {
			item = items[0]
		}
		return err
	})
	if err != nil {
		return err
	}
	return core.OK(c, item)
}

// list is GET /v1/users: a page of the memberships, with their user
func (h *handlers) list(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.app.Start(c, "users.read")
	if err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	var items []any
	var total int64
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		list, n, err := Page(ctx, q, page, size)
		if err != nil {
			return err
		}
		total = n
		items, err = views(ctx, q, list)
		return err
	})
	if err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

func (h *handlers) one(c fiber.Ctx) error {
	_, tenant, id, err := h.app.StartWithID(c, "users.read", "id")
	if err != nil {
		return err
	}
	return h.answer(c, tenant, id)
}

type memberUpdate struct {
	RoleIDs           *[]uuid.UUID     `json:"roleIds"`
	StoreIDs          *[]uuid.UUID     `json:"storeIds"`
	Status            *string          `json:"status"`
	JobTitle          *string          `json:"jobTitle"`
	CommissionPercent *decimal.Decimal `json:"commissionPercent"`
	DefaultStoreID    *uuid.UUID       `json:"defaultStoreId"`
}

func text(p *string) any {
	if p == nil {
		return nil
	}
	return *p
}

func orEmpty(p *[]uuid.UUID) []uuid.UUID {
	if p == nil {
		return []uuid.UUID{}
	}
	return *p
}

func (u *memberUpdate) check() error {
	var e core.Errors
	if u.RoleIDs == nil {
		e.Add("roleIds", "não deve ser nulo")
	}
	if u.Status != nil && !core.Matches("active|suspended", *u.Status) {
		e.Add("status", "deve corresponder a \"active|suspended\"")
	}
	core.Check(&e, "jobTitle", text(u.JobTitle), []core.Rule{core.Max(255)})
	if p := u.CommissionPercent; p != nil {
		if p.IsNegative() {
			e.Add("commissionPercent", "deve ser maior que ou igual à 0")
		}
		if p.GreaterThan(decimal.NewFromInt(100)) {
			e.Add("commissionPercent", "deve ser menor que ou igual à 100")
		}
	}
	return e.Check()
}

func hasOwner(roles []RoleRef) bool {
	return slices.ContainsFunc(roles, func(r RoleRef) bool { return r.Code == core.OwnerRole })
}

// requireRoleSubset ensures a non-owner only assigns roles whose permissions the caller already holds.
func requireRoleSubset(tx *core.Tx, caller *core.Caller, roles []RoleRef) error {
	if caller.Access().Owner || len(roles) == 0 {
		return nil
	}
	rows, err := tx.Query(tx.Ctx(), "select distinct unnest(permission_codes) from role where tenant_id = $1 and id = any($2)",
		tx.Tenant, roleIDs(roles))
	if err != nil {
		return core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var code string
		if err := rows.Scan(&code); err != nil {
			return core.DBErr(err)
		}
		if !caller.Can(code) {
			return core.Forbidden("forbidden", "Você não pode atribuir perfis com permissões que não possui.")
		}
	}
	return core.DBErr(rows.Err())
}

// update is PUT /v1/users/{id}: the roles, stores, status and work data of a membership (the
// name and e-mail are the user's own, PUT /v1/auth/me). The roles are replaced as a whole.
// A suspended member has their sessions in the company ended at once (RevokeUserInCompany);
// the access tokens already issued still work until they expire.
func (h *handlers) update(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request memberUpdate
	if err := body.Parse("update", &request); err != nil {
		return err
	}
	if err := request.check(); err != nil {
		return err
	}
	if err := caller.Require("users.update"); err != nil {
		return err
	}
	callerOwner := caller.Access().Owner
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	before, err := Find(ctx, tx, id, true)
	if err != nil {
		return err
	}
	if before == nil {
		return core.NotFound()
	}
	roles, err := Roles(ctx, tx, orEmpty(request.RoleIDs), "roleIds")
	if err != nil {
		return err
	}
	ownerAfter := hasOwner(roles)
	if !callerOwner && before.HasRole(core.OwnerRole) {
		return core.Forbidden("forbidden", "Só um proprietário pode alterar um proprietário.")
	}
	if before.HasRole(core.OwnerRole) != ownerAfter && !callerOwner {
		return core.Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.")
	}
	if err := requireRoleSubset(tx, caller, roles); err != nil {
		return err
	}
	stores, err := Stores(ctx, tx, orEmpty(request.StoreIDs), "storeIds")
	if err != nil {
		return err
	}
	if s := request.DefaultStoreID; s != nil {
		found, err := ExistingStores(ctx, tx, []uuid.UUID{*s})
		if err != nil {
			return err
		}
		if len(found) == 0 {
			return core.InvalidReference("defaultStoreId")
		}
	}
	status := before.Status
	if request.Status != nil {
		status = *request.Status
	}
	if before.ActiveOwner() && !(ownerAfter && status == "active") {
		if err := RequireOtherOwner(tx); err != nil {
			return err
		}
	}
	after := *before
	after.Roles, after.StoreIDs, after.Status = roles, stores, status
	after.JobTitle, after.DefaultStoreID = request.JobTitle, request.DefaultStoreID
	after.CommissionPercent = decimal.New(0, -4)
	if request.CommissionPercent != nil {
		after.CommissionPercent = request.CommissionPercent.RoundBank(4)
	}
	if err := Update(tx, before, &after); err != nil {
		return err
	}
	if after.Status != "active" {
		if err := RevokeUserInCompany(tx, after.UserID); err != nil {
			return err
		}
	} else if before.Status != "active" {
		// Active again: one more user of the plan
		if err := billing.CheckUsers(tx); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.InvalidateTenant(tenant)
	return h.answer(c, tenant, id)
}

func (h *handlers) revisions(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, id, err := h.app.StartWithID(c, "users.audit", "id")
	if err != nil {
		return err
	}
	var revisions []core.Revision
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		revisions, err = core.Revisions(ctx, q, Entity, id)
		return err
	}); err != nil {
		return err
	}
	if len(revisions) == 0 {
		return core.NotFound()
	}
	items := []any{}
	for _, r := range revisions {
		items = append(items, r.JSON(r.Data))
	}
	return core.OK(c, items)
}

// ---- invitations

type invitation struct {
	ID                 uuid.UUID
	Email              string
	Name               *string
	RoleIDs, StoreIDs  []uuid.UUID
	Status             string
	ExpiresAt, Created time.Time
	AcceptedAt         *time.Time
}

// A pending one past its expiry reads as expired
func (i *invitation) currentStatus() string {
	if i.Status == "pending" && !i.ExpiresAt.After(core.Now()) {
		return "expired"
	}
	return i.Status
}

func ids(list []uuid.UUID) []any {
	out := []any{}
	for _, id := range list {
		out = append(out, id.String())
	}
	return out
}

func (i *invitation) view() *core.Object {
	return core.Obj("id", i.ID.String(), "email", i.Email, "name", i.Name, "roleIds", ids(i.RoleIDs),
		"storeIds", ids(i.StoreIDs), "status", i.currentStatus(), "expiresAt", core.Instant(i.ExpiresAt),
		"createdAt", core.Instant(i.Created), "acceptedAt", core.InstantPtr(i.AcceptedAt))
}

func findInvitation(tx *core.Tx, id uuid.UUID) (*invitation, error) {
	r, err := dbq.New(tx).InvitationForUpdate(tx.Ctx(), dbq.InvitationForUpdateParams{CompanyID: tx.Tenant, ID: id})
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &invitation{ID: r.ID, Email: r.Email, Name: r.Name, RoleIDs: r.RoleIds, StoreIDs: r.StoreIds,
		Status: r.Status, ExpiresAt: r.ExpiresAt, Created: r.CreatedAt, AcceptedAt: r.AcceptedAt}, nil
}

func (h *handlers) invitations(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.app.Start(c, "users.read")
	if err != nil {
		return err
	}
	var rows []dbq.InvitationsRow
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		rows, err = dbq.New(q).Invitations(ctx, tenant)
		return core.DBErr(err)
	}); err != nil {
		return err
	}
	items := []any{}
	for _, r := range rows {
		i := invitation{ID: r.ID, Email: r.Email, Name: r.Name, RoleIDs: r.RoleIds, StoreIDs: r.StoreIds,
			Status: r.Status, ExpiresAt: r.ExpiresAt, Created: r.CreatedAt, AcceptedAt: r.AcceptedAt}
		items = append(items, i.view())
	}
	return core.OK(c, items)
}

type invitationRequest struct {
	Email    *string      `json:"email"`
	Name     *string      `json:"name"`
	RoleIDs  *[]uuid.UUID `json:"roleIds"`
	StoreIDs *[]uuid.UUID `json:"storeIds"`
}

// send gives the invitation a new token and expiry, and e-mails the link; the old link
// stops working
func send(tx *core.Tx, id uuid.UUID, email string, name *string) error {
	settings := tx.App.Settings
	token := core.OpaqueToken()
	hours := settings.InviteTTLHours
	q := dbq.New(tx)
	ctx := tx.Ctx()
	if err := q.SetInvitationToken(ctx, dbq.SetInvitationTokenParams{TokenHash: core.OpaqueHash(token),
		ExpiresAt: tx.Now.Add(time.Duration(hours) * time.Hour), ID: id}); err != nil {
		return core.DBErr(err)
	}
	tradeName, err := q.CompanyTradeName(ctx, tx.Tenant)
	if err != nil {
		return core.DBErr(err)
	}
	payload := map[string]string{"name": "", "company": tradeName,
		"link": settings.WebURL + "/auth/accept-invite?token=" + token, "hours": strconv.FormatInt(int64(hours), 10)}
	if name != nil {
		payload["name"] = *name
	}
	return core.Enqueue(tx, tx.Tenant, email, "invite", payload)
}

func (h *handlers) invite(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request invitationRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "email", text(request.Email), []core.Rule{core.NotBlank, core.Email, core.Max(255)})
	core.Check(&e, "name", text(request.Name), []core.Rule{core.Max(255)})
	if request.RoleIDs == nil || len(*request.RoleIDs) == 0 {
		e.Add("roleIds", "não deve estar vazio")
	}
	if err := e.Check(); err != nil {
		return err
	}
	if err := caller.Require("users.invite"); err != nil {
		return err
	}
	callerOwner := caller.Access().Owner
	email := core.NormalizeEmail(*request.Email)
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	roles, err := Roles(ctx, tx, orEmpty(request.RoleIDs), "roleIds")
	if err != nil {
		return err
	}
	if hasOwner(roles) && !callerOwner {
		return core.Forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.")
	}
	if err := requireRoleSubset(tx, caller, roles); err != nil {
		return err
	}
	stores, err := Stores(ctx, tx, orEmpty(request.StoreIDs), "storeIds")
	if err != nil {
		return err
	}
	q := dbq.New(tx)
	member, err := q.EmailIsMember(ctx, dbq.EmailIsMemberParams{Email: email, CompanyID: tenant})
	if err != nil {
		return core.DBErr(err)
	}
	if member {
		return core.Conflict("duplicate", "Este e-mail já faz parte da empresa.")
	}
	live, err := q.LiveInvitation(ctx, dbq.LiveInvitationParams{CompanyID: tenant, Email: email})
	if err != nil {
		return core.DBErr(err)
	}
	if live {
		return core.Conflict("duplicate", "Já existe um convite pendente para este e-mail.")
	}
	if err := q.ExpirePendingInvitations(ctx, dbq.ExpirePendingInvitationsParams{CompanyID: tenant, Email: email}); err != nil {
		return core.DBErr(err)
	}
	id := core.NewID()
	if err := q.InsertInvitation(ctx, dbq.InsertInvitationParams{ID: id, CompanyID: tenant, Email: email,
		Name: request.Name, RoleIds: roleIDs(roles), StoreIds: stores, TokenHash: core.OpaqueHash(core.OpaqueToken()),
		Now: tx.Now, CreatedBy: &caller.UserID}); err != nil {
		return core.DBErr(err)
	}
	if err := send(tx, id, email, request.Name); err != nil {
		return err
	}
	// The invitation counts as a user once it has its expiry
	if err := billing.CheckUsers(tx); err != nil {
		return err
	}
	inv, err := findInvitation(tx, id)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.JSONStatus(c, 201, inv.view())
}

func (h *handlers) resend(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "users.invite", "id")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	inv, err := findInvitation(tx, id)
	if err != nil {
		return err
	}
	expired := inv.currentStatus() == "expired"
	switch inv.currentStatus() {
	case "pending", "expired":
	case "accepted":
		return core.Conflict("conflict", "Este convite já foi aceito.")
	default:
		return core.Conflict("conflict", "Este convite já foi revogado.")
	}
	if err := send(tx, id, inv.Email, inv.Name); err != nil {
		return err
	}
	if inv, err = findInvitation(tx, id); err != nil {
		return err
	}
	// An expired invitation pending again counts once more
	if expired {
		if err := billing.CheckUsers(tx); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, inv.view())
}

func (h *handlers) revoke(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "users.invite", "id")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	inv, err := findInvitation(tx, id)
	if err != nil {
		return err
	}
	if inv.Status == "accepted" {
		return core.Conflict("conflict", "Este convite já foi aceito.")
	}
	if err := dbq.New(tx).RevokeInvitation(ctx, id); err != nil {
		return core.DBErr(err)
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

// resetMFA is POST /v1/users/{id}/reset-mfa: an owner turns off the second factor of a member
// who lost the phone and the recovery codes (02 §5.6). The member's sessions end, they hear of
// it by e-mail, and it goes to the history of the membership. Only an owner; not on oneself
// (that is /auth/mfa/disable, with a code); 409 mfa_disabled when it is not on.
func (h *handlers) resetMFA(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "users.update", "id")
	if err != nil {
		return err
	}
	if !caller.Access().Owner {
		return core.Forbidden("forbidden", "Só um proprietário pode desativar o segundo fator de outro usuário.")
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	m, err := Find(ctx, tx, id, true)
	if err != nil {
		return err
	}
	if m == nil {
		return core.NotFound()
	}
	if m.Status != "active" {
		return core.Conflict("membership_inactive", "Só para um usuário ativo na empresa.")
	}
	if m.UserID == caller.UserID {
		return core.Conflict("self", "Para desativar o seu segundo fator, use Minha conta > Segurança.")
	}
	var otherCompany bool
	if err := tx.Row("select exists (select 1 from user_company where user_id = $1 and company_id <> $2 and status = 'active')",
		m.UserID, tenant).Scan(&otherCompany); err != nil {
		return core.DBErr(err)
	}
	if otherCompany {
		return core.Forbidden("multi_company_user",
			"Este usuário pertence a mais de uma empresa; o segundo fator só pode ser redefinido pelo próprio usuário ou pelo suporte da plataforma.")
	}
	was, err := core.ResetMFA(tx, m.UserID)
	if err != nil {
		return err
	}
	if !was {
		return core.Conflict("mfa_disabled", "O segundo fator deste usuário não está ativo.")
	}
	if err := tx.Audit(Entity, m.ID, core.RevUpdate, m.Snapshot().Set("mfaResetAt", core.Instant(tx.Now))); err != nil {
		return err
	}
	var name, email, owner string
	if err := tx.Row("select name, email from custom_user where id = $1", m.UserID).Scan(&name, &email); err != nil {
		return core.DBErr(err)
	}
	if err := tx.Row("select name from custom_user where id = $1", caller.UserID).Scan(&owner); err != nil {
		return core.DBErr(err)
	}
	company, err := dbq.New(tx).CompanyTradeName(ctx, tenant)
	if err != nil {
		return core.DBErr(err)
	}
	if err := core.Enqueue(tx, tenant, email, "mfa_disabled", map[string]string{"name": name,
		"by": owner + ", proprietário de " + company, "link": tx.App.Settings.WebURL + "/account/security"}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, tenant, id)
}

// socialMember is the active membership of the path for an owner turning the sign in with Google
// and Apple of its user off or on (02 §5.7); the transaction is open in the company
func (h *handlers) socialMember(c fiber.Ctx) (*core.Caller, string, *core.Tx, *Membership, error) {
	caller, tenant, id, err := h.app.StartWithID(c, "users.update", "id")
	if err != nil {
		return nil, "", nil, nil, err
	}
	if !caller.Access().Owner {
		return nil, "", nil, nil, core.Forbidden("forbidden", "Só um proprietário pode mudar o login com Google e Apple de um usuário.")
	}
	tx, err := core.Begin(c.Context(), h.app, tenant, caller.UserID)
	if err != nil {
		return nil, "", nil, nil, err
	}
	m, err := Find(c.Context(), tx, id, true)
	if err == nil && m == nil {
		err = core.NotFound()
	}
	if err == nil && m.Status != "active" {
		err = core.Conflict("membership_inactive", "Só para um usuário ativo na empresa.")
	}
	if err != nil {
		tx.Close()
		return nil, "", nil, nil, err
	}
	return caller, tenant, tx, m, nil
}

// socialMail e-mails the member that the owner turned the sign in with the providers off or on
func socialMail(tx *core.Tx, tenant string, caller *core.Caller, m *Membership, template string) error {
	var name, email, owner string
	if err := tx.Row("select name, email from custom_user where id = $1", m.UserID).Scan(&name, &email); err != nil {
		return core.DBErr(err)
	}
	if err := tx.Row("select name from custom_user where id = $1", caller.UserID).Scan(&owner); err != nil {
		return core.DBErr(err)
	}
	company, err := dbq.New(tx).CompanyTradeName(tx.Ctx(), tenant)
	if err != nil {
		return core.DBErr(err)
	}
	return core.Enqueue(tx, tenant, email, template, map[string]string{"name": name,
		"by": owner + ", proprietário de " + company, "link": tx.App.Settings.WebURL + "/account/security"})
}

// disableSocialLogin is POST /v1/users/{id}/disable-social-login: an owner turns off the sign in
// with Google and Apple of a member, at their request or for the safety of the company (02
// §5.7). The accounts linked are unlinked, the member's sessions end (but the owner's own, on
// oneself), they hear of it by e-mail and it goes to the history of the membership. Only an
// owner; 409 social_login_disabled when it is off already.
func (h *handlers) disableSocialLogin(c fiber.Ctx) error {
	caller, tenant, tx, m, err := h.socialMember(c)
	if err != nil {
		return err
	}
	defer tx.Close()
	var kept *uuid.UUID
	if m.UserID == caller.UserID {
		kept = caller.SessionID
	}
	was, err := core.DisableSocialLogin(tx, m.UserID, "owner", kept)
	if err != nil {
		return err
	}
	if !was {
		return core.Conflict("social_login_disabled", "O login com Google e Apple deste usuário já está desativado.")
	}
	if err := tx.Audit(Entity, m.ID, core.RevUpdate, m.Snapshot().Set("socialLoginDisabledAt", core.Instant(tx.Now))); err != nil {
		return err
	}
	if err := socialMail(tx, tenant, caller, m, "social_login_disabled"); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, tenant, m.ID)
}

// enableSocialLogin is POST /v1/users/{id}/enable-social-login: an owner turns it on again. Not
// for a user of other companies too (403 multi_company_user: the user or the support), nor when
// the support turned it off (403 social_login_disabled_by_platform); 409 social_login_enabled
// when it is on.
func (h *handlers) enableSocialLogin(c fiber.Ctx) error {
	caller, tenant, tx, m, err := h.socialMember(c)
	if err != nil {
		return err
	}
	defer tx.Close()
	var otherCompany bool
	if err := tx.Row("select exists (select 1 from user_company where user_id = $1 and company_id <> $2 and status = 'active')",
		m.UserID, tenant).Scan(&otherCompany); err != nil {
		return core.DBErr(err)
	}
	if otherCompany {
		return core.Forbidden("multi_company_user",
			"Este usuário pertence a mais de uma empresa; o login com Google e Apple só pode ser reativado pelo suporte da plataforma.")
	}
	if err := core.EnableSocialLogin(tx, m.UserID, false); err != nil {
		return err
	}
	if err := tx.Audit(Entity, m.ID, core.RevUpdate, m.Snapshot().Set("socialLoginEnabledAt", core.Instant(tx.Now))); err != nil {
		return err
	}
	if err := socialMail(tx, tenant, caller, m, "social_login_enabled"); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, tenant, m.ID)
}
