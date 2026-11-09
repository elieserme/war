package users

import (
	"context"
	"net/http"
	"slices"
	"strconv"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/dbq"
)

type handlers struct{ app *core.App }

// Routes adds /v1/users, /v1/roles and /v1/permissions
func Routes(app *core.App, api huma.API) {
	h := &handlers{app: app}
	const base, tag = "/v1/users", "Users"
	op := core.Op
	huma.Register(api, op(http.MethodGet, base, "list-users", tag, "Os membros da empresa", core.Auth("users.read")), h.list)
	snapshot := &huma.Schema{Type: "object", AdditionalProperties: true,
		Description: "O membro como o histórico o guarda: roles e stores, userId, status, isOwner, ..."}
	api.OpenAPI().Components.Schemas.Map()["MemberSnapshot"] = snapshot
	revisions := core.ListOf(core.RevisionSchema(api, &huma.Schema{Ref: "#/components/schemas/MemberSnapshot"}))
	huma.Register(api, op(http.MethodGet, base+"/trash", "trash-users", tag,
		"Lixeira: os membros removidos, com a revisão da remoção", core.Auth("users.delete"),
		core.Responds(http.StatusOK, revisions)), h.trash)
	huma.Register(api, op(http.MethodGet, base+"/invitations", "list-invitations-users", tag, "Os convites",
		core.Auth("users.read")), h.invitations)
	huma.Register(api, op(http.MethodPost, base+"/invitations", "create-invitations-users", tag,
		"Convida por e-mail", core.Auth("users.invite"), core.Answers(http.StatusConflict),
		func(op *huma.Operation) { op.DefaultStatus = http.StatusCreated }), h.invite)
	huma.Register(api, op(http.MethodPost, base+"/invitations/{id}/resend", "resend-invitations-users", tag,
		"Reenvia o convite com um link novo", core.Auth("users.invite"),
		core.Answers(http.StatusNotFound, http.StatusConflict)), h.resend)
	huma.Register(api, op(http.MethodDelete, base+"/invitations/{id}", "delete-invitations-users", tag,
		"Revoga o convite", core.Auth("users.invite"), core.Answers(http.StatusNotFound, http.StatusConflict),
		func(op *huma.Operation) { op.DefaultStatus = http.StatusNoContent }), h.revoke)
	huma.Register(api, op(http.MethodGet, base+"/{id}", "get-users", tag, "Um membro", core.Auth("users.read"),
		core.Answers(http.StatusNotFound)), h.one)
	huma.Register(api, op(http.MethodPut, base+"/{id}", "put-users", tag, "Altera os perfis, lojas e dados do membro",
		core.Auth("users.update"), core.Answers(http.StatusNotFound, http.StatusConflict)), h.update)
	huma.Register(api, op(http.MethodDelete, base+"/{id}", "delete-users", tag, "Remove o membro da empresa",
		core.Auth("users.delete"), core.Answers(http.StatusNotFound, http.StatusConflict),
		func(op *huma.Operation) { op.DefaultStatus = http.StatusNoContent }), h.remove)
	huma.Register(api, op(http.MethodPost, base+"/{id}/restore", "restore-users", tag, "Restaura o membro removido",
		core.Auth("users.delete"), core.Answers(http.StatusNotFound, http.StatusConflict)), h.restore)
	huma.Register(api, op(http.MethodGet, base+"/{id}/revisions", "revisions-users", tag, "Histórico do membro",
		core.Auth("users.audit"), core.Answers(http.StatusNotFound), core.Responds(http.StatusOK, revisions)), h.revisions)
	core.Routes(app, api, "/v1/roles", &RoleSpec)
	huma.Register(api, op(http.MethodGet, "/v1/permissions", "list-permissions", "Roles",
		"O catálogo de permissões, por módulo", core.Auth("roles.read")), h.permissions)
}

// ---- memberships

// MemberUser is the user of a membership
type MemberUser struct {
	ID    uuid.UUID `json:"id"`
	Name  string    `json:"name"`
	Email string    `json:"email"`
}

// Member is a membership: the user in the company
type Member struct {
	ID                uuid.UUID   `json:"id"`
	User              *MemberUser `json:"user"`
	Roles             []RoleView  `json:"roles"`
	StoreIDs          []uuid.UUID `json:"storeIds" doc:"Vazio: todas as lojas"`
	Status            string      `json:"status" enum:"active,suspended"`
	IsOwner           bool        `json:"isOwner"`
	JobTitle          *string     `json:"jobTitle"`
	CommissionPercent string      `json:"commissionPercent" doc:"Com 4 casas"`
	DefaultStoreID    *uuid.UUID  `json:"defaultStoreId" nullable:"true"`
	JoinedAt          string      `json:"joinedAt" format:"date-time"`
}

