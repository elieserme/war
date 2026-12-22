package syncer

// The devices of the offline clients (docs/13 §3.1): each install of the mobile (and later of the
// desktop) registers itself with an id of its own and gets a short number of the company, which
// goes in its provisional codes (M014-000031). On every sync it tells how many items wait in its
// queue, so the closing of a cash session warns about the sales still on a phone. A device
// revoked by its user (or by who edits the users) answers 401 device_revoked from then on, and
// the app erases what it keeps.
//
//	PUT    /v1/sync/devices/{id}   register or refresh (201 the first time, 200 after)
//	GET    /v1/sync/devices        the caller's devices (?userId= another's, with users.read)
//	GET    /v1/sync/devices/{id}   one (the caller's, or another's with users.read)
//	DELETE /v1/sync/devices/{id}   revoke (the caller's, or another's with users.update)

import (
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

const (
	usersRead   = "users.read"
	usersUpdate = "users.update"
)

type deviceRequest struct {
	Platform   *string `json:"platform"`
	Name       *string `json:"name"`
	AppVersion *string `json:"appVersion"`
	PushToken  *string `json:"pushToken"`
	Pending    *int64  `json:"pending"`
}

type device struct {
	ID         uuid.UUID
	UserID     uuid.UUID
	Number     int32
	Platform   string
	Name       *string
	AppVersion *string
	PushToken  *string
	Pending    int32
	LastSeenAt time.Time
	RevokedAt  *time.Time
	CreatedAt  time.Time
}

const deviceColumns = "id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, revoked_at, created_at"

func (d *device) scan(row interface{ Scan(...any) error }) error {
	return row.Scan(&d.ID, &d.UserID, &d.Number, &d.Platform, &d.Name, &d.AppVersion, &d.PushToken, &d.Pending,
		&d.LastSeenAt, &d.RevokedAt, &d.CreatedAt)
}

func (d *device) view() *core.Object {
	return core.Obj("id", d.ID, "userId", d.UserID, "number", d.Number, "platform", d.Platform, "name", d.Name,
		"appVersion", d.AppVersion, "hasPushToken", d.PushToken != nil && *d.PushToken != "", "pending", d.Pending,
		"lastSeenAt", core.Instant(d.LastSeenAt), "revokedAt", core.InstantPtr(d.RevokedAt), "createdAt", core.Instant(d.CreatedAt))
}

func revoked() error {
	return core.Unauthorized("device_revoked", "Este aparelho foi desconectado: entre de novo.")
}

func otherUsers() error {
	return core.Conflict("device_conflict", "Este aparelho está registrado para outro usuário.")
}

func deviceRoutes(app *core.App, g *core.Router) {
	g.PUT("/devices/:id", func(c fiber.Ctx) error { return putDevice(app, c) })
	g.Document("PUT", "/devices/:id", putDeviceDocument())
	g.GET("/devices", func(c fiber.Ctx) error { return listDevices(app, c) })
	g.Document("GET", "/devices", listDevicesDocument())
	g.GET("/devices/:id", func(c fiber.Ctx) error { return getDevice(app, c) })
	g.Document("GET", "/devices/:id", getDeviceDocument())
	g.DELETE("/devices/:id", func(c fiber.Ctx) error { return deleteDevice(app, c) })
	g.Document("DELETE", "/devices/:id", deleteDeviceDocument())
}

func putDevice(app *core.App, c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := app.Authenticate(c)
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
	var r deviceRequest
	if err := body.Parse("device", &r); err != nil {
		return err
	}
	var errs core.Errors
	core.Check(&errs, "platform", strOrNil(r.Platform), []core.Rule{core.NotNull, core.Pattern("ios|android|windows")})
	core.Check(&errs, "name", strOrNil(r.Name), []core.Rule{core.Max(100)})
	core.Check(&errs, "appVersion", strOrNil(r.AppVersion), []core.Rule{core.Max(30)})
	core.Check(&errs, "pushToken", strOrNil(r.PushToken), []core.Rule{core.Max(255)})
	if r.Pending != nil && (*r.Pending < 0 || *r.Pending > 1_000_000) {
		errs.Add("pending", "Informe de 0 a 1000000.")
	}
	if err := errs.Check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("products.read")
	if err != nil {
		return err
	}
	pending := int64(0)
	if r.Pending != nil {
		pending = *r.Pending
	}
	tx, err := core.Begin(ctx, app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	var d device
	err = d.scan(tx.Row("select "+deviceColumns+" from sync_device where tenant_id = $1 and id = $2 for update", tx.Tenant, id))
	created := core.IsNoRows(err)
	switch {
	case created:
		// The numbers of the company, one at a time
		if err := tx.X("select pg_advisory_xact_lock(hashtext('sync_device:' || $1::text))", tx.Tenant); err != nil {
			return err
		}
		err = d.scan(tx.Row(`insert into sync_device (tenant_id, id, user_id, number, platform, name, app_version, push_token,
			pending, last_seen_at, created_at)
			values ($1::varchar, $2, $3, (select coalesce(max(number), 0) + 1 from sync_device where tenant_id = $1::varchar),
			$4, $5, $6, $7, $8, $9, $9)
			returning `+deviceColumns, tx.Tenant, id, caller.UserID, *r.Platform, r.Name, r.AppVersion, r.PushToken, pending, tx.Now))
		if err != nil {
			return core.DBErr(err)
		}
	case err != nil:
		return core.DBErr(err)
	case d.RevokedAt != nil:
		return revoked()
	case d.UserID != caller.UserID:
		return otherUsers()
	default:
		// The push token is kept when not sent ("" clears it)
		err = d.scan(tx.Row(`update sync_device set platform = $3, name = $4, app_version = $5,
			push_token = case when $6::boolean then nullif($7, '') else push_token end, pending = $8, last_seen_at = $9
			where tenant_id = $1 and id = $2 returning `+deviceColumns,
			tx.Tenant, id, *r.Platform, r.Name, r.AppVersion, r.PushToken != nil, r.PushToken, pending, tx.Now))
		if err != nil {
			return core.DBErr(err)
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if created {
		return core.Created(c, d.view(), "/v1/sync/devices/"+id.String())
	}
	return core.OK(c, d.view())
}

func strOrNil(s *string) any {
	if s == nil {
		return nil
	}
	return *s
}

func listDevices(app *core.App, c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := app.Authenticate(c)
	if err != nil {
		return err
	}
	tenant, err := caller.ActiveCompany()
	if err != nil {
		return err
	}
	user := caller.UserID
	if text, ok := core.OriginOf(c).Param("userId"); ok {
		parsed, err := uuid.Parse(text)
		if err != nil {
			return core.Invalid("userId", "Informe um id válido.")
		}
		user = parsed
	}
	if user != caller.UserID {
		if err := caller.Require(usersRead); err != nil {
			return err
		}
	}
	items := []any{}
	err = app.DB.Read(ctx, tenant, func(q core.Querier) error {
		rows, err := q.Query(ctx, "select "+deviceColumns+" from sync_device where tenant_id = $1 and user_id = $2 order by number",
			tenant, user)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var d device
			if err := d.scan(rows); err != nil {
				return core.DBErr(err)
			}
			items = append(items, d.view())
		}
		return core.DBErr(rows.Err())
	})
	if err != nil {
		return err
	}
	return core.OK(c, items)
}

func getDevice(app *core.App, c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tenant, err := caller.ActiveCompany()
	if err != nil {
		return err
	}
	var d device
	err = app.DB.Read(ctx, tenant, func(q core.Querier) error {
		return d.scan(q.QueryRow(ctx, "select "+deviceColumns+" from sync_device where tenant_id = $1 and id = $2", tenant, id))
	})
	if core.IsNoRows(err) || (err == nil && d.UserID != caller.UserID && !caller.Can(usersRead)) {
		return core.NotFound()
	}
	if err != nil {
		return core.DBErr(err)
	}
	return core.OK(c, d.view())
}

func deleteDevice(app *core.App, c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tenant, err := caller.ActiveCompany()
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	var d device
	err = d.scan(tx.Row("select "+deviceColumns+" from sync_device where tenant_id = $1 and id = $2 for update", tx.Tenant, id))
	if core.IsNoRows(err) {
		return core.NotFound()
	}
	if err != nil {
		return core.DBErr(err)
	}
	if d.UserID != caller.UserID {
		// Who does not see the users does not learn the device exists
		if !caller.Can(usersRead) {
			return core.NotFound()
		}
		if err := caller.Require(usersUpdate); err != nil {
			return err
		}
	}
	if d.RevokedAt == nil {
		if err := tx.X("update sync_device set revoked_at = $3, push_token = null where tenant_id = $1 and id = $2",
			tx.Tenant, id, tx.Now); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

// checkDevice: a sync that names its device (deviceId) is refused once the device is revoked
// (401) or when it is another user's (409); an unknown one is let through
func checkDevice(app *core.App, c fiber.Ctx, caller *core.Caller, tenant string) error {
	text, ok := core.OriginOf(c).Param("deviceId")
	if !ok {
		return nil
	}
	id, err := uuid.Parse(text)
	if err != nil {
		return core.Invalid("deviceId", "Informe um id válido.")
	}
	return app.DB.Read(c.Context(), tenant, func(q core.Querier) error {
		var user uuid.UUID
		var revokedAt *time.Time
		err := q.QueryRow(c.Context(), "select user_id, revoked_at from sync_device where tenant_id = $1 and id = $2", tenant, id).
			Scan(&user, &revokedAt)
		switch {
		case core.IsNoRows(err):
			return nil
		case err != nil:
			return core.DBErr(err)
		case revokedAt != nil:
			return revoked()
		case user != caller.UserID:
			return otherUsers()
		}
		return nil
	})
}

func deviceSchema() core.JSONObject {
	nullable := core.JSONObject{"type": []any{"string", "null"}}
	instant := core.JSONObject{"type": "string", "format": "date-time"}
	return core.JSONObject{
		"type": "object",
		"required": []any{"id", "userId", "number", "platform", "name", "appVersion", "hasPushToken", "pending",
			"lastSeenAt", "revokedAt", "createdAt"},
		"properties": core.JSONObject{
			"id":           core.JSONObject{"type": "string", "format": "uuid"},
			"userId":       core.JSONObject{"type": "string", "format": "uuid"},
			"number":       core.JSONObject{"type": "integer", "description": "O número curto do aparelho na empresa, para o código provisório"},
			"platform":     core.JSONObject{"type": "string", "enum": []any{"ios", "android", "windows"}},
			"name":         nullable,
			"appVersion":   nullable,
			"hasPushToken": core.JSONObject{"type": "boolean"},
			"pending":      core.JSONObject{"type": "integer", "description": "Itens na fila de envio, informados pelo aparelho"},
			"lastSeenAt":   instant,
			"revokedAt":    core.JSONObject{"type": []any{"string", "null"}, "format": "date-time"},
			"createdAt":    instant,
		},
		"description": "Um aparelho que sincroniza",
	}
}

func problemDoc(description string) core.JSONObject {
	return core.JSONObject{"description": description, "content": core.JSONObject{
		"application/problem+json": core.JSONObject{"schema": core.JSONObject{"$ref": "#/components/schemas/Problem"}}}}
}

func idParameter() core.JSONObject {
	return core.JSONObject{"name": "id", "in": "path", "required": true, "description": "O id do aparelho, criado por ele",
		"schema": core.JSONObject{"type": "string", "format": "uuid"}}
}

func putDeviceDocument() core.Doc {
	device := core.JSONObject{"$ref": "#/components/schemas/SyncDevice"}
	return core.Doc{
		Op: core.JSONObject{
			"tags":        []any{"Sync"},
			"summary":     "Registra o aparelho ou atualiza a fila dele",
			"description": "O id é do aparelho. Na primeira vez, 201 com o número curto (sequencial na empresa); depois, 200, com o mesmo número. A cada sincronização o aparelho informa pending (os itens da sua fila). pushToken ausente mantém o guardado; vazio o apaga. Desconectado: 401 device_revoked. De outro usuário: 409 device_conflict.",
			"security":    []any{core.JSONObject{"Bearer": []any{}}},
			"parameters":  []any{idParameter()},
			"requestBody": core.JSONObject{"required": true, "content": core.JSONObject{
				"application/json": core.JSONObject{"schema": core.JSONObject{"$ref": "#/components/schemas/SyncDeviceInput"}}}},
			"responses": core.JSONObject{
				"200": core.JSONObject{"description": "O aparelho", "content": core.JSONObject{"application/json": core.JSONObject{"schema": device}}},
				"201": core.JSONObject{"description": "O aparelho registrado", "content": core.JSONObject{"application/json": core.JSONObject{"schema": device}}},
				"401": problemDoc("Autenticação necessária, ou o aparelho foi desconectado"),
				"403": problemDoc("Sem a permissão"),
				"409": problemDoc("O aparelho é de outro usuário"),
				"422": problemDoc("Dados inválidos"),
			},
		},
		Schemas: map[string]core.JSONObject{
			"SyncDevice": deviceSchema(),
			"SyncDeviceInput": {
				"type":     "object",
				"required": []any{"platform"},
				"properties": core.JSONObject{
					"platform":   core.JSONObject{"type": "string", "enum": []any{"ios", "android", "windows"}},
					"name":       core.JSONObject{"type": []any{"string", "null"}, "maxLength": 100},
					"appVersion": core.JSONObject{"type": []any{"string", "null"}, "maxLength": 30},
					"pushToken":  core.JSONObject{"type": []any{"string", "null"}, "maxLength": 255},
					"pending":    core.JSONObject{"type": "integer", "minimum": 0},
				},
			},
		},
	}
}

func listDevicesDocument() core.Doc {
	return core.Doc{Op: core.JSONObject{
		"tags":        []any{"Sync"},
		"summary":     "Os aparelhos de um usuário",
		"description": "Sem userId, os do usuário; os de outro pedem users.read. Os desconectados vêm com revokedAt.",
		"security":    []any{core.JSONObject{"Bearer": []any{}}},
		"parameters": []any{core.JSONObject{"name": "userId", "in": "query", "description": "O usuário (padrão: quem chama)",
			"schema": core.JSONObject{"type": "string", "format": "uuid"}}},
		"responses": core.JSONObject{
			"200": core.JSONObject{"description": "Os aparelhos, pelo número", "content": core.JSONObject{"application/json": core.JSONObject{
				"schema": core.JSONObject{"type": "array", "items": core.JSONObject{"$ref": "#/components/schemas/SyncDevice"}}}}},
			"401": problemDoc("Autenticação necessária"),
			"403": problemDoc("Sem a permissão"),
			"422": problemDoc("userId inválido"),
		},
	}}
}

func getDeviceDocument() core.Doc {
	return core.Doc{Op: core.JSONObject{
		"tags":        []any{"Sync"},
		"summary":     "Um aparelho",
		"description": "O do usuário, ou o de outro com users.read.",
		"security":    []any{core.JSONObject{"Bearer": []any{}}},
		"parameters":  []any{idParameter()},
		"responses": core.JSONObject{
			"200": core.JSONObject{"description": "O aparelho", "content": core.JSONObject{"application/json": core.JSONObject{
				"schema": core.JSONObject{"$ref": "#/components/schemas/SyncDevice"}}}},
			"401": problemDoc("Autenticação necessária"),
			"404": problemDoc("Não encontrado"),
		},
	}}
}

func deleteDeviceDocument() core.Doc {
	return core.Doc{Op: core.JSONObject{
		"tags":        []any{"Sync"},
		"summary":     "Desconecta o aparelho",
		"description": "O próprio, ou o de outro usuário com users.update. Depois disso o aparelho recebe 401 device_revoked e apaga o que guarda. Repetir responde 204.",
		"security":    []any{core.JSONObject{"Bearer": []any{}}},
		"parameters":  []any{idParameter()},
		"responses": core.JSONObject{
			"204": core.JSONObject{"description": "Desconectado"},
			"401": problemDoc("Autenticação necessária"),
			"403": problemDoc("Sem a permissão"),
			"404": problemDoc("Não encontrado"),
		},
	}}
}
