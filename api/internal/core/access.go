package core

import (
	"context"
	"errors"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5/pgconn"
	"github.com/labstack/echo/v4"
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
}

// Access is what a membership may do in its company: its roles, their permissions and its
// stores. owner passes every check (04 §2.2).
type Access struct {
	Active      bool
	Owner       bool
	Roles       []string
	Permissions map[string]bool
	StoreIDs    []uuid.UUID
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

// Accesses caches the access of a membership for 60 s, invalidated on this instance when
// roles or memberships change; other replicas catch up within the TTL
type Accesses struct {
	mu      sync.Mutex
	entries map[string]accessEntry
	flight  singleflight.Group
}

type accessEntry struct {
	access  *Access
	expires time.Time
}

func NewAccesses() *Accesses { return &Accesses{entries: map[string]accessEntry{}} }

// Load reads the access, once per key: the requests that miss it together wait for that one
func (a *Accesses) Load(ctx context.Context, db *DB, company string, membership uuid.UUID) (*Access, error) {
	key := company + "/" + membership.String()
	a.mu.Lock()
	entry, ok := a.entries[key]
	a.mu.Unlock()
	if ok && time.Now().Before(entry.expires) {
		return entry.access, nil
	}
	v, err, _ := a.flight.Do(key, func() (any, error) {
		var access *Access
		err := db.Read(context.WithoutCancel(ctx), company, func(q Querier) error {
			var err error
			access, err = ReadAccess(ctx, q, company, membership)
			return err
		})
		if err != nil {
			return nil, err
		}
		a.mu.Lock()
		if len(a.entries) > 100_000 {
			a.entries = map[string]accessEntry{}
		}
		a.entries[key] = accessEntry{access: access, expires: time.Now().Add(60 * time.Second)}
		a.mu.Unlock()
		return access, nil
	})
	if err != nil {
		return nil, err
	}
	return v.(*Access), nil
}

func (a *Accesses) Invalidate() {
	a.mu.Lock()
	a.entries = map[string]accessEntry{}
	a.mu.Unlock()
}

// ReadAccess is the access as stored now, on q (the tables of the company)
func ReadAccess(ctx context.Context, q Querier, company string, membership uuid.UUID) (*Access, error) {
	var active bool
	err := q.QueryRow(ctx, `select m.status = 'active' and c.status = 'active' from membership m, public.company c
		where m.id = $1 and c.id = $2`, membership, company).Scan(&active)
	if IsNoRows(err) {
		return &Access{Permissions: map[string]bool{}}, nil
	}
	if err != nil {
		return nil, DBErr(err)
	}
	roles, err := strings1(ctx, q, `select r.code from membership_role mr join role r on r.id = mr.role_id
		where mr.membership_id = $1 order by r.code`, membership)
	if err != nil {
		return nil, err
	}
	owner := slices.Contains(roles, OwnerRole)
	var permissions []string
	if owner {
		permissions, err = strings1(ctx, q, "select code from public.permission")
	} else {
		permissions, err = strings1(ctx, q, `select distinct unnest(r.permission_codes) from membership_role mr
			join role r on r.id = mr.role_id where mr.membership_id = $1`, membership)
	}
	if err != nil {
		return nil, err
	}
	access := &Access{Active: active, Owner: owner, Roles: roles, Permissions: map[string]bool{}, StoreIDs: []uuid.UUID{}}
	for _, p := range permissions {
		access.Permissions[p] = true
	}
	rows, err := q.Query(ctx, "select store_id from membership_store where membership_id = $1 order by store_id", membership)
	if err != nil {
		return nil, DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var id uuid.UUID
		if err := rows.Scan(&id); err != nil {
			return nil, DBErr(err)
		}
		access.StoreIDs = append(access.StoreIDs, id)
	}
	if roles == nil {
		access.Roles = []string{}
	}
	return access, DBErr(rows.Err())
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
	access       *Access
}

// Company is the company of the token, or 401
func (c *Caller) Company() (string, error) {
	if c.CompanyID == "" {
		return "", Unauthorized("unauthorized", "Autenticação necessária.")
	}
	return c.CompanyID, nil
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

func (c *Caller) Can(permission string) bool {
	return c.access.Active && c.access.Permissions[permission]
}

func bearer(c echo.Context) string {
	header := c.Request().Header.Get("Authorization")
	if len(header) < 7 || !strings.EqualFold(header[:7], "bearer ") {
		return ""
	}
	return strings.TrimSpace(header[7:])
}

// Authenticate is the caller of a request with a valid token, else 401
func (a *App) Authenticate(c echo.Context) (*Caller, error) {
	token := bearer(c)
	if token == "" {
		return nil, Unauthorized("unauthorized", "Autenticação necessária.")
	}
	claims, code := a.JWT.Validate(token)
	if claims == nil {
		return nil, Unauthorized(code, "Token de acesso inválido ou expirado.")
	}
	caller := &Caller{UserID: claims.UserID, Email: claims.Email, CompanyID: claims.CompanyID,
		MembershipID: claims.MembershipID, SessionID: claims.SessionID}
	caller.access = &Access{Permissions: map[string]bool{}}
	if caller.CompanyID != "" && caller.MembershipID != nil {
		if _, err := SchemaOf(caller.CompanyID); err != nil {
			return nil, Unauthorized("token_invalid", "Token de acesso inválido ou expirado.")
		}
		access, err := a.Accesses.Load(c.Request().Context(), a.DB, caller.CompanyID, *caller.MembershipID)
		if err != nil {
			// The schema of a deleted company is gone: its tables are undefined (42P01) or the
			// schema itself is (3F000). By SQLSTATE, as the message is in the server's language.
			if pgErr := (*pgconn.PgError)(nil); errors.As(err, &pgErr) && (pgErr.Code == "42P01" || pgErr.Code == "3F000") {
				return caller, nil
			}
			return nil, err
		}
		caller.access = access
	}
	return caller, nil
}

// MaybeAuthenticate is the caller when the request has a valid token
func (a *App) MaybeAuthenticate(c echo.Context) (*Caller, error) {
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
