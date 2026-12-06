package core

import (
	"context"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"golang.org/x/sync/singleflight"
)

const (
	OwnerRole = "owner"
	Inactive  = "membership_inactive"
)

// App holds the services of the API, shared by every request
type App struct {
	Settings   *Settings
	DB         *DB
	JWT        *JWT
	Passwords  *Passwords
	Accesses   *Accesses
	Images     *Images
	Mailer     Mailer
	WriteSlots *WriteSlots
	// Seals the TOTP secrets of the platform accounts
	Sealer *Sealer
	// The changes of the synced tables, for the event streams (changes.go)
	Changes *Changes
	// Shutting down: /health/ready answers 503 while the requests are still served, so the
	// proxy takes this replica out first (SHUTDOWN_DELAY, cmd/decisao)
	Draining atomic.Bool
}

// Access is what a membership may do in its company: its roles, their permissions and its
// stores. owner passes every check (04 §2.2).
type Access struct {
	Active      bool
	Owner       bool
	Roles       []string
	Permissions map[string]bool
	StoreIDs    []uuid.UUID
	// The subscription of the company is read only (unpaid past its grace, 10 §3.3): no writes
	ReadOnly bool
}

// VisiblePermissions is what clients see: owner is "*" rather than the whole catalog
func (a *Access) VisiblePermissions() []string {
	if a.Owner {
		return []string{"*"}
	}
	list := make([]string, 0, len(a.Permissions))
	for p := range a.Permissions {
		list = append(list, p)
	}
	slices.Sort(list)
	return list
}

// Accesses caches the access of a membership for 60 s, indexed by tenant so invalidating one
// company never causes a thundering herd across unrelated tenants.
type Accesses struct {
	mu      sync.RWMutex
	entries map[string]map[uuid.UUID]accessEntry
	count   int
	flight  singleflight.Group
	// This instance, in its notifications (its own are not cleared twice)
	instance string
	// Where the notifications go (set by Listen); nil, this instance only
	db atomic.Pointer[DB]
}

type accessEntry struct {
	access  *Access
	expires time.Time
}

func NewAccesses() *Accesses {
	return &Accesses{entries: map[string]map[uuid.UUID]accessEntry{}, instance: uuid.NewString()}
}

// Load reads the access, once per key: the requests that miss it together wait for that one
func (a *Accesses) Load(ctx context.Context, db *DB, company string, membership uuid.UUID) (*Access, error) {
	a.mu.RLock()
	var entry accessEntry
	var ok bool
	if byTenant := a.entries[company]; byTenant != nil {
		entry, ok = byTenant[membership]
	}
	a.mu.RUnlock()
	if ok && time.Now().Before(entry.expires) {
		return entry.access, nil
	}
	key := company + "/" + membership.String()
	v, err, _ := a.flight.Do(key, func() (any, error) {
		readCtx := context.WithoutCancel(ctx)
		var access *Access
		err := db.Read(readCtx, company, func(q Querier) error {
			var err error
			access, err = ReadAccess(readCtx, q, company, membership)
			return err
		})
		if err != nil {
			return nil, err
		}
		a.mu.Lock()
		if a.count > 100_000 {
			a.entries = map[string]map[uuid.UUID]accessEntry{}
			a.count = 0
		}
		byTenant := a.entries[company]
		if byTenant == nil {
			byTenant = map[uuid.UUID]accessEntry{}
			a.entries[company] = byTenant
		}
		if _, existed := byTenant[membership]; !existed {
			a.count++
		}
		byTenant[membership] = accessEntry{access: access, expires: time.Now().Add(60 * time.Second)}
		a.mu.Unlock()
		return access, nil
	})
	if err != nil {
		return nil, err
	}
	return v.(*Access), nil
}

// Invalidate forgets every cached access, here and in the other replicas
func (a *Accesses) Invalidate() {
	a.clear()
	a.publish("")
}

// InvalidateTenant forgets cached access for one company only, here and in the other replicas
func (a *Accesses) InvalidateTenant(tenant string) {
	if tenant == "" {
		a.Invalidate()
		return
	}
	a.clearTenant(tenant)
	a.publish(tenant)
}

func (a *Accesses) clear() {
	a.mu.Lock()
	a.entries = map[string]map[uuid.UUID]accessEntry{}
	a.count = 0
	a.mu.Unlock()
}

func (a *Accesses) clearTenant(tenant string) {
	a.mu.Lock()
	if byTenant := a.entries[tenant]; byTenant != nil {
		a.count -= len(byTenant)
		delete(a.entries, tenant)
	}
	a.mu.Unlock()
}

