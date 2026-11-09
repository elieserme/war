package users

import (
	"context"
	"slices"
	"sort"
	"strings"

	"decisao/internal/auth/catalog"
	"decisao/internal/core"
)

// The roles of the company (04 §2): a code, a name and permission codes of the catalog. The
// system roles of the seed keep their code and cannot be deleted; owner cannot be changed.

const roleCode = "^[a-z][a-z0-9_]{1,49}$"

var RoleSpec = core.Spec{
	Entity:          "Role",
	Table:           "role",
	Permission:      "roles",
	TrashPermission: "roles.delete",
	Fields: []core.Field{
		core.F("code", "code", core.Text),
		core.F("name", "name", core.Text).With(core.Max(255)),
		core.F("description", "description", core.Text).With(core.Max(1000)),
		// Set only by the seed
		core.F("isSystem", "is_system", core.Bool).Value(false).In(core.ReadOnly),
		core.F("permissionCodes", "permission_codes", core.TextList).OrEmpty(),
	},
	Search: []string{"code", "name"},
	Hooks:  roleHooks{},
}

type roleHooks struct{ core.NoHooks }

func (roleHooks) Validate(_ *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	code, _ := record.Text("code")
	if existing != nil {
		was, _ := existing.Text("code")
		if was == core.OwnerRole {
			return core.Conflict("conflict", "O perfil owner não pode ser alterado.")
		}
		if existing.Bool("isSystem") && was != code {
			return core.Invalid("code", "O código de um perfil de sistema não pode ser alterado.")
		}
	}
	if !core.Matches(roleCode, code) {
		return core.Invalid("code", "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra.")
	}
	if name, ok := record.Text("name"); !ok || strings.TrimSpace(name) == "" {
		return core.Invalid("name", "Informe o nome.")
	}
	codes, _ := record.Get("permissionCodes").([]string)
	codes = slices.Clone(codes)
	slices.Sort(codes)
	codes = slices.Compact(codes)
	var unknown []string
	for _, c := range codes {
		if !catalog.Known(c) {
			unknown = append(unknown, c)
		}
	}
	if len(unknown) > 0 {
		return core.Invalid("permissionCodes", "Permissões desconhecidas: "+strings.Join(unknown, ", "))
	}
	if codes == nil {
		codes = []string{}
	}
	record.Set("permissionCodes", codes)
	return nil
}

func (roleHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	if record.Bool("isSystem") {
		return core.Conflict("cannot_delete", "Perfis de sistema não podem ser excluídos.")
	}
	return nil
}

func (roleHooks) AfterWrite(app *core.App) { app.Accesses.Invalidate() }

// permissions is the catalog by module, for the role editor
// PermissionModule is the permissions of a module of the catalog
type PermissionModule struct {
	Module      string       `json:"module"`
	Permissions []Permission `json:"permissions"`
}

// Permission is a permission of the catalog
type Permission struct {
	Code        string `json:"code"`
	Description string `json:"description"`
}

func (h *handlers) permissions(context.Context, *struct{}) (*core.Out[[]PermissionModule], error) {
	list := slices.Clone(catalog.Permissions)
	sort.Slice(list, func(i, j int) bool {
		if list[i].Module != list[j].Module {
			return list[i].Module < list[j].Module
		}
		return list[i].Code < list[j].Code
	})
	modules := []PermissionModule{}
	for _, p := range list {
		if len(modules) == 0 || modules[len(modules)-1].Module != p.Module {
			modules = append(modules, PermissionModule{Module: p.Module, Permissions: []Permission{}})
		}
		last := &modules[len(modules)-1]
		last.Permissions = append(last.Permissions, Permission{Code: p.Code, Description: p.Description})
	}
	return core.Typed(modules), nil
}