func views(ctx context.Context, db core.Querier, list []Membership) ([]Member, error) {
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
	items := make([]Member, 0, len(list))
	for _, m := range list {
		member := Member{ID: m.ID, Roles: roleViews(m.Roles), StoreIDs: m.StoreIDs, Status: m.Status,
			IsOwner: m.IsOwner, JobTitle: m.JobTitle, CommissionPercent: core.Scaled(m.CommissionPercent, 4),
			DefaultStoreID: m.DefaultStoreID, JoinedAt: core.Instant(m.JoinedAt)}
		if member.StoreIDs == nil {
			member.StoreIDs = []uuid.UUID{}
		}
		if u, ok := users[m.UserID]; ok {
			member.User = &MemberUser{ID: m.UserID, Name: u.Name, Email: u.Email}
		}
		items = append(items, member)
	}
	return items, nil
}

// answer is the membership as stored after a write
func (h *handlers) answer(ctx context.Context, tenant string, id uuid.UUID) (*core.Out[Member], error) {
	var item Member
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
		return nil, err
	}
	return core.Typed(item), nil
}

func tenantOf(ctx context.Context) (*core.Caller, string, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	return caller, tenant, err
}

func (h *handlers) list(ctx context.Context, in *core.PageParams) (*core.PageOf[Member], error) {
	_, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	var items []Member
	var total int64
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		list, n, err := Page(ctx, q, in.Page, in.Size)
		if err != nil {
			return err
		}
		total = n
		items, err = views(ctx, q, list)
		return err
	})
	if err != nil {
		return nil, err
	}
	return core.NewPage(ctx, *in, items, total), nil
}

func (h *handlers) one(ctx context.Context, in *core.ID) (*core.Out[Member], error) {
	_, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	return h.answer(ctx, tenant, in.ID)
}

type updateInput struct {
	core.ID
	Body struct {
		RoleIDs           []uuid.UUID      `json:"roleIds"`
		StoreIDs          []uuid.UUID      `json:"storeIds,omitempty" doc:"Vazio: todas as lojas"`
		Status            *string          `json:"status,omitempty" nullable:"true" enum:"active,suspended" doc:"O atual quando não dado"`
		JobTitle          *string          `json:"jobTitle,omitempty" nullable:"true" maxLength:"255"`
		CommissionPercent *decimal.Decimal `json:"commissionPercent,omitempty" nullable:"true" doc:"De 0 a 100"`
		DefaultStoreID    *uuid.UUID       `json:"defaultStoreId,omitempty" nullable:"true"`
	}
}

func hasOwner(roles []RoleRef) bool {
	return slices.ContainsFunc(roles, func(r RoleRef) bool { return r.Code == core.OwnerRole })
}

func orEmpty(list []uuid.UUID) []uuid.UUID {
	if list == nil {
		return []uuid.UUID{}
	}
	return list
}