// ReadAccess is the access as stored now, on q (the tables of the company), batched in one round trip
func ReadAccess(ctx context.Context, q Querier, company string, membership uuid.UUID) (*Access, error) {
	var active, readOnly, found bool
	var roles, perms []string
	stores := []uuid.UUID{}
	batch := &pgx.Batch{}
	batch.Queue(`select m.status = 'active' and c.status = 'active' and u.blocked_at is null,
		coalesce((select s.status = 'read_only' from public.subscription s where s.company_id = c.id), false)
		from membership m, public.company c, public.custom_user u
		where m.tenant_id = $2 and m.id = $1 and c.id = m.tenant_id and u.id = m.user_id`, membership, company).
		QueryRow(func(row pgx.Row) error {
			err := row.Scan(&active, &readOnly)
			if IsNoRows(err) {
				return nil
			}
			if err != nil {
				return err
			}
			found = true
			return nil
		})
	batch.Queue(`select r.code from membership_role mr join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id
		where mr.tenant_id = $2 and mr.membership_id = $1 order by r.code`, membership, company).
		Query(func(rows pgx.Rows) error {
			for rows.Next() {
				var s string
				if err := rows.Scan(&s); err != nil {
					return err
				}
				roles = append(roles, s)
			}
			return rows.Err()
		})
	batch.Queue(`select distinct unnest(r.permission_codes) from membership_role mr
		join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id where mr.tenant_id = $2 and mr.membership_id = $1`, membership, company).
		Query(func(rows pgx.Rows) error {
			for rows.Next() {
				var s string
				if err := rows.Scan(&s); err != nil {
					return err
				}
				perms = append(perms, s)
			}
			return rows.Err()
		})
	batch.Queue("select store_id from membership_store where tenant_id = $2 and membership_id = $1 order by store_id", membership, company).
		Query(func(rows pgx.Rows) error {
			for rows.Next() {
				var id uuid.UUID
				if err := rows.Scan(&id); err != nil {
					return err
				}
				stores = append(stores, id)
			}
			return rows.Err()
		})
	if err := DBErr(q.SendBatch(ctx, batch).Close()); err != nil {
		return nil, err
	}
	if !found {
		return &Access{Permissions: map[string]bool{}}, nil
	}
	owner := slices.Contains(roles, OwnerRole)
	if owner {
		var err error
		if perms, err = strings1(ctx, q, "select code from public.permission"); err != nil {
			return nil, err
		}
	}
	if roles == nil {
		roles = []string{}
	}
	access := &Access{Active: active, ReadOnly: readOnly, Owner: owner, Roles: roles, Permissions: map[string]bool{}, StoreIDs: stores}
	for _, p := range perms {
		access.Permissions[p] = true
	}
	return access, nil
}

func strings1(ctx context.Context, q Querier, sql string, args ...any) ([]string, error) {
	rows, err := q.Query(ctx, sql, args...)
	if err != nil {
		return nil, DBErr(err)
	}
	defer rows.Close()
	var list []string
	for rows.Next() {
		var s string
		if err := rows.Scan(&s); err != nil {
			return nil, DBErr(err)
		}
		list = append(list, s)
	}
	return list, DBErr(rows.Err())
}

// Caller is who makes a request: the claims of its access token and the permissions of its
// membership, loaded before the handler
type Caller struct {
	UserID       uuid.UUID
	Email        string
	CompanyID    string
	MembershipID *uuid.UUID
	SessionID    *uuid.UUID
	// When the token expires
	ExpiresAt time.Time
	access    *Access
}

// Company is the company of the token, or 401
func (c *Caller) Company() (string, error) {
	if c.CompanyID == "" {
		return "", Unauthorized("unauthorized", "Autenticação necessária.")
	}
	return c.CompanyID, nil
}

// ActiveCompany is the company of the token when the membership is active, else 401/403
func (c *Caller) ActiveCompany() (string, error) {
	tenant, err := c.Company()
	if err != nil {
		return "", err
	}
	if !c.access.Active {
		return "", Forbidden(Inactive, "O acesso a esta empresa está suspenso.")
	}
	return tenant, nil
}

func (c *Caller) Access() *Access { return c.access }

// Require is 403 membership_inactive, or forbidden without the permission
func (c *Caller) Require(permission string) error {
	if !c.access.Active {
		return Forbidden(Inactive, "O acesso a esta empresa está suspenso.")
	}
	if !c.access.Permissions[permission] {
		return Forbidden("forbidden", "Permissão necessária: "+permission)
	}
	return nil
}

// Allow is Require, then the company of the caller
func (c *Caller) Allow(permission string) (string, error) {
	if err := c.Require(permission); err != nil {
		return "", err
	}
	return c.Company()
}

