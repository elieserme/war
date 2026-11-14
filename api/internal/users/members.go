// Package users is the users of the company (04 §2): its memberships, the invitations to
// join it, the roles and the catalog of permissions.
package users

import (
	"context"
	"slices"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/dbq"
)

// The memberships of the company: a user in this company, its roles, the stores it may
// operate (none means all) and whether it is active. Writes keep the global user_company
// index in step; the last active owner can never be removed, suspended or lose the owner
// role (04 §2.2).

const Entity = "Membership"

type RoleRef struct {
	ID         uuid.UUID
	Code, Name string
}

type Membership struct {
	ID                uuid.UUID
	UserID            uuid.UUID
	Status            string
	IsOwner           bool
	JobTitle          *string
	CommissionPercent decimal.Decimal
	DefaultStoreID    *uuid.UUID
	JoinedAt          time.Time
	// Sorted by code
	Roles []RoleRef
	// Sorted
	StoreIDs []uuid.UUID
}

func (m *Membership) HasRole(code string) bool {
	return slices.ContainsFunc(m.Roles, func(r RoleRef) bool { return r.Code == code })
}

func (m *Membership) ActiveOwner() bool { return m.HasRole(core.OwnerRole) && m.Status == "active" }

func (m *Membership) RoleCodes() []string {
	codes := []string{}
	for _, r := range m.Roles {
		codes = append(codes, r.Code)
	}
	return codes
}

func uuidJSON(id *uuid.UUID) any {
	if id == nil {
		return nil
	}
	return id.String()
}

func roleViews(roles []RoleRef) []any {
	list := []any{}
	for _, r := range roles {
		list = append(list, core.Obj("id", r.ID.String(), "code", r.Code, "name", r.Name))
	}
	return list
}

// Snapshot is the membership as the history keeps it
func (m *Membership) Snapshot() *core.Object {
	stores := []any{}
	for _, id := range m.StoreIDs {
		stores = append(stores, core.Obj("id", id.String()))
	}
	return core.Obj("id", m.ID.String(), "userId", m.UserID.String(), "status", m.Status, "isOwner", m.IsOwner,
		"jobTitle", m.JobTitle, "commissionPercent", core.Scaled(m.CommissionPercent, 4),
		"defaultStoreId", uuidJSON(m.DefaultStoreID), "joinedAt", core.Instant(m.JoinedAt),
		"roles", roleViews(m.Roles), "stores", stores)
}

func of(row dbq.MembershipByIDRow) Membership {
	return Membership{ID: row.ID, UserID: row.UserID, Status: row.Status, IsOwner: row.IsOwner, JobTitle: row.JobTitle,
		CommissionPercent: row.CommissionPercent, DefaultStoreID: row.DefaultStoreID, JoinedAt: row.JoinedAt.UTC()}
}

func fill(ctx context.Context, q *dbq.Queries, tenant string, list []Membership) error {
	ids := make([]uuid.UUID, len(list))
	at := map[uuid.UUID]int{}
	for i, m := range list {
		ids[i] = m.ID
		at[m.ID] = i
		list[i].Roles, list[i].StoreIDs = []RoleRef{}, []uuid.UUID{}
	}
	roles, err := q.MembershipRoles(ctx, dbq.MembershipRolesParams{TenantID: tenant, Ids: ids})
	if err != nil {
		return core.DBErr(err)
	}
	for _, r := range roles {
		m := &list[at[r.MembershipID]]
		m.Roles = append(m.Roles, RoleRef{ID: r.ID, Code: r.Code, Name: r.Name})
	}
	stores, err := q.MembershipStores(ctx, dbq.MembershipStoresParams{TenantID: tenant, Ids: ids})
	if err != nil {
		return core.DBErr(err)
	}
	for _, s := range stores {
		m := &list[at[s.MembershipID]]
		m.StoreIDs = append(m.StoreIDs, s.StoreID)
	}
	return nil
}

// Find is the membership of the company of q, nil when there is none
func Find(ctx context.Context, db core.Querier, id uuid.UUID, lock bool) (*Membership, error) {
	tenant, err := core.TenantOf(db)
	if err != nil {
		return nil, err
	}
	q := dbq.New(db)
	var row dbq.MembershipByIDRow
	if lock {
		var r dbq.MembershipByIDForUpdateRow
		r, err = q.MembershipByIDForUpdate(ctx, dbq.MembershipByIDForUpdateParams{TenantID: tenant, ID: id})
		row = dbq.MembershipByIDRow(r)
	} else {
		row, err = q.MembershipByID(ctx, dbq.MembershipByIDParams{TenantID: tenant, ID: id})
	}
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	list := []Membership{of(row)}
	if err := fill(ctx, q, tenant, list); err != nil {
		return nil, err
	}
	return &list[0], nil
}

