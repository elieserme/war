package users

import (
	"slices"
	"sort"
	"strings"

	"github.com/gofiber/fiber/v3"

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

func (roleHooks) Validate(_ *core.Tx, caller *core.Caller, record, existing *core.Record) error {
	code, _ := record.Text("code")
	if existing != nil {
		was, _ := existing.Text("code")
		if was == core.OwnerRole {
			return core.Conflict("conflict", "O perfil owner não pode ser alterado.")
		}
		if existing.Bool("isSystem") && was != code {
			return core.Invalid("code", "O código de um perfil de sistema não pode ser alterado.")
		}
		if caller != nil && !caller.Access().Owner {
			prev, _ := existing.Get("permissionCodes").([]string)
			for _, c := range prev {
				if !caller.Can(c) {
					return core.Forbidden("forbidden", "Você não pode alterar um perfil com permissões que não possui.")
				}
			}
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
	if caller != nil && !caller.Access().Owner {
		for _, c := range codes {
			if !caller.Can(c) {
				return core.Forbidden("forbidden", "Você não pode atribuir permissões que não possui.")
			}
		}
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
func (h *handlers) permissions(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	if err := caller.Require("roles.read"); err != nil {
		return err
	}
	list := slices.Clone(catalog.Permissions)
	sort.Slice(list, func(i, j int) bool {
		if list[i].Module != list[j].Module {
			return list[i].Module < list[j].Module
		}
		return list[i].Code < list[j].Code
	})
	modules := []any{}
	var current string
	var items []any
	flush := func() {
		if items != nil {
			modules = append(modules, core.Obj("module", current, "permissions", items))
		}
	}
	for _, p := range list {
		if p.Module != current || items == nil {
			flush()
			current, items = p.Module, []any{}
		}
		items = append(items, core.Obj("code", p.Code, "description", p.Description))
	}
	flush()
	return core.OK(c, modules)
}