func (c *Caller) Can(permission string) bool {
	return c.access.Active && c.access.Permissions[permission]
}

// StoreScope returns the allowed store IDs for a store-restricted non-owner member, or nil when unrestricted.
func (c *Caller) StoreScope() []uuid.UUID {
	if c == nil || c.access == nil || c.access.Owner || len(c.access.StoreIDs) == 0 {
		return nil
	}
	return c.access.StoreIDs
}

// AllowedStore reports whether the caller may access or operate in the given store.
func (c *Caller) AllowedStore(storeID uuid.UUID) bool {
	scope := c.StoreScope()
	return scope == nil || slices.Contains(scope, storeID)
}

func bearer(c fiber.Ctx) string {
	header := c.Get("Authorization")
	if len(header) < 7 || !strings.EqualFold(header[:7], "bearer ") {
		return ""
	}
	return strings.TrimSpace(header[7:])
}

type callerLocalKey struct{}

// Authenticate is the caller of a request with a valid token, else 401
func (a *App) Authenticate(c fiber.Ctx) (*Caller, error) {
	if cached, ok := c.Locals(callerLocalKey{}).(*Caller); ok && cached != nil {
		return cached, nil
	}
	token := bearer(c)
	if token == "" {
		return nil, Unauthorized("unauthorized", "Autenticação necessária.")
	}
	claims, code := a.JWT.Validate(token)
	if claims == nil {
		return nil, Unauthorized(code, "Token de acesso inválido ou expirado.")
	}
	caller := &Caller{UserID: claims.UserID, Email: claims.Email, CompanyID: claims.CompanyID,
		MembershipID: claims.MembershipID, SessionID: claims.SessionID, ExpiresAt: claims.ExpiresAt}
	caller.access = &Access{Permissions: map[string]bool{}}
	if caller.CompanyID != "" && caller.MembershipID != nil {
		if err := CheckTenant(caller.CompanyID); err != nil {
			return nil, Unauthorized("token_invalid", "Token de acesso inválido ou expirado.")
		}
		access, err := a.Accesses.Load(c.Context(), a.DB, caller.CompanyID, *caller.MembershipID)
		// A deleted company has no rows left: its caller has no access
		if err != nil {
			return nil, err
		}
		caller.access = access
		if access.ReadOnly && writes(c) {
			return nil, SubscriptionReadOnly()
		}
	}
	c.Locals(callerLocalKey{}, caller)
	return caller, nil
}

// Start is the beginning of a handler of the company: the caller (401), the permission (403)
// and the company the caller is in
func (a *App) Start(c fiber.Ctx, permission string) (*Caller, string, error) {
	caller, err := a.Authenticate(c)
	if err != nil {
		return nil, "", err
	}
	tenant, err := caller.Allow(permission)
	return caller, tenant, err
}

// StartWithID is Start for a route of one record: the caller (401), the id of the path
// parameter (400), then the permission (403)
func (a *App) StartWithID(c fiber.Ctx, permission, param string) (*Caller, string, uuid.UUID, error) {
	caller, err := a.Authenticate(c)
	if err != nil {
		return nil, "", uuid.UUID{}, err
	}
	id, err := PathID(c, param)
	if err != nil {
		return nil, "", id, err
	}
	tenant, err := caller.Allow(permission)
	return caller, tenant, id, err
}

// writes is a request that changes data of the company: any method but GET, HEAD and OPTIONS,
// outside /v1/auth (the session and the profile of the user), /v1/billing (to pay) and
// /v1/support (to ask for help)
func writes(c fiber.Ctx) bool {
	switch c.Method() {
	case fiber.MethodGet, fiber.MethodHead, fiber.MethodOptions:
		return false
	}
	path := c.Path()
	return !strings.HasPrefix(path, "/v1/auth/") && !strings.HasPrefix(path, "/v1/billing/") && !strings.HasPrefix(path, "/v1/support/")
}

// SubscriptionReadOnly is 402 subscription_read_only: the company sees, exports and pays, but does not write
func SubscriptionReadOnly() *Problem {
	return NewProblem(402, "subscription_read_only", "Assinatura pendente",
		"A empresa está somente leitura até o pagamento da assinatura. O proprietário regulariza em Configurações > Assinatura.")
}

// MaybeAuthenticate is the caller when the request has a valid token
func (a *App) MaybeAuthenticate(c fiber.Ctx) (*Caller, error) {
	if bearer(c) == "" {
		return nil, nil
	}
	caller, err := a.Authenticate(c)
	var problem *Problem
	if err != nil && AsProblem(err, &problem) && problem.Status == 401 {
		return nil, nil
	}
	return caller, err
}