// Page is a page of the memberships, by the date they joined
func Page(ctx context.Context, db core.Querier, page, size int64) ([]Membership, int64, error) {
	tenant, err := core.TenantOf(db)
	if err != nil {
		return nil, 0, err
	}
	q := dbq.New(db)
	rows, err := q.MembershipPage(ctx, dbq.MembershipPageParams{TenantID: tenant, PageOffset: int32(page * size), PageLimit: int32(size)})
	if err != nil {
		return nil, 0, core.DBErr(err)
	}
	list := make([]Membership, 0, len(rows))
	for _, r := range rows {
		list = append(list, of(dbq.MembershipByIDRow(r)))
	}
	if err := fill(ctx, q, tenant, list); err != nil {
		return nil, 0, err
	}
	total, err := q.MembershipCount(ctx, tenant)
	return list, total, core.DBErr(err)
}

func dedup(ids []uuid.UUID) []uuid.UUID {
	list := slices.Clone(ids)
	slices.SortFunc(list, func(a, b uuid.UUID) int { return slices.Compare(a[:], b[:]) })
	return slices.Compact(list)
}

// Roles are the roles of the ids, each of this company, or 422 invalid_reference
func Roles(ctx context.Context, db core.Querier, ids []uuid.UUID, field string) ([]RoleRef, error) {
	wanted := dedup(ids)
	found, err := ExistingRoles(ctx, db, wanted)
	if err != nil {
		return nil, err
	}
	if len(found) != len(wanted) {
		return nil, core.InvalidReference(field)
	}
	return found, nil
}

// ExistingRoles are the roles of the ids that still exist (an invitation may point at a
// deleted one)
func ExistingRoles(ctx context.Context, db core.Querier, ids []uuid.UUID) ([]RoleRef, error) {
	tenant, err := core.TenantOf(db)
	if err != nil {
		return nil, err
	}
	rows, err := dbq.New(db).RolesByIDs(ctx, dbq.RolesByIDsParams{TenantID: tenant, Ids: ids})
	if err != nil {
		return nil, core.DBErr(err)
	}
	list := []RoleRef{}
	for _, r := range rows {
		list = append(list, RoleRef{ID: r.ID, Code: r.Code, Name: r.Name})
	}
	return list, nil
}

func Stores(ctx context.Context, db core.Querier, ids []uuid.UUID, field string) ([]uuid.UUID, error) {
	wanted := dedup(ids)
	found, err := ExistingStores(ctx, db, wanted)
	if err != nil {
		return nil, err
	}
	if len(found) != len(wanted) {
		return nil, core.InvalidReference(field)
	}
	return found, nil
}

func ExistingStores(ctx context.Context, db core.Querier, ids []uuid.UUID) ([]uuid.UUID, error) {
	tenant, err := core.TenantOf(db)
	if err != nil {
		return nil, err
	}
	list, err := dbq.New(db).StoresByIDs(ctx, dbq.StoresByIDsParams{TenantID: tenant, Ids: ids})
	if list == nil {
		list = []uuid.UUID{}
	}
	return list, core.DBErr(err)
}

func roleIDs(roles []RoleRef) []uuid.UUID {
	ids := []uuid.UUID{}
	for _, r := range roles {
		ids = append(ids, r.ID)
	}
	return ids
}

func insertLinks(tx *core.Tx, id uuid.UUID, roles, stores []uuid.UUID) error {
	q := dbq.New(tx)
	if err := q.InsertMembershipRoles(tx.Ctx(), dbq.InsertMembershipRolesParams{TenantID: tx.Tenant, MembershipID: id, RoleIds: roles}); err != nil {
		return core.DBErr(err)
	}
	return core.DBErr(q.InsertMembershipStores(tx.Ctx(), dbq.InsertMembershipStoresParams{TenantID: tx.Tenant, MembershipID: id, StoreIds: stores}))
}

// Insert adds the membership (in the company of tx), its index and its history
func Insert(tx *core.Tx, m *Membership) error {
	err := dbq.New(tx).InsertMembership(tx.Ctx(), dbq.InsertMembershipParams{TenantID: tx.Tenant, ID: m.ID, Now: &tx.Now, Actor: &tx.Actor,
		UserID: m.UserID, Status: m.Status, IsOwner: m.IsOwner, JobTitle: m.JobTitle,
		CommissionPercent: m.CommissionPercent, DefaultStoreID: m.DefaultStoreID, JoinedAt: m.JoinedAt})
	if err != nil {
		return core.DBErr(err)
	}
	if err := insertLinks(tx, m.ID, roleIDs(m.Roles), m.StoreIDs); err != nil {
		return err
	}
	if err := Index(tx, m); err != nil {
		return err
	}
	return tx.Audit(Entity, m.ID, core.RevCreate, m.Snapshot())
}

// Create adds a new active membership of the user, with the roles and stores
func Create(tx *core.Tx, user uuid.UUID, roles []RoleRef, stores []uuid.UUID, owner bool) (*Membership, error) {
	roles = slices.Clone(roles)
	slices.SortFunc(roles, func(a, b RoleRef) int {
		if a.Code < b.Code {
			return -1
		}
		if a.Code > b.Code {
			return 1
		}
		return 0
	})
	m := &Membership{ID: core.NewID(), UserID: user, Status: "active", IsOwner: owner,
		CommissionPercent: decimal.New(0, -4), JoinedAt: tx.Now, Roles: roles, StoreIDs: dedup(stores)}
	if m.StoreIDs == nil {
		m.StoreIDs = []uuid.UUID{}
	}
	return m, Insert(tx, m)
}