func (h *handlers) update(ctx context.Context, in *updateInput) (*core.Out[Member], error) {
	request := in.Body
	if p := request.CommissionPercent; p != nil {
		var e core.Errors
		if p.IsNegative() {
			e.Add("commissionPercent", "deve ser maior que ou igual à 0")
		}
		if p.GreaterThan(decimal.NewFromInt(100)) {
			e.Add("commissionPercent", "deve ser menor que ou igual à 100")
		}
		if err := e.Check(); err != nil {
			return nil, err
		}
	}
	id := in.ID.ID
	caller, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	callerOwner := caller.Access().Owner
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	before, err := Find(ctx, tx, id, true)
	if err != nil {
		return nil, err
	}
	if before == nil {
		return nil, core.NotFound()
	}
	roles, err := Roles(ctx, tx, orEmpty(request.RoleIDs), "roleIds")
	if err != nil {
		return nil, err
	}
	ownerAfter := hasOwner(roles)
	if before.HasRole(core.OwnerRole) != ownerAfter && !callerOwner {
		return nil, core.Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.")
	}
	stores, err := Stores(ctx, tx, orEmpty(request.StoreIDs), "storeIds")
	if err != nil {
		return nil, err
	}
	if s := request.DefaultStoreID; s != nil {
		found, err := ExistingStores(ctx, tx, []uuid.UUID{*s})
		if err != nil {
			return nil, err
		}
		if len(found) == 0 {
			return nil, core.InvalidReference("defaultStoreId")
		}
	}
	status := before.Status
	if request.Status != nil {
		status = *request.Status
	}
	if before.ActiveOwner() && !(ownerAfter && status == "active") {
		if err := RequireOtherOwner(tx); err != nil {
			return nil, err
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
		return nil, err
	}
	if after.Status != "active" {
		if err := RevokeUserInCompany(tx, after.UserID); err != nil {
			return nil, err
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	h.app.Accesses.Invalidate()
	return h.answer(ctx, tenant, id)
}

func (h *handlers) remove(ctx context.Context, in *core.ID) (*struct{}, error) {
	caller, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	m, err := Find(ctx, tx, in.ID, true)
	if err != nil {
		return nil, err
	}
	if m == nil {
		return nil, core.NotFound()
	}
	if m.ActiveOwner() {
		if err := RequireOtherOwner(tx); err != nil {
			return nil, err
		}
	}
	if err := Remove(tx, m); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	h.app.Accesses.Invalidate()
	return nil, nil
}

func (h *handlers) trash(ctx context.Context, in *core.PageParams) (*core.RecordPage, error) {
	_, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	var revisions []core.Revision
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		revisions, total, err = core.Trash(ctx, q, Entity, in.Page, in.Size)
		return err
	}); err != nil {
		return nil, err
	}
	items := []any{}
	for _, r := range revisions {
		items = append(items, r.JSON(r.Data))
	}
	return core.NewRecordPage(ctx, *in, items, total), nil
}

func (h *handlers) restore(ctx context.Context, in *core.ID) (*core.Out[Member], error) {
	id := in.ID
	caller, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	if existing, err := Find(ctx, tx, id, false); err != nil {
		return nil, err
	} else if existing != nil {
		return nil, core.Conflict("conflict", "O registro já existe.")
	}
	snapshot, found, err := core.DeletedSnapshot(ctx, tx, Entity, id)
	if err != nil {
		return nil, err
	}
	if !found {
		return nil, core.NotFound()
	}
	m := FromSnapshot(snapshot)
	if m == nil {
		return nil, core.NotFound()
	}
	member, err := dbq.New(tx).UserIsMember(ctx, m.UserID)
	if err != nil {
		return nil, core.DBErr(err)
	}
	if member {
		return nil, core.Conflict("restore_conflict", "O usuário já faz parte da empresa.")
	}
	// The roles and stores of the snapshot that still exist
	if m.Roles, err = ExistingRoles(ctx, tx, roleIDs(m.Roles)); err != nil {
		return nil, err
	}
	if m.StoreIDs, err = ExistingStores(ctx, tx, m.StoreIDs); err != nil {
		return nil, err
	}
	if s := m.DefaultStoreID; s != nil && !slices.Contains(m.StoreIDs, *s) {
		found, err := ExistingStores(ctx, tx, []uuid.UUID{*s})
		if err != nil {
			return nil, err
		}
		if len(found) == 0 {
			m.DefaultStoreID = nil
		}
	}
	if err := Insert(tx, m); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	h.app.Accesses.Invalidate()
	return h.answer(ctx, tenant, id)
}

func (h *handlers) revisions(ctx context.Context, in *core.ID) (*core.Raw, error) {
	_, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	var revisions []core.Revision
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		revisions, err = core.Revisions(ctx, q, Entity, in.ID)
		return err
	}); err != nil {
		return nil, err
	}
	if len(revisions) == 0 {
		return nil, core.NotFound()
	}
	items := []any{}
	for _, r := range revisions {
		items = append(items, r.JSON(r.Data))
	}
	return core.Reply(items), nil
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

// Invitation is an invitation to the company
type Invitation struct {
	ID         uuid.UUID   `json:"id"`
	Email      string      `json:"email"`
	Name       *string     `json:"name"`
	RoleIDs    []uuid.UUID `json:"roleIds"`
	StoreIDs   []uuid.UUID `json:"storeIds"`
	Status     string      `json:"status" enum:"pending,accepted,revoked,expired"`
	ExpiresAt  string      `json:"expiresAt" format:"date-time"`
	CreatedAt  string      `json:"createdAt" format:"date-time"`
	AcceptedAt *string     `json:"acceptedAt" format:"date-time"`
}

