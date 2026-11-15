package users

import (
	"context"
	"slices"
	"strconv"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/dbq"
)

// The routes of the users of a company. A "user" here is a membership: the link of a global
// user (the table custom_user, shared by every company) to this company, with its roles, stores
// and status. A membership is not a core.Spec because it joins the global user (name,
// e-mail) and writes its roles and stores in tables of their own; it still keeps its
// history, trash and restore, as a Spec does (members.go).
//
// Every write that changes what someone may do calls h.app.Accesses.Invalidate() after the
// commit: the access of a membership is cached for 60 s (core.Accesses), and this instance
// must not answer with the old one. Other replicas catch up when the cache expires.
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
	g.GET("/trash", h.trash)
	g.GET("/invitations", h.invitations)
	g.POST("/invitations", h.invite)
	g.POST("/invitations/:id/resend", h.resend)
	g.DELETE("/invitations/:id", h.revoke)
	g.GET("/:id", h.one)
	g.PUT("/:id", h.update)
	g.DELETE("/:id", h.remove)
	g.POST("/:id/restore", h.restore)
	g.GET("/:id/revisions", h.revisions)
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
			user = core.Obj("id", m.UserID.String(), "name", u.Name, "email", u.Email)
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

// start authenticates the caller, requires the permission and answers the company: the first
// steps of a route without a body
func (h *handlers) start(c fiber.Ctx, permission string) (*core.Caller, string, error) {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return nil, "", err
	}
	if err := caller.Require(permission); err != nil {
		return nil, "", err
	}
	tenant, err := caller.Company()
	return caller, tenant, err
}

// list is GET /v1/users: a page of the memberships, with their user
func (h *handlers) list(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.start(c, "users.read")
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
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("users.read"); err != nil {
		return err
	}
	tenant, err := caller.Company()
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
	if before.HasRole(core.OwnerRole) != ownerAfter && !callerOwner {
		return core.Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.")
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
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.Invalidate()
	return h.answer(c, tenant, id)
}

// remove is DELETE /v1/users/{id}: the user leaves the company (the membership goes to the
// trash); the global user and their other companies stay
func (h *handlers) remove(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("users.delete"); err != nil {
		return err
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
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
	if m.ActiveOwner() {
		if err := RequireOtherOwner(tx); err != nil {
			return err
		}
	}
	if err := Remove(tx, m); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.Invalidate()
	return core.NoContent(c)
}

// trash is GET /v1/users/trash: the memberships removed, from their history
func (h *handlers) trash(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.start(c, "users.delete")
	if err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	var revisions []core.Revision
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		revisions, total, err = core.Trash(ctx, q, Entity, page, size)
		return err
	}); err != nil {
		return err
	}
	items := []any{}
	for _, r := range revisions {
		items = append(items, r.JSON(r.Data))
	}
	return core.Page(c, origin, items, page, size, total)
}

// restore is POST /v1/users/{id}/restore: a removed membership back, with the roles and stores
// of its snapshot that still exist. 409 when the user is in the company again (invited after
// leaving).
func (h *handlers) restore(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("users.delete"); err != nil {
		return err
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if existing, err := Find(ctx, tx, id, false); err != nil {
		return err
	} else if existing != nil {
		return core.Conflict("conflict", "O registro já existe.")
	}
	snapshot, found, err := core.DeletedSnapshot(ctx, tx, Entity, id)
	if err != nil {
		return err
	}
	if !found {
		return core.NotFound()
	}
	m := FromSnapshot(snapshot)
	if m == nil {
		return core.NotFound()
	}
	member, err := dbq.New(tx).UserIsMember(ctx, dbq.UserIsMemberParams{TenantID: tx.Tenant, UserID: m.UserID})
	if err != nil {
		return core.DBErr(err)
	}
	if member {
		return core.Conflict("restore_conflict", "O usuário já faz parte da empresa.")
	}
	// The roles and stores of the snapshot that still exist
	if m.Roles, err = ExistingRoles(ctx, tx, roleIDs(m.Roles)); err != nil {
		return err
	}
	if m.StoreIDs, err = ExistingStores(ctx, tx, m.StoreIDs); err != nil {
		return err
	}
	if s := m.DefaultStoreID; s != nil && !slices.Contains(m.StoreIDs, *s) {
		found, err := ExistingStores(ctx, tx, []uuid.UUID{*s})
		if err != nil {
			return err
		}
		if len(found) == 0 {
			m.DefaultStoreID = nil
		}
	}
	if err := Insert(tx, m); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.Invalidate()
	return h.answer(c, tenant, id)
}

func (h *handlers) revisions(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("users.audit"); err != nil {
		return err
	}
	tenant, err := caller.Company()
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
	_, tenant, err := h.start(c, "users.read")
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
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("users.invite"); err != nil {
		return err
	}
	tenant, err := caller.Company()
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
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, inv.view())
}

func (h *handlers) revoke(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("users.invite"); err != nil {
		return err
	}
	tenant, err := caller.Company()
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