// Index is the global index of the membership: its status and the codes of its roles
func Index(tx *core.Tx, m *Membership) error {
	return core.DBErr(dbq.New(tx).IndexMembership(tx.Ctx(), dbq.IndexMembershipParams{MembershipID: m.ID,
		UserID: m.UserID, CompanyID: tx.Tenant, Status: m.Status, Roles: m.RoleCodes()}))
}

// Update stores the changed membership (its roles and stores replaced), its index and
// history
func Update(tx *core.Tx, before, after *Membership) error {
	q := dbq.New(tx)
	ctx := tx.Ctx()
	if err := q.UpdateMembership(ctx, dbq.UpdateMembershipParams{Status: after.Status, JobTitle: after.JobTitle,
		CommissionPercent: after.CommissionPercent, DefaultStoreID: after.DefaultStoreID, Now: &tx.Now,
		Actor: &tx.Actor, TenantID: tx.Tenant, ID: after.ID}); err != nil {
		return core.DBErr(err)
	}
	if err := q.DeleteMembershipRoles(ctx, dbq.DeleteMembershipRolesParams{TenantID: tx.Tenant, MembershipID: after.ID}); err != nil {
		return core.DBErr(err)
	}
	if err := q.DeleteMembershipStores(ctx, dbq.DeleteMembershipStoresParams{TenantID: tx.Tenant, MembershipID: after.ID}); err != nil {
		return core.DBErr(err)
	}
	if err := insertLinks(tx, after.ID, roleIDs(after.Roles), after.StoreIDs); err != nil {
		return err
	}
	if err := Index(tx, after); err != nil {
		return err
	}
	snapshot := after.Snapshot()
	if string(core.Marshal(snapshot)) != string(core.Marshal(before.Snapshot())) {
		return tx.Audit(Entity, after.ID, core.RevUpdate, snapshot)
	}
	return nil
}

// RequireOtherOwner is 409 last_owner unless another active owner remains
func RequireOtherOwner(tx *core.Tx) error {
	owners, err := dbq.New(tx).ActiveOwners(tx.Ctx(), tx.Tenant)
	if err != nil {
		return core.DBErr(err)
	}
	if owners <= 1 {
		return core.Conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.")
	}
	return nil
}

// RevokeUserInCompany ends the sessions of the user in the company of tx
func RevokeUserInCompany(tx *core.Tx, user uuid.UUID) error {
	return core.DBErr(dbq.New(tx).RevokeUserInCompany(tx.Ctx(), dbq.RevokeUserInCompanyParams{
		RevokedAt: &tx.Now, UserID: user, CompanyID: tx.Tenant}))
}

// Remove deletes the membership (to the trash), its index and its sessions in the company;
// the global user stays
func Remove(tx *core.Tx, m *Membership) error {
	q := dbq.New(tx)
	if err := q.DeleteMembership(tx.Ctx(), dbq.DeleteMembershipParams{TenantID: tx.Tenant, ID: m.ID}); err != nil {
		return core.DBErr(err)
	}
	if err := q.DeleteUserCompany(tx.Ctx(), m.ID); err != nil {
		return core.DBErr(err)
	}
	if err := RevokeUserInCompany(tx, m.UserID); err != nil {
		return err
	}
	return tx.Audit(Entity, m.ID, core.RevDelete, m.Snapshot())
}

// FromSnapshot is the membership of a snapshot of the history
func FromSnapshot(data any) *Membership {
	o, _ := data.(map[string]any)
	id := func(key string) *uuid.UUID {
		s, _ := o[key].(string)
		if parsed, ok := core.ParseUUID(s); ok {
			return &parsed
		}
		return nil
	}
	refs := func(key string) []uuid.UUID {
		list := []uuid.UUID{}
		items, _ := o[key].([]any)
		for _, each := range items {
			item, _ := each.(map[string]any)
			s, _ := item["id"].(string)
			if parsed, ok := core.ParseUUID(s); ok {
				list = append(list, parsed)
			}
		}
		return list
	}
	mid, user := id("id"), id("userId")
	if mid == nil || user == nil {
		return nil
	}
	m := &Membership{ID: *mid, UserID: *user, Status: "active", DefaultStoreID: id("defaultStoreId"),
		CommissionPercent: decimal.New(0, -4), JoinedAt: core.Now(), StoreIDs: refs("stores")}
	if s, ok := o["status"].(string); ok {
		m.Status = s
	}
	m.IsOwner, _ = o["isOwner"].(bool)
	if s, ok := o["jobTitle"].(string); ok {
		m.JobTitle = &s
	}
	if d, ok := core.ParseDecimal(o["commissionPercent"]); ok {
		m.CommissionPercent = d
	}
	if s, ok := o["joinedAt"].(string); ok {
		if t, ok := core.ParseInstant(s); ok {
			m.JoinedAt = t
		}
	}
	for _, r := range refs("roles") {
		m.Roles = append(m.Roles, RoleRef{ID: r})
	}
	return m
}