func (i *invitation) view() Invitation {
	v := Invitation{ID: i.ID, Email: i.Email, Name: i.Name, RoleIDs: orEmpty(i.RoleIDs), StoreIDs: orEmpty(i.StoreIDs),
		Status: i.currentStatus(), ExpiresAt: core.Instant(i.ExpiresAt), CreatedAt: core.Instant(i.Created)}
	if i.AcceptedAt != nil {
		at := core.Instant(*i.AcceptedAt)
		v.AcceptedAt = &at
	}
	return v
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

func (h *handlers) invitations(ctx context.Context, _ *struct{}) (*core.Out[[]Invitation], error) {
	_, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	var rows []dbq.InvitationsRow
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		rows, err = dbq.New(q).Invitations(ctx, tenant)
		return core.DBErr(err)
	}); err != nil {
		return nil, err
	}
	items := []Invitation{}
	for _, r := range rows {
		i := invitation{ID: r.ID, Email: r.Email, Name: r.Name, RoleIDs: r.RoleIds, StoreIDs: r.StoreIds,
			Status: r.Status, ExpiresAt: r.ExpiresAt, Created: r.CreatedAt, AcceptedAt: r.AcceptedAt}
		items = append(items, i.view())
	}
	return core.Typed(items), nil
}

type inviteInput struct {
	Body struct {
		Email    string      `json:"email" format:"email" maxLength:"255"`
		Name     *string     `json:"name,omitempty" nullable:"true" maxLength:"255"`
		RoleIDs  []uuid.UUID `json:"roleIds" minItems:"1"`
		StoreIDs []uuid.UUID `json:"storeIds,omitempty" doc:"Vazio: todas as lojas"`
	}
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

func (h *handlers) invite(ctx context.Context, in *inviteInput) (*core.Out[Invitation], error) {
	request := in.Body
	caller, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	callerOwner := caller.Access().Owner
	email := core.NormalizeEmail(request.Email)
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	roles, err := Roles(ctx, tx, orEmpty(request.RoleIDs), "roleIds")
	if err != nil {
		return nil, err
	}
	if hasOwner(roles) && !callerOwner {
		return nil, core.Forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.")
	}
	stores, err := Stores(ctx, tx, orEmpty(request.StoreIDs), "storeIds")
	if err != nil {
		return nil, err
	}
	q := dbq.New(tx)
	member, err := q.EmailIsMember(ctx, dbq.EmailIsMemberParams{Email: email, CompanyID: tenant})
	if err != nil {
		return nil, core.DBErr(err)
	}
	if member {
		return nil, core.Conflict("duplicate", "Este e-mail já faz parte da empresa.")
	}
	live, err := q.LiveInvitation(ctx, dbq.LiveInvitationParams{CompanyID: tenant, Email: email})
	if err != nil {
		return nil, core.DBErr(err)
	}
	if live {
		return nil, core.Conflict("duplicate", "Já existe um convite pendente para este e-mail.")
	}
	if err := q.ExpirePendingInvitations(ctx, dbq.ExpirePendingInvitationsParams{CompanyID: tenant, Email: email}); err != nil {
		return nil, core.DBErr(err)
	}
	id := core.NewID()
	if err := q.InsertInvitation(ctx, dbq.InsertInvitationParams{ID: id, CompanyID: tenant, Email: email,
		Name: request.Name, RoleIds: roleIDs(roles), StoreIds: stores, TokenHash: core.OpaqueHash(core.OpaqueToken()),
		Now: tx.Now, CreatedBy: &caller.UserID}); err != nil {
		return nil, core.DBErr(err)
	}
	if err := send(tx, id, email, request.Name); err != nil {
		return nil, err
	}
	inv, err := findInvitation(tx, id)
	if err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return core.Typed(inv.view()), nil
}

func (h *handlers) resend(ctx context.Context, in *core.ID) (*core.Out[Invitation], error) {
	id := in.ID
	caller, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	inv, err := findInvitation(tx, id)
	if err != nil {
		return nil, err
	}
	switch inv.currentStatus() {
	case "pending", "expired":
	case "accepted":
		return nil, core.Conflict("conflict", "Este convite já foi aceito.")
	default:
		return nil, core.Conflict("conflict", "Este convite já foi revogado.")
	}
	if err := send(tx, id, inv.Email, inv.Name); err != nil {
		return nil, err
	}
	if inv, err = findInvitation(tx, id); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return core.Typed(inv.view()), nil
}

func (h *handlers) revoke(ctx context.Context, in *core.ID) (*struct{}, error) {
	caller, tenant, err := tenantOf(ctx)
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	inv, err := findInvitation(tx, in.ID)
	if err != nil {
		return nil, err
	}
	if inv.Status == "accepted" {
		return nil, core.Conflict("conflict", "Este convite já foi aceito.")
	}
	if err := dbq.New(tx).RevokeInvitation(ctx, in.ID); err != nil {
		return nil, core.DBErr(err)
	}
	return nil, tx.Commit()
}
