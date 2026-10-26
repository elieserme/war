//! The OpenAPI document (/openapi/v1.json) and the Scalar page that reads it (/docs). The
//! CRUD of each Spec is described from its fields; the other routes are described by hand,
//! with their bodies and answers as the API writes them (camelCase, decimals as strings).

use std::sync::LazyLock;

use axum::Router;
use axum::http::header;
use axum::response::{IntoResponse, Response};
use axum::routing::get;
use serde_json::{Map, Value, json};

use super::model::{Field, Kind, Mode};
use super::resource::Spec;
use super::validation::Rule;
use crate::state::AppState;

fn kind_schema(kind: Kind) -> Value {
    match kind {
        Kind::Text => json!({"type": "string"}),
        Kind::Uuid => json!({"type": "string", "format": "uuid"}),
        Kind::Bool => json!({"type": "boolean"}),
        Kind::SmallInt | Kind::Int => json!({"type": "integer", "format": "int32"}),
        Kind::BigInt => json!({"type": "integer", "format": "int64"}),
        Kind::Decimal(_) => {
            json!({"type": "string", "format": "decimal", "pattern": "^-?\\d+(\\.\\d+)?$"})
        }
        Kind::Date => json!({"type": "string", "format": "date"}),
        Kind::Instant => json!({"type": "string", "format": "date-time"}),
        Kind::TextList => json!({"type": "array", "items": {"type": "string"}}),
        Kind::UuidList => json!({"type": "array", "items": {"type": "string", "format": "uuid"}}),
        Kind::Json => json!({}),
    }
}

fn field_schema(field: &Field) -> Value {
    let mut schema = kind_schema(field.kind);
    let object = schema.as_object_mut().expect("an object");
    for rule in field.rules {
        match rule {
            Rule::Size(min, max) => {
                let (lo, hi) = if field.kind.is_list() {
                    ("minItems", "maxItems")
                } else {
                    ("minLength", "maxLength")
                };
                if *min > 0 {
                    object.insert(lo.into(), json!(min));
                }
                if *max < usize::MAX {
                    object.insert(hi.into(), json!(max));
                }
            }
            Rule::Min(n) => {
                object.insert("minimum".into(), json!(n));
            }
            Rule::Max(n) => {
                object.insert("maximum".into(), json!(n));
            }
            Rule::Pattern(pattern, _) => {
                object.insert("pattern".into(), json!(format!("^(?:{pattern})$")));
            }
            Rule::Email => {
                object.insert("format".into(), json!("email"));
            }
            _ => {}
        }
    }
    if let Some(doc) = field.doc {
        object.insert("description".into(), json!(doc));
    }
    if field.mode != Mode::ReadWrite {
        object.insert("readOnly".into(), json!(true));
    }
    schema
}

fn required(fields: &[Field]) -> Vec<&'static str> {
    fields
        .iter()
        .filter(|f| {
            f.mode == Mode::ReadWrite
                && f.rules
                    .iter()
                    .any(|r| matches!(r, Rule::NotNull | Rule::NotBlank | Rule::NotEmpty))
        })
        .map(|f| f.name)
        .collect()
}

fn object(fields: &[Field], extra: Vec<(&str, Value)>) -> Value {
    let mut properties = Map::new();
    properties.insert("id".into(), json!({"type": "string", "format": "uuid"}));
    for field in fields.iter().filter(|f| f.answered()) {
        properties.insert(field.name.into(), field_schema(field));
    }
    for (name, schema) in extra {
        properties.insert(name.into(), schema);
    }
    let mut schema = json!({"type": "object", "properties": properties});
    let required = required(fields);
    if !required.is_empty() {
        schema["required"] = json!(required);
    }
    schema
}

fn reference(name: &str) -> Value {
    json!({"$ref": format!("#/components/schemas/{name}")})
}

fn body(name: &str) -> Value {
    json!({"required": true, "content": {"application/json": {"schema": reference(name)}}})
}

fn answer(description: &str, schema: Option<Value>) -> Value {
    match schema {
        Some(schema) => {
            json!({"description": description, "content": {"application/json": {"schema": schema}}})
        }
        None => json!({"description": description}),
    }
}

fn problem(description: &str) -> Value {
    json!({"description": description, "content": {"application/problem+json": {"schema": reference("Problem")}}})
}

/// The document as it is built
struct Doc {
    paths: Map<String, Value>,
    schemas: Map<String, Value>,
}

const PAGE: [(&str, &str); 3] = [
    ("page", "Página, a partir de 0"),
    ("size", "Itens por página (padrão 20)"),
    (
        "sort",
        "Campo da ordenação, com ,asc ou ,desc; pode repetir",
    ),
];

impl Doc {
    fn op(
        &mut self,
        method: &str,
        path: &str,
        tag: &str,
        summary: &str,
        mut operation: Value,
        anonymous: bool,
    ) {
        let o = operation.as_object_mut().expect("an object");
        o.insert("tags".into(), json!([tag]));
        o.insert("summary".into(), json!(summary));
        let responses = o.entry("responses").or_insert_with(|| json!({}));
        if !anonymous {
            responses["401"] = problem("Autenticação necessária");
            responses["403"] = problem("Sem a permissão");
            o.insert("security".into(), json!([{"Bearer": []}]));
        } else {
            o.insert("security".into(), json!([]));
        }
        let params: Vec<String> = path
            .split('/')
            .filter(|s| s.starts_with('{'))
            .map(|s| s.trim_matches(['{', '}']).to_string())
            .collect();
        if !params.is_empty() {
            let list = o.entry("parameters").or_insert_with(|| json!([]));
            for name in params {
                let schema = if name == "id" || name == "familyId" {
                    kind_schema(Kind::Uuid)
                } else {
                    kind_schema(Kind::Text)
                };
                list.as_array_mut()
                    .expect("a list")
                    .push(json!({"name": name, "in": "path", "required": true, "schema": schema}));
            }
        }
        self.paths
            .entry(path.to_string())
            .or_insert_with(|| json!({}))[method] = operation;
    }

    fn paged(item: Value, filters: bool) -> Value {
        let mut parameters: Vec<Value> = PAGE
            .iter()
            .map(|(name, description)| {
                let schema = if *name == "sort" {
                    json!({"type": "string"})
                } else {
                    json!({"type": "integer", "minimum": 0})
                };
                json!({"name": name, "in": "query", "description": description, "schema": schema})
            })
            .collect();
        if filters {
            parameters.push(json!({"name": "q", "in": "query", "description": "Busca por texto", "schema": {"type": "string"}}));
        }
        json!({
            "parameters": parameters,
            "responses": {"200": {
                "description": "Uma página; X-Total-Count tem o total e Link as outras páginas",
                "headers": {
                    "X-Total-Count": {"schema": {"type": "integer"}},
                    "Link": {"schema": {"type": "string"}},
                },
                "content": {"application/json": {"schema": {"type": "array", "items": item}}},
            }},
        })
    }

    fn resource(&mut self, path: &str, spec: &Spec) {
        let name = spec.entity;
        let mut extra = vec![];
        for child in spec.children {
            let child_name = format!("{name}{}", capitalize(child.name.trim_end_matches('s')));
            self.schemas
                .insert(child_name.clone(), object(child.fields, vec![]));
            extra.push((
                child.name,
                json!({"type": "array", "items": reference(&child_name)}),
            ));
        }
        self.schemas
            .insert(name.to_string(), object(spec.fields, extra));
        let revision = format!("RevisionOf{name}");
        self.schemas.insert(
            revision.clone(),
            json!({"type": "object", "properties": {
                "revision": {"type": "integer", "format": "int64"},
                "timestamp": {"type": "string", "format": "date-time"},
                "userId": {"type": "string", "format": "uuid"},
                "type": {"type": "string", "enum": ["create", "update", "delete"]},
                "data": reference(name),
            }}),
        );
        let tag = format!("{name}s");
        let one = format!("{path}/{{id}}");
        let mut list = Doc::paged(reference(name), true);
        let mut filters = list["parameters"].as_array().cloned().unwrap_or_default();
        filters.push(json!({
            "name": "filters", "in": "query", "style": "form", "explode": true,
            "description": "Filtros por campo: campo=valor, campo:contains=, campo:in=a&campo:in=b, campo:gte=, campo:null=true ...",
            "schema": {"type": "object", "additionalProperties": {"type": "string"}},
        }));
        list["parameters"] = Value::Array(filters);
        self.op(
            "get",
            path,
            &tag,
            &format!("Lista ({})", spec.action("read")),
            list,
            false,
        );
        self.op(
            "post",
            path,
            &tag,
            &format!("Cria ({})", spec.action("create")),
            json!({"requestBody": body(name), "responses": {
                "201": answer("Criado; Location aponta para ele", Some(reference(name))),
                "409": {"description": "Já existe"},
                "422": problem("Dados inválidos"),
            }}),
            false,
        );
        self.op(
            "get",
            &format!("{path}/count"),
            &tag,
            "Total de registros",
            json!({"responses": {"200": answer("O total", Some(json!({"type": "integer", "format": "int64"})))}}),
            false,
        );
        self.op(
            "get",
            &format!("{path}/trash"),
            &tag,
            "Lixeira",
            Doc::paged(reference(&revision), false),
            false,
        );
        self.op(
            "get",
            &one,
            &tag,
            "Um registro",
            json!({"responses": {"200": answer("O registro", Some(reference(name))), "404": problem("Não encontrado")}}),
            false,
        );
        self.op(
            "put",
            &one,
            &tag,
            &format!(
                "Altera ou cria com o id ({} / {})",
                spec.action("update"),
                spec.action("create")
            ),
            json!({"requestBody": body(name), "responses": {
                "201": answer("Criado", Some(reference(name))),
                "204": {"description": "Alterado"},
                "409": {"description": "Conflito"},
                "422": problem("Dados inválidos"),
            }}),
            false,
        );
        self.op(
            "delete",
            &one,
            &tag,
            &format!("Exclui ({})", spec.action("delete")),
            json!({"responses": {"204": {"description": "Excluído"}, "404": problem("Não encontrado"), "409": {"description": "Em uso"}}}),
            false,
        );
        self.op(
            "get",
            &format!("{one}/revisions"),
            &tag,
            &format!("Histórico ({})", spec.action("audit")),
            json!({"responses": {"200": answer("As revisões, da mais antiga", Some(json!({"type": "array", "items": reference(&revision)}))), "404": problem("Não encontrado")}}),
            false,
        );
        self.op(
            "post",
            &format!("{one}/restore"),
            &tag,
            "Restaura da lixeira",
            json!({"responses": {"200": answer("Restaurado", Some(reference(name))), "404": problem("Não está na lixeira"), "409": {"description": "Já existe"}}}),
            false,
        );
    }

    fn schema(&mut self, name: &str, schema: Value) {
        self.schemas.insert(name.to_string(), schema);
    }
}

fn capitalize(text: &str) -> String {
    let mut chars = text.chars();
    chars
        .next()
        .map(|c| c.to_uppercase().collect::<String>() + chars.as_str())
        .unwrap_or_default()
}

fn props(list: &[(&str, Value)]) -> Value {
    let map: Map<String, Value> = list
        .iter()
        .map(|(k, v)| (k.to_string(), v.clone()))
        .collect();
    json!({"type": "object", "properties": map})
}

fn s() -> Value {
    json!({"type": "string"})
}
fn uuid() -> Value {
    kind_schema(Kind::Uuid)
}
fn at() -> Value {
    kind_schema(Kind::Instant)
}
fn strings() -> Value {
    json!({"type": "array", "items": {"type": "string"}})
}
fn uuids() -> Value {
    kind_schema(Kind::UuidList)
}
fn b() -> Value {
    json!({"type": "boolean"})
}

fn auth(doc: &mut Doc) {
    doc.schema(
        "Problem",
        props(&[
            ("type", s()),
            ("title", s()),
            ("status", json!({"type": "integer"})),
            ("code", s()),
            ("detail", s()),
            (
                "errors",
                json!({"type": "object", "additionalProperties": strings()}),
            ),
            ("requestId", s()),
        ]),
    );
    doc.schema(
        "UserView",
        props(&[
            ("id", uuid()),
            ("name", s()),
            ("email", s()),
            ("phone", s()),
            ("locale", s()),
            ("avatarUrl", s()),
            ("avatarThumbUrl", s()),
        ]),
    );
    doc.schema(
        "CompanyView",
        props(&[
            ("id", s()),
            ("cnpj", s()),
            ("legalName", s()),
            ("tradeName", s()),
            ("logoUrl", s()),
            ("logoThumbUrl", s()),
        ]),
    );
    doc.schema(
        "CompanyAccess",
        props(&[
            ("tenantId", s()),
            ("cnpj", s()),
            ("tradeName", s()),
            ("roles", strings()),
        ]),
    );
    let companies = json!({"type": "array", "items": reference("CompanyAccess")});
    doc.schema(
        "AuthResponse",
        props(&[
            ("accessToken", s()),
            ("accessTokenExpiresAt", at()),
            ("refreshToken", s()),
            ("refreshTokenExpiresAt", at()),
            ("user", reference("UserView")),
            ("company", reference("CompanyView")),
            ("roles", strings()),
            ("permissions", strings()),
            ("companies", companies.clone()),
        ]),
    );
    doc.schema(
        "MeResponse",
        props(&[
            ("user", reference("UserView")),
            ("company", reference("CompanyView")),
            ("roles", strings()),
            ("permissions", strings()),
            ("stores", uuids()),
            ("companies", companies),
        ]),
    );
    doc.schema(
        "SignUpRequest",
        props(&[
            (
                "user",
                props(&[("name", s()), ("email", s()), ("password", s()), ("phone", s()), ("acceptTerms", b())]),
            ),
            (
                "company",
                props(&[
                    ("cnpj", s()),
                    ("legalName", s()),
                    ("tradeName", s()),
                    ("taxRegime", json!({"type": "string", "enum": ["mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"]})),
                    ("stateRegistration", s()),
                    ("email", s()),
                    ("phone", s()),
                    (
                        "address",
                        props(&[
                            ("zipCode", s()),
                            ("street", s()),
                            ("number", s()),
                            ("complement", s()),
                            ("district", s()),
                            ("city", s()),
                            ("cityIbgeCode", s()),
                            ("state", s()),
                        ]),
                    ),
                ]),
            ),
        ]),
    );
    doc.schema(
        "SignInRequest",
        props(&[
            ("email", s()),
            ("password", s()),
            ("tenantId", json!({"type": "string", "description": "A empresa em que entrar (CNPJ), quando o usuário tem mais de uma; sem ele, a última usada"})),
        ]),
    );
    doc.schema("RefreshRequest", props(&[("refreshToken", s())]));
    doc.schema(
        "SignOutRequest",
        props(&[("refreshToken", s()), ("allDevices", b())]),
    );
    doc.schema("RecoverPasswordRequest", props(&[("email", s())]));
    doc.schema(
        "ResetPasswordRequest",
        props(&[("token", s()), ("newPassword", s())]),
    );
    doc.schema(
        "ChangePasswordRequest",
        props(&[("currentPassword", s()), ("newPassword", s())]),
    );
    doc.schema(
        "UpdateMeRequest",
        props(&[("name", s()), ("phone", s()), ("locale", s())]),
    );
    doc.schema("SwitchTenantRequest", props(&[("tenantId", s())]));
    doc.schema(
        "SessionView",
        props(&[
            ("familyId", uuid()),
            ("companyId", s()),
            ("companyName", s()),
            ("startedAt", at()),
            ("lastUsedAt", at()),
            ("expiresAt", at()),
            ("userAgent", s()),
            ("ip", s()),
            ("current", b()),
        ]),
    );
    doc.schema(
        "InvitationPreview",
        props(&[
            ("companyName", s()),
            ("email", s()),
            ("hasAccount", b()),
            ("expiresAt", at()),
        ]),
    );
    doc.schema(
        "AcceptInvitationRequest",
        props(&[("name", s()), ("password", s())]),
    );
    let file = json!({"required": true, "content": {"multipart/form-data": {"schema": props(&[("file", json!({"type": "string", "format": "binary"}))])}}});
    let tag = "Auth";
    let ok = |name: &str| json!({"200": answer("OK", Some(reference(name)))});
    let none = json!({"204": {"description": "Feito"}});
    let routes: Vec<(&str, &str, &str, Value, bool)> = vec![
        (
            "post",
            "/v1/auth/signup",
            "Cadastra a empresa e o proprietário",
            json!({"requestBody": body("SignUpRequest"), "responses": {"201": answer("Criado", Some(reference("AuthResponse"))), "409": problem("Já cadastrado"), "422": problem("Dados inválidos")}}),
            true,
        ),
        (
            "post",
            "/v1/auth/signin",
            "Entra com e-mail e senha",
            json!({"requestBody": body("SignInRequest"), "responses": {"200": answer("OK", Some(reference("AuthResponse"))), "401": problem("Credenciais inválidas"), "403": problem("Sem acesso")}}),
            true,
        ),
        (
            "post",
            "/v1/auth/refresh",
            "Troca o refresh token",
            json!({"requestBody": body("RefreshRequest"), "responses": {"200": answer("OK", Some(reference("AuthResponse"))), "401": problem("Sessão inválida")}}),
            true,
        ),
        (
            "post",
            "/v1/auth/signout",
            "Sai (desta sessão ou de todas)",
            json!({"requestBody": body("SignOutRequest"), "responses": none.clone()}),
            false,
        ),
        (
            "post",
            "/v1/auth/recover-password",
            "Envia o link de nova senha",
            json!({"requestBody": body("RecoverPasswordRequest"), "responses": {"202": {"description": "Aceito"}}}),
            true,
        ),
        (
            "post",
            "/v1/auth/reset-password",
            "Define a senha pelo link",
            json!({"requestBody": body("ResetPasswordRequest"), "responses": {"204": {"description": "Feito"}, "422": problem("Link inválido")}}),
            true,
        ),
        (
            "post",
            "/v1/auth/change-password",
            "Troca a senha",
            json!({"requestBody": body("ChangePasswordRequest"), "responses": {"204": {"description": "Feito"}, "422": problem("Senha inválida")}}),
            false,
        ),
        (
            "get",
            "/v1/auth/me",
            "O usuário e a empresa atuais",
            json!({"responses": ok("MeResponse")}),
            false,
        ),
        (
            "put",
            "/v1/auth/me",
            "Altera o perfil",
            json!({"requestBody": body("UpdateMeRequest"), "responses": ok("MeResponse")}),
            false,
        ),
        (
            "put",
            "/v1/auth/me/avatar",
            "Envia a foto",
            json!({"requestBody": file.clone(), "responses": ok("MeResponse")}),
            false,
        ),
        (
            "delete",
            "/v1/auth/me/avatar",
            "Remove a foto",
            json!({"responses": none.clone()}),
            false,
        ),
        (
            "post",
            "/v1/auth/switch-tenant",
            "Troca de empresa",
            json!({"requestBody": body("SwitchTenantRequest"), "responses": ok("AuthResponse")}),
            false,
        ),
        (
            "get",
            "/v1/auth/sessions",
            "As sessões abertas",
            json!({"responses": {"200": answer("OK", Some(json!({"type": "array", "items": reference("SessionView")})))}}),
            false,
        ),
        (
            "delete",
            "/v1/auth/sessions/{familyId}",
            "Encerra uma sessão",
            json!({"responses": {"204": {"description": "Feito"}, "404": problem("Não encontrada")}}),
            false,
        ),
        (
            "get",
            "/v1/auth/invitations/{token}",
            "O convite do link",
            json!({"responses": {"200": answer("OK", Some(reference("InvitationPreview"))), "404": problem("Não encontrado")}}),
            true,
        ),
        (
            "post",
            "/v1/auth/invitations/{token}/accept",
            "Aceita o convite",
            json!({"requestBody": body("AcceptInvitationRequest"), "responses": {"200": answer("OK", Some(reference("AuthResponse"))), "404": problem("Não encontrado")}}),
            true,
        ),
    ];
    for (method, path, summary, operation, anonymous) in routes {
        doc.op(method, path, tag, summary, operation, anonymous);
    }
    doc.op(
        "put",
        "/v1/companies/current/logo",
        "Companies",
        "Envia o logo (company.update)",
        json!({"requestBody": file, "responses": ok("CompanyView")}),
        false,
    );
    doc.op(
        "delete",
        "/v1/companies/current/logo",
        "Companies",
        "Remove o logo (company.update)",
        json!({"responses": none}),
        false,
    );
}

fn users(doc: &mut Doc) {
    let role = props(&[("id", uuid()), ("code", s()), ("name", s())]);
    doc.schema(
        "MemberView",
        props(&[
            ("id", uuid()),
            (
                "user",
                props(&[("id", uuid()), ("name", s()), ("email", s())]),
            ),
            ("roles", json!({"type": "array", "items": role})),
            ("storeIds", uuids()),
            (
                "status",
                json!({"type": "string", "enum": ["active", "suspended"]}),
            ),
            ("isOwner", b()),
            ("jobTitle", s()),
            ("commissionPercent", kind_schema(Kind::Decimal(4))),
            ("defaultStoreId", uuid()),
            ("joinedAt", at()),
        ]),
    );
    doc.schema(
        "MemberUpdate",
        props(&[
            ("roleIds", uuids()),
            ("storeIds", uuids()),
            (
                "status",
                json!({"type": "string", "enum": ["active", "suspended"]}),
            ),
            ("jobTitle", s()),
            ("commissionPercent", kind_schema(Kind::Decimal(4))),
            ("defaultStoreId", uuid()),
        ]),
    );
    doc.schema(
        "RevisionOfMembership",
        props(&[
            ("revision", json!({"type": "integer"})),
            ("timestamp", at()),
            ("userId", uuid()),
            ("type", s()),
            ("data", json!({"type": "object"})),
        ]),
    );
    doc.schema(
        "InvitationView",
        props(&[
            ("id", uuid()),
            ("email", s()),
            ("name", s()),
            ("roleIds", uuids()),
            ("storeIds", uuids()),
            (
                "status",
                json!({"type": "string", "enum": ["pending", "accepted", "revoked", "expired"]}),
            ),
            ("expiresAt", at()),
            ("createdAt", at()),
            ("acceptedAt", at()),
        ]),
    );
    doc.schema(
        "InvitationRequest",
        props(&[
            ("email", s()),
            ("name", s()),
            ("roleIds", uuids()),
            ("storeIds", uuids()),
        ]),
    );
    doc.schema(
        "ModuleView",
        props(&[
            ("module", s()),
            (
                "permissions",
                json!({"type": "array", "items": props(&[("code", s()), ("description", s())])}),
            ),
        ]),
    );
    let member = || json!({"200": answer("OK", Some(reference("MemberView"))), "404": problem("Não encontrado")});
    doc.op(
        "get",
        "/v1/users",
        "Users",
        "Lista os membros (users.read)",
        Doc::paged(reference("MemberView"), false),
        false,
    );
    doc.op(
        "get",
        "/v1/users/trash",
        "Users",
        "Lixeira (users.delete)",
        Doc::paged(reference("RevisionOfMembership"), false),
        false,
    );
    doc.op(
        "get",
        "/v1/users/{id}",
        "Users",
        "Um membro (users.read)",
        json!({"responses": member()}),
        false,
    );
    doc.op(
        "put",
        "/v1/users/{id}",
        "Users",
        "Altera perfis, lojas e situação (users.update)",
        json!({"requestBody": body("MemberUpdate"), "responses": member()}),
        false,
    );
    doc.op("delete", "/v1/users/{id}", "Users", "Remove da empresa (users.delete)", json!({"responses": {"204": {"description": "Feito"}, "404": problem("Não encontrado"), "409": problem("Último proprietário")}}), false);
    doc.op(
        "post",
        "/v1/users/{id}/restore",
        "Users",
        "Restaura (users.delete)",
        json!({"responses": member()}),
        false,
    );
    doc.op("get", "/v1/users/{id}/revisions", "Users", "Histórico (users.audit)", json!({"responses": {"200": answer("OK", Some(json!({"type": "array", "items": reference("RevisionOfMembership")})))}}), false);
    doc.op("get", "/v1/users/invitations", "Invitations", "Os convites (users.read)", json!({"responses": {"200": answer("OK", Some(json!({"type": "array", "items": reference("InvitationView")})))}}), false);
    doc.op("post", "/v1/users/invitations", "Invitations", "Convida (users.invite)", json!({"requestBody": body("InvitationRequest"), "responses": {"201": answer("Criado", Some(reference("InvitationView"))), "409": problem("Já convidado")}}), false);
    doc.op("post", "/v1/users/invitations/{id}/resend", "Invitations", "Reenvia (users.invite)", json!({"responses": {"200": answer("OK", Some(reference("InvitationView"))), "404": problem("Não encontrado")}}), false);
    doc.op(
        "delete",
        "/v1/users/invitations/{id}",
        "Invitations",
        "Revoga (users.invite)",
        json!({"responses": {"204": {"description": "Feito"}, "404": problem("Não encontrado")}}),
        false,
    );
    doc.op("get", "/v1/permissions", "Permissions", "O catálogo de permissões (roles.read)", json!({"responses": {"200": answer("OK", Some(json!({"type": "array", "items": reference("ModuleView")})))}}), false);
}

fn utils(doc: &mut Doc) {
    let any = || json!({"200": answer("OK", Some(json!({"type": "object"}))), "404": problem("Não encontrado")});
    doc.op(
        "get",
        "/v1/utils/cep/{cep}",
        "Utils",
        "Endereço do CEP",
        json!({"responses": any()}),
        true,
    );
    doc.op(
        "get",
        "/v1/utils/cnpj/{cnpj}",
        "Utils",
        "Dados públicos do CNPJ",
        json!({"responses": any()}),
        true,
    );
    doc.op(
        "get",
        "/v1/utils/ibge/cities",
        "Utils",
        "Municípios da UF",
        json!({"parameters": [{"name": "state", "in": "query", "required": true, "schema": s()}], "responses": {"200": answer("OK", Some(json!({"type": "array", "items": {"type": "object"}})))}}),
        false,
    );
    doc.op("get", "/v1/utils/banks", "Utils", "Bancos", json!({"responses": {"200": answer("OK", Some(json!({"type": "array", "items": {"type": "object"}})))}}), false);
    doc.op(
        "get",
        "/v1/enums",
        "Utils",
        "Os valores e rótulos dos enums",
        json!({"responses": {"200": answer("OK", Some(json!({"type": "object", "additionalProperties": {"type": "array", "items": props(&[("value", s()), ("label", s())])}})))}}),
        false,
    );
    let health = json!({"responses": {"200": answer("UP", Some(json!({"type": "object"}))), "503": {"description": "DOWN"}}});
    for path in ["/q/health", "/q/health/live", "/q/health/ready"] {
        doc.op("get", path, "Health", "Saúde", health.clone(), true);
    }
}

fn decimal() -> Value {
    json!({"type": "string", "pattern": "^-?[0-9]+(\\.[0-9]+)?$"})
}

fn query(name: &str, schema: Value, description: &str) -> Value {
    json!({"name": name, "in": "query", "description": description, "schema": schema})
}

fn file_body(extra: &[(&str, Value)]) -> Value {
    let mut properties = vec![("file", json!({"type": "string", "format": "binary"}))];
    properties.extend(extra.iter().cloned());
    json!({"required": true, "content": {"multipart/form-data": {"schema": props(&properties)}}})
}

/// The routes of the registers beyond their CRUD (03 §4, §5)
fn catalog(doc: &mut Doc) {
    doc.schema(
        "CategoryNode",
        props(&[
            ("data", reference("ProductCategory")),
            (
                "children",
                json!({"type": "array", "items": reference("CategoryNode")}),
            ),
        ]),
    );
    doc.op("get", "/v1/product-categories/tree", "ProductCategorys", "A árvore das categorias (categories.read)", json!({"responses": {"200": answer("As raízes, com os filhos", Some(json!({"type": "array", "items": reference("CategoryNode")})))}}), false);
    for (path, tag, name, permission) in [
        (
            "/v1/product-categories/{id}/image",
            "ProductCategorys",
            "ProductCategory",
            "categories.update",
        ),
        (
            "/v1/products/{id}/image",
            "Products",
            "Product",
            "products.update",
        ),
    ] {
        doc.op("put", path, tag, &format!("Troca a imagem ({permission})"), json!({"requestBody": file_body(&[]), "responses": {"200": answer("Com a imagem", Some(reference(name))), "404": problem("Não encontrado"), "415": problem("Não é multipart"), "422": problem("Imagem inválida")}}), false);
        doc.op("delete", path, tag, &format!("Remove a imagem ({permission})"), json!({"responses": {"204": {"description": "Removida"}, "404": problem("Não encontrado")}}), false);
    }
    doc.op("get", "/v1/partners/lookup", "Partners", "O parceiro do CPF ou CNPJ (partners.read)", json!({"parameters": [query("document", s(), "Com ou sem pontuação")], "responses": {"200": answer("O parceiro", Some(reference("Partner"))), "404": problem("Não encontrado"), "422": problem("Sem documento")}}), false);
    doc.op("get", "/v1/products/lookup", "Products", "O produto do código de barras ou SKU (products.read)", json!({"parameters": [query("code", s(), "Código de barras ou SKU")], "responses": {"200": answer("O produto", Some(reference("Product"))), "404": problem("Não encontrado"), "422": problem("Sem código")}}), false);
    doc.schema(
        "BulkPriceRequest",
        props(&[
            ("productIds", uuids()),
            ("categoryId", uuid()),
            (
                "mode",
                json!({"type": "string", "enum": ["percent", "fixed"]}),
            ),
            ("value", decimal()),
        ]),
    );
    doc.op("post", "/v1/products/bulk-price", "Products", "Muda o preço de venda em lote (products.update)", json!({"requestBody": body("BulkPriceRequest"), "responses": {"200": answer("Quantos mudaram", Some(props(&[("updated", json!({"type": "integer"}))]))), "422": problem("Dados inválidos")}}), false);
    doc.schema(
        "ProductImage",
        props(&[
            ("id", uuid()),
            ("productId", uuid()),
            ("altText", s()),
            ("sortOrder", json!({"type": "integer"})),
            ("url", s()),
            ("thumbUrl", s()),
        ]),
    );
    let gallery = json!({"type": "array", "items": reference("ProductImage")});
    doc.op("get", "/v1/products/{id}/images", "Products", "A galeria (products.read)", json!({"responses": {"200": answer("Em ordem", Some(gallery.clone())), "404": problem("Não encontrado")}}), false);
    doc.op("post", "/v1/products/{id}/images", "Products", "Adiciona à galeria (products.update)", json!({"requestBody": file_body(&[("altText", s())]), "responses": {"201": answer("A imagem", Some(reference("ProductImage"))), "404": problem("Não encontrado"), "422": problem("Imagem inválida")}}), false);
    doc.schema("ImageOrder", props(&[("imageIds", uuids())]));
    doc.op("put", "/v1/products/{id}/images/order", "Products", "Ordena a galeria (products.update)", json!({"requestBody": body("ImageOrder"), "responses": {"200": answer("Em ordem", Some(gallery)), "422": problem("Faltam imagens")}}), false);
    doc.op("delete", "/v1/products/{id}/images/{imageId}", "Products", "Remove da galeria (products.update)", json!({"responses": {"204": {"description": "Removida"}, "404": problem("Não encontrado")}}), false);
}

/// Balances, movements, adjustments and the actions of the stock documents (04 §6)
fn stock(doc: &mut Doc) {
    let nullable =
        || json!({"type": ["string", "null"], "description": "null sem products.view_cost"});
    doc.schema(
        "StockBalance",
        props(&[
            ("productId", uuid()),
            ("sku", s()),
            ("name", s()),
            ("warehouseId", uuid()),
            ("warehouseCode", s()),
            ("warehouseName", s()),
            ("storeId", uuid()),
            ("quantity", decimal()),
            ("reserved", decimal()),
            ("available", decimal()),
            ("averageCost", nullable()),
            ("minStock", decimal()),
            ("lastMovementAt", at()),
        ]),
    );
    doc.schema(
        "StockMovement",
        props(&[
            ("id", uuid()),
            ("productId", uuid()),
            ("sku", s()),
            ("name", s()),
            ("warehouseId", uuid()),
            ("warehouseCode", s()),
            (
                "direction",
                json!({"type": "string", "enum": ["in", "out"]}),
            ),
            ("reason", s()),
            ("quantity", decimal()),
            ("unitCost", nullable()),
            ("totalCost", nullable()),
            ("balanceAfter", decimal()),
            ("averageCostAfter", nullable()),
            ("sourceType", s()),
            ("sourceId", uuid()),
            ("reversalOf", uuid()),
            ("notes", s()),
            ("occurredAt", at()),
            ("createdBy", uuid()),
        ]),
    );
    let with = |mut page: Value, params: &[(&str, Value, &str)]| {
        if let Some(list) = page["parameters"].as_array_mut() {
            list.extend(
                params
                    .iter()
                    .map(|(name, schema, description)| query(name, schema.clone(), description)),
            );
        }
        page
    };
    let date = || json!({"type": "string", "format": "date"});
    let balances = with(
        Doc::paged(reference("StockBalance"), true),
        &[
            ("warehouseId", uuid(), "Do depósito"),
            ("storeId", uuid(), "Dos depósitos da loja"),
            ("productId", uuid(), "Do produto"),
            ("categoryId", uuid(), "Da categoria e das subcategorias"),
            ("belowMin", b(), "Abaixo do estoque mínimo"),
            ("nonZero", b(), "Com saldo"),
        ],
    );
    doc.op(
        "get",
        "/v1/stock/balances",
        "Stock",
        "Saldos, por nome do produto (stock.read)",
        balances,
        false,
    );
    let movements = with(
        Doc::paged(reference("StockMovement"), false),
        &[
            ("productId", uuid(), "Do produto"),
            ("warehouseId", uuid(), "Do depósito"),
            (
                "reason",
                s(),
                "initial, purchase, sale, adjustment, transfer_in, inventory, loss, reversal ...",
            ),
            (
                "direction",
                json!({"type": "string", "enum": ["in", "out"]}),
                "Entrada ou saída",
            ),
            (
                "sourceType",
                s(),
                "manual, stock_transfer, inventory_count ...",
            ),
            ("sourceId", uuid(), "Do documento"),
            ("dateFrom", date(), "Desde o dia"),
            ("dateTo", date(), "Até o dia"),
        ],
    );
    doc.op(
        "get",
        "/v1/stock/movements",
        "Stock",
        "Movimentos, do mais novo (stock.read)",
        movements,
        false,
    );
    doc.op("get", "/v1/products/{id}/stock", "Products", "Saldo do produto em cada depósito (stock.read)", json!({"responses": {"200": answer("Os saldos", Some(json!({"type": "array", "items": reference("StockBalance")}))), "404": problem("Não encontrado")}}), false);
    let kardex = with(
        Doc::paged(reference("StockMovement"), false),
        &[
            ("warehouseId", uuid(), "Do depósito"),
            ("reason", s(), "Do motivo"),
            ("dateFrom", date(), "Desde o dia"),
            ("dateTo", date(), "Até o dia"),
        ],
    );
    doc.op(
        "get",
        "/v1/products/{id}/movements",
        "Products",
        "Kardex do produto (stock.read)",
        kardex,
        false,
    );
    doc.schema(
        "AdjustmentItem",
        props(&[
            ("productId", uuid()),
            (
                "direction",
                json!({"type": "string", "enum": ["in", "out"]}),
            ),
            ("quantity", decimal()),
            (
                "newQuantity",
                json!({"type": "string", "description": "O saldo contado: move a diferença"}),
            ),
            ("unitCost", decimal()),
            ("notes", s()),
        ]),
    );
    doc.schema(
        "Adjustment",
        props(&[
            ("warehouseId", uuid()),
            ("reason", json!({"type": "string", "enum": ["adjustment", "loss", "internal_use", "initial"]})),
            ("items", json!({"type": "array", "items": reference("AdjustmentItem")})),
        ]),
    );
    let made = props(&[
        ("id", uuid()),
        (
            "movements",
            json!({"type": "array", "items": reference("StockMovement")}),
        ),
    ]);
    doc.op("post", "/v1/stock/adjustments", "Stock", "Ajuste manual (stock.adjust)", json!({"requestBody": body("Adjustment"), "responses": {"201": answer("Os movimentos", Some(made)), "409": problem("Estoque insuficiente"), "422": problem("Dados inválidos")}}), false);
    doc.op("post", "/v1/stock/movements/{id}/reverse", "Stock", "Estorna um movimento manual (stock.adjust)", json!({"responses": {"200": answer("O estorno", Some(reference("StockMovement"))), "404": problem("Não encontrado"), "409": problem("Não estornável, já estornado ou sem saldo")}}), false);
    let transition = |name: &str| json!({"responses": {"200": answer("O documento", Some(reference(name))), "404": problem("Não encontrado"), "409": problem("Status inválido ou estoque insuficiente")}});
    for (action, summary) in [
        ("complete", "Conclui: move o estoque"),
        ("cancel", "Cancela o rascunho"),
    ] {
        doc.op(
            "post",
            &format!("/v1/stock/transfers/{{id}}/{action}"),
            "StockTransfers",
            &format!("{summary} (stock.transfer)"),
            transition("StockTransfer"),
            false,
        );
    }
    for (action, summary) in [
        ("start", "Inicia: fotografa os saldos"),
        ("close", "Fecha: ajusta as diferenças"),
        ("cancel", "Cancela"),
    ] {
        doc.op(
            "post",
            &format!("/v1/inventory-counts/{{id}}/{action}"),
            "InventoryCounts",
            &format!("{summary} (stock.inventory)"),
            transition("InventoryCount"),
            false,
        );
    }
    doc.schema(
        "Counts",
        props(&[("items", json!({"type": "array", "items": props(&[("productId", uuid()), ("countedQuantity", decimal())])}))]),
    );
    let mut counted = transition("InventoryCount");
    counted["requestBody"] = body("Counts");
    doc.op(
        "put",
        "/v1/inventory-counts/{id}/items",
        "InventoryCounts",
        "Registra as contagens (stock.inventory)",
        counted,
        false,
    );
}

fn date() -> Value {
    json!({"type": "string", "format": "date"})
}

fn with_params(mut operation: Value, params: &[(&str, Value, &str)]) -> Value {
    if let Some(list) = operation["parameters"].as_array_mut() {
        list.extend(
            params
                .iter()
                .map(|(name, schema, description)| query(name, schema.clone(), description)),
        );
    } else {
        operation["parameters"] = json!(
            params
                .iter()
                .map(|(name, schema, description)| query(name, schema.clone(), description))
                .collect::<Vec<_>>()
        );
    }
    operation
}

/// Statement, chart of accounts, installments, settlements and entries (04 §10)
fn finance(doc: &mut Doc) {
    if let Some(title) = doc.schemas.get_mut("FinancialTitle") {
        title["properties"]["paymentTermId"] = json!({"type": "string", "format": "uuid", "writeOnly": true, "description": "Divide o total pela condição"});
        title["properties"]["firstDueDate"] = json!({"type": "string", "format": "date", "writeOnly": true, "description": "Primeiro vencimento da condição"});
    }
    doc.schema(
        "FinancialTransaction",
        props(&[
            ("id", uuid()),
            ("accountId", uuid()),
            (
                "direction",
                json!({"type": "string", "enum": ["credit", "debit"]}),
            ),
            ("amount", decimal()),
            ("balanceAfter", decimal()),
            ("transactionDate", date()),
            ("description", s()),
            ("kind", s()),
            ("categoryId", uuid()),
            ("costCenterId", uuid()),
            ("partnerId", uuid()),
            ("installmentId", uuid()),
            ("principalAmount", decimal()),
            ("interestAmount", decimal()),
            ("fineAmount", decimal()),
            ("discountAmount", decimal()),
            ("transferId", uuid()),
            ("cashSessionId", uuid()),
            ("reversalOf", uuid()),
            ("reversedAt", at()),
            ("reconciled", b()),
            ("createdAt", at()),
            ("createdBy", uuid()),
        ]),
    );
    let transactions = json!({"type": "array", "items": reference("FinancialTransaction")});
    doc.schema(
        "Statement",
        props(&[
            ("accountId", uuid()),
            ("name", s()),
            ("dateFrom", date()),
            ("dateTo", date()),
            ("openingBalance", decimal()),
            ("credits", decimal()),
            ("debits", decimal()),
            ("closingBalance", decimal()),
            ("transactions", transactions),
        ]),
    );
    let statement = with_params(
        json!({"responses": {"200": answer("O extrato", Some(reference("Statement"))), "404": problem("Não encontrado"), "422": problem("Datas inválidas")}}),
        &[
            ("dateFrom", date(), "Desde o dia (30 dias antes do fim)"),
            ("dateTo", date(), "Até o dia (hoje)"),
        ],
    );
    doc.op(
        "get",
        "/v1/financial-accounts/{id}/statement",
        "FinancialAccounts",
        "Extrato da conta (financial_transactions.read)",
        statement,
        false,
    );
    doc.schema(
        "FinancialCategoryNode",
        props(&[
            ("data", reference("FinancialCategory")),
            (
                "children",
                json!({"type": "array", "items": reference("FinancialCategoryNode")}),
            ),
        ]),
    );
    doc.op("get", "/v1/financial-categories/tree", "FinancialCategorys", "O plano de contas (financial_categories.read)", json!({"responses": {"200": answer("As raízes, com os filhos", Some(json!({"type": "array", "items": reference("FinancialCategoryNode")})))}}), false);
    doc.schema("CancelRequest", props(&[("reason", s())]));
    doc.op("post", "/v1/financial-titles/{id}/cancel", "FinancialTitles", "Cancela o título sem baixas (financial_titles.cancel)", json!({"requestBody": body("CancelRequest"), "responses": {"200": answer("O título", Some(reference("FinancialTitle"))), "404": problem("Não encontrado"), "409": problem("Status inválido, com baixas ou de um documento"), "422": problem("Sem motivo")}}), false);
    doc.schema(
        "FinancialInstallmentView",
        props(&[
            ("id", uuid()),
            ("titleId", uuid()),
            ("titleCode", s()),
            (
                "kind",
                json!({"type": "string", "enum": ["receivable", "payable"]}),
            ),
            ("description", s()),
            ("partnerId", uuid()),
            ("partnerName", s()),
            ("categoryId", uuid()),
            ("installmentNumber", json!({"type": "integer"})),
            ("installmentsCount", json!({"type": "integer"})),
            ("dueDate", date()),
            ("amount", decimal()),
            ("paidAmount", decimal()),
            ("remaining", decimal()),
            ("status", s()),
            ("overdue", b()),
            ("paidAt", date()),
            ("paymentMethodId", uuid()),
            ("sourceType", s()),
            ("sourceId", uuid()),
        ]),
    );
    let installment = reference("FinancialInstallmentView");
    let list = with_params(
        Doc::paged(installment.clone(), true),
        &[
            (
                "kind",
                json!({"type": "string", "enum": ["receivable", "payable"]}),
                "A receber ou a pagar",
            ),
            ("status", s(), "open, partial, paid ou cancelled"),
            ("partnerId", uuid(), "Do parceiro"),
            ("categoryId", uuid(), "Da categoria"),
            ("dueFrom", date(), "Vence desde"),
            ("dueTo", date(), "Vence até"),
            ("overdue", b(), "Vencidas em aberto"),
            (
                "sourceType",
                s(),
                "manual, sales_order, purchase_receipt ...",
            ),
        ],
    );
    doc.op(
        "get",
        "/v1/financial-installments",
        "FinancialInstallments",
        "Agenda das parcelas, por vencimento (financial_titles.read)",
        list,
        false,
    );
    doc.op("get", "/v1/financial-installments/{id}", "FinancialInstallments", "Uma parcela (financial_titles.read)", json!({"responses": {"200": answer("A parcela", Some(installment.clone())), "404": problem("Não encontrado")}}), false);
    doc.schema(
        "Settle",
        props(&[
            ("accountId", uuid()),
            ("paymentMethodId", uuid()),
            ("paidAt", date()),
            (
                "amount",
                json!({"type": "string", "description": "O saldo da parcela quando não informado"}),
            ),
            ("interest", decimal()),
            ("fine", decimal()),
            ("discount", decimal()),
        ]),
    );
    doc.op("post", "/v1/financial-installments/{id}/settle", "FinancialInstallments", "Baixa a parcela (financial_titles.settle)", json!({"requestBody": body("Settle"), "responses": {"200": answer("A parcela", Some(installment.clone())), "404": problem("Não encontrado"), "409": problem("Status inválido"), "422": problem("Dados inválidos")}}), false);
    doc.schema(
        "SettleBatch",
        props(&[
            ("accountId", uuid()),
            ("paymentMethodId", uuid()),
            ("paidAt", date()),
            ("items", json!({"type": "array", "items": props(&[("installmentId", uuid()), ("amount", decimal()), ("interest", decimal()), ("fine", decimal()), ("discount", decimal())])})),
        ]),
    );
    doc.op("post", "/v1/financial-installments/settle-batch", "FinancialInstallments", "Baixa várias parcelas, todas ou nenhuma (financial_titles.settle)", json!({"requestBody": body("SettleBatch"), "responses": {"200": answer("As parcelas", Some(json!({"type": "array", "items": installment}))), "409": problem("Status inválido"), "422": problem("Dados inválidos")}}), false);
    let transaction = reference("FinancialTransaction");
    let list = with_params(
        Doc::paged(transaction.clone(), false),
        &[
            ("accountId", uuid(), "Da conta"),
            (
                "direction",
                json!({"type": "string", "enum": ["credit", "debit"]}),
                "Crédito ou débito",
            ),
            (
                "kind",
                s(),
                "manual, settlement, transfer, reversal, cash_* ...",
            ),
            ("categoryId", uuid(), "Da categoria"),
            ("cashSessionId", uuid(), "Do caixa"),
            ("dateFrom", date(), "Desde o dia"),
            ("dateTo", date(), "Até o dia"),
        ],
    );
    doc.op(
        "get",
        "/v1/financial-transactions",
        "FinancialTransactions",
        "Lançamentos, do mais novo (financial_transactions.read)",
        list,
        false,
    );
    doc.op("get", "/v1/financial-transactions/{id}", "FinancialTransactions", "Um lançamento (financial_transactions.read)", json!({"responses": {"200": answer("O lançamento", Some(transaction.clone())), "404": problem("Não encontrado")}}), false);
    doc.schema(
        "FinancialEntry",
        props(&[
            ("accountId", uuid()),
            (
                "direction",
                json!({"type": "string", "enum": ["credit", "debit"]}),
            ),
            ("amount", decimal()),
            ("transactionDate", date()),
            ("description", s()),
            ("categoryId", uuid()),
            ("costCenterId", uuid()),
            ("partnerId", uuid()),
        ]),
    );
    doc.op("post", "/v1/financial-transactions", "FinancialTransactions", "Receita ou despesa à vista (financial_transactions.create)", json!({"requestBody": body("FinancialEntry"), "responses": {"201": answer("O lançamento", Some(transaction.clone())), "422": problem("Dados inválidos")}}), false);
    doc.schema("ReverseRequest", props(&[("description", s())]));
    doc.op("post", "/v1/financial-transactions/{id}/reverse", "FinancialTransactions", "Estorna o lançamento (financial_transactions.reverse)", json!({"requestBody": {"required": false, "content": {"application/json": {"schema": reference("ReverseRequest")}}}, "responses": {"200": answer("O estorno", Some(transaction)), "404": problem("Não encontrado"), "409": problem("Não estornável ou já estornado")}}), false);
}

/// The actions of the purchase orders and receipts (04 §7)
fn purchases(doc: &mut Doc) {
    let transition = |name: &str| json!({"responses": {"200": answer("O documento", Some(reference(name))), "404": problem("Não encontrado"), "409": problem("Status inválido")}});
    doc.op(
        "post",
        "/v1/purchase-orders/{id}/send",
        "PurchaseOrders",
        "Envia o rascunho (purchase_orders.approve)",
        transition("PurchaseOrder"),
        false,
    );
    let mut cancel = transition("PurchaseOrder");
    cancel["requestBody"] = body("CancelRequest");
    doc.op(
        "post",
        "/v1/purchase-orders/{id}/cancel",
        "PurchaseOrders",
        "Cancela sem recebimentos (purchase_orders.approve)",
        cancel,
        false,
    );
    doc.op("post", "/v1/purchase-orders/{id}/receive", "PurchaseOrders", "Rascunho de recebimento do que falta (purchase_receipts.create)", json!({"responses": {"201": answer("O recebimento", Some(reference("PurchaseReceipt"))), "404": problem("Não encontrado"), "409": problem("Status inválido")}}), false);
    doc.op(
        "post",
        "/v1/purchase-receipts/{id}/confirm",
        "PurchaseReceipts",
        "Confirma: estoque, custos, pedido e conta a pagar (purchase_receipts.confirm)",
        transition("PurchaseReceipt"),
        false,
    );
    doc.op(
        "post",
        "/v1/purchase-receipts/{id}/cancel",
        "PurchaseReceipts",
        "Cancela, estornando o confirmado (purchase_receipts.confirm)",
        transition("PurchaseReceipt"),
        false,
    );
}

/// The actions of the sales and the cash sessions (04 §8)
fn sales(doc: &mut Doc) {
    if let Some(order) = doc.schemas.get_mut("SalesOrder") {
        order["properties"]["complete"] = json!({"type": "boolean", "writeOnly": true, "description": "No POST: conclui a venda com os pagamentos"});
    }
    let order = reference("SalesOrder");
    let transition = |summary: &str| json!({"responses": {"200": answer(summary, Some(reference("SalesOrder"))), "404": problem("Não encontrado"), "409": problem("Status inválido, estoque insuficiente ou caixa fechado"), "422": problem("Dados inválidos")}});
    doc.op("post", "/v1/sales-orders/calculate", "SalesOrders", "Os totais do carrinho, sem salvar (sales.create)", json!({"requestBody": body("SalesOrder"), "responses": {"200": answer("A venda calculada", Some(order.clone())), "422": problem("Dados inválidos")}}), false);
    doc.op(
        "post",
        "/v1/sales-orders/{id}/quote",
        "SalesOrders",
        "Rascunho vira orçamento (sales.update)",
        transition("A venda"),
        false,
    );
    doc.op(
        "post",
        "/v1/sales-orders/{id}/confirm",
        "SalesOrders",
        "Confirma, reservando o estoque (sales.update)",
        transition("A venda"),
        false,
    );
    doc.schema(
        "SalesPayments",
        props(&[(
            "payments",
            json!({"type": "array", "items": reference("SalesOrderPayment")}),
        )]),
    );
    let mut complete = transition("A venda");
    complete["requestBody"] = json!({"required": false, "content": {"application/json": {"schema": reference("SalesPayments")}}});
    doc.op(
        "post",
        "/v1/sales-orders/{id}/complete",
        "SalesOrders",
        "Conclui: estoque e dinheiro; os pagamentos dados substituem os da venda (sales.complete)",
        complete,
        false,
    );
    let mut cancel = transition("A venda");
    cancel["requestBody"] = body("CancelRequest");
    doc.op(
        "post",
        "/v1/sales-orders/{id}/cancel",
        "SalesOrders",
        "Cancela, desfazendo a reserva ou a conclusão (sales.cancel)",
        cancel,
        false,
    );
    doc.op("post", "/v1/sales-orders/{id}/duplicate", "SalesOrders", "Novo rascunho com os itens a preço atual (sales.create)", json!({"responses": {"201": answer("A cópia", Some(order.clone())), "404": problem("Não encontrado")}}), false);
    let party = || {
        props(&[
            ("name", s()),
            ("document", s()),
            ("email", s()),
            ("phone", s()),
            ("address", s()),
        ])
    };
    doc.schema(
        "SalesPrint",
        props(&[
            ("company", party()),
            ("store", party()),
            ("customer", party()),
            ("order", order.clone()),
            ("payments", json!({"type": "array", "items": props(&[("method", s()), ("amount", decimal()), ("installments", json!({"type": "integer"})), ("receivedAmount", decimal())])})),
            ("totalInWords", s()),
        ]),
    );
    doc.op("get", "/v1/sales-orders/{id}/print", "SalesOrders", "Os dados da venda impressa (sales.read)", json!({"responses": {"200": answer("O documento", Some(reference("SalesPrint"))), "404": problem("Não encontrado")}}), false);
    let money = || json!({"type": ["string", "null"]});
    doc.schema(
        "CashSession",
        props(&[
            ("id", uuid()),
            ("storeId", uuid()),
            ("financialAccountId", uuid()),
            ("operatorId", uuid()),
            (
                "status",
                json!({"type": "string", "enum": ["open", "closed"]}),
            ),
            ("openedAt", at()),
            ("openingAmount", decimal()),
            ("closedAt", at()),
            ("closingAmountDeclared", money()),
            ("closingAmountExpected", money()),
            ("difference", money()),
            (
                "closingSummary",
                json!({"type": ["array", "null"], "items": reference("MethodTotal")}),
            ),
            ("notes", s()),
            ("createdAt", at()),
            ("createdBy", uuid()),
            ("updatedAt", at()),
            ("updatedBy", uuid()),
        ]),
    );
    doc.schema(
        "MethodTotal",
        props(&[
            ("paymentMethodId", uuid()),
            ("name", s()),
            ("kind", s()),
            ("amount", decimal()),
        ]),
    );
    let session = reference("CashSession");
    let list = with_params(
        Doc::paged(session.clone(), false),
        &[
            ("storeId", uuid(), "Da loja"),
            (
                "status",
                json!({"type": "string", "enum": ["open", "closed"]}),
                "Aberto ou fechado",
            ),
            (
                "operatorId",
                uuid(),
                "Do operador (com cash_sessions.read_all)",
            ),
        ],
    );
    doc.op(
        "get",
        "/v1/cash-sessions",
        "CashSessions",
        "Caixas, do mais novo; sem read_all, só os seus",
        list,
        false,
    );
    let current = with_params(
        json!({"responses": {"200": answer("O caixa aberto", Some(session.clone())), "404": problem("Nenhum aberto"), "422": problem("Sem loja")}}),
        &[("storeId", uuid(), "A loja")],
    );
    doc.op(
        "get",
        "/v1/cash-sessions/current",
        "CashSessions",
        "O seu caixa aberto na loja",
        current,
        false,
    );
    doc.schema("OpenCash", props(&[("storeId", uuid()), ("financialAccountId", uuid()), ("openingAmount", decimal()), ("fromAccountId", json!({"type": "string", "format": "uuid", "description": "O troco inicial sai desta conta"}))]));
    doc.op("post", "/v1/cash-sessions/open", "CashSessions", "Abre o caixa (cash_sessions.open)", json!({"requestBody": body("OpenCash"), "responses": {"201": answer("O caixa", Some(session.clone())), "409": problem("Já há um aberto"), "422": problem("Dados inválidos")}}), false);
    doc.op("get", "/v1/cash-sessions/{id}", "CashSessions", "Um caixa", json!({"responses": {"200": answer("O caixa", Some(session.clone())), "404": problem("Não encontrado")}}), false);
    doc.schema(
        "CashMove",
        props(&[("amount", decimal()), ("description", s())]),
    );
    for (action, summary) in [("withdrawal", "Sangria"), ("supply", "Suprimento")] {
        doc.op("post", &format!("/v1/cash-sessions/{{id}}/{action}"), "CashSessions", &format!("{summary} (cash_sessions.open)"), json!({"requestBody": body("CashMove"), "responses": {"200": answer("O lançamento", Some(reference("FinancialTransaction"))), "404": problem("Não encontrado"), "409": problem("Caixa fechado"), "422": problem("Dados inválidos")}}), false);
    }
    doc.schema(
        "CashSummary",
        props(&[
            ("id", uuid()),
            ("status", s()),
            ("openingAmount", decimal()),
            ("cashSales", decimal()),
            ("supplies", decimal()),
            ("withdrawals", decimal()),
            ("expected", decimal()),
            (
                "methods",
                json!({"type": "array", "items": reference("MethodTotal")}),
            ),
        ]),
    );
    doc.op("get", "/v1/cash-sessions/{id}/summary", "CashSessions", "Totais por forma de pagamento e o esperado (cash_sessions.open)", json!({"responses": {"200": answer("O resumo", Some(reference("CashSummary"))), "404": problem("Não encontrado")}}), false);
    doc.schema(
        "CloseCash",
        props(&[("closingAmountDeclared", decimal()), ("notes", s())]),
    );
    doc.op("post", "/v1/cash-sessions/{id}/close", "CashSessions", "Fecha com o valor contado, lançando a diferença (cash_sessions.close)", json!({"requestBody": body("CloseCash"), "responses": {"200": answer("O caixa", Some(session)), "404": problem("Não encontrado"), "409": problem("Já fechado"), "422": problem("Dados inválidos")}}), false);
}

/// The service orders beyond their CRUD (04 §9, §11.4) and the partner summary
fn service_orders(doc: &mut Doc) {
    if let Some(order) = doc.schemas.get_mut("ServiceOrder") {
        let properties = &mut order["properties"];
        for name in ["customerSignatureUrl", "technicianSignatureUrl"] {
            properties[name] = json!({"type": ["string", "null"], "readOnly": true});
        }
        properties["overdue"] = json!({"type": "boolean", "readOnly": true, "description": "Prometida para antes de agora e não concluída"});
        properties["history"] = json!({"type": "array", "readOnly": true, "items": reference("ServiceOrderStatusHistory")});
    }
    doc.schema(
        "ServiceOrderStatusHistory",
        props(&[
            ("id", uuid()),
            ("createdAt", at()),
            ("createdBy", uuid()),
            ("serviceOrderId", uuid()),
            ("fromStatus", s()),
            ("toStatus", s()),
            ("notes", s()),
            ("changedAt", at()),
        ]),
    );
    let order = reference("ServiceOrder");
    let transition = |request: Option<&str>| {
        let mut op = json!({"responses": {"200": answer("A OS", Some(reference("ServiceOrder"))), "404": problem("Não encontrado"), "409": problem("Status ou transição inválida"), "422": problem("Dados inválidos")}});
        if let Some(request) = request {
            op["requestBody"] = body(request);
        }
        op
    };
    let status = json!({"type": "string", "enum": ["diagnosing", "awaiting_approval", "in_progress", "awaiting_parts", "cancelled"]});
    doc.schema(
        "ServiceOrderStatus",
        props(&[("status", status), ("notes", s())]),
    );
    doc.schema("ServiceOrderAssign", props(&[("technicianId", uuid())]));
    let channel = json!({"type": ["string", "null"], "enum": ["presencial", "whatsapp", "telefone", "email", null]});
    doc.schema(
        "ServiceOrderApproval",
        props(&[
            ("approved", json!({"type": "boolean"})),
            ("approvedByName", s()),
            ("channel", channel),
        ]),
    );
    doc.schema(
        "ServiceOrderComplete",
        props(&[
            ("diagnosis", s()),
            ("solution", s()),
            ("warrantyDays", json!({"type": ["integer", "null"]})),
        ]),
    );
    let payments = json!({"type": "array", "items": reference("SalesOrderPayment")});
    doc.schema("ServiceOrderDeliver", props(&[("payments", payments), ("paymentTermId", uuid()), ("signature", json!({"type": ["string", "null"], "description": "PNG da assinatura do cliente em base64 (data URL)"}))]));
    let items = json!({"type": "array", "items": reference("ServiceOrderItem")});
    doc.schema("ServiceOrderItems", props(&[("items", items)]));
    let equipments = json!({"type": "array", "items": reference("ServiceOrderEquipment")});
    doc.schema(
        "ServiceOrderEquipments",
        props(&[("equipments", equipments)]),
    );
    let card = props(&[
        ("id", uuid()),
        ("code", s()),
        ("priority", s()),
        ("customerId", uuid()),
        ("customerName", s()),
        ("technicianId", uuid()),
        ("promisedAt", at()),
        ("overdue", json!({"type": "boolean"})),
        ("total", decimal()),
    ]);
    doc.schema(
        "ServiceOrderColumn",
        props(&[
            ("status", s()),
            ("count", json!({"type": "integer"})),
            ("orders", json!({"type": "array", "items": card})),
        ]),
    );
    doc.op("get", "/v1/service-orders/board", "ServiceOrders", "As OS em aberto por status, com as contagens (service_orders.read)", json!({"responses": {"200": answer("As colunas", Some(json!({"type": "array", "items": reference("ServiceOrderColumn")})))}}), false);
    doc.op(
        "put",
        "/v1/service-orders/{id}/items",
        "ServiceOrders",
        "Troca os itens; a reserva acompanha (service_orders.update)",
        transition(Some("ServiceOrderItems")),
        false,
    );
    doc.op(
        "put",
        "/v1/service-orders/{id}/equipments",
        "ServiceOrders",
        "Troca os equipamentos (service_orders.update)",
        transition(Some("ServiceOrderEquipments")),
        false,
    );
    doc.op(
        "post",
        "/v1/service-orders/{id}/assign",
        "ServiceOrders",
        "Atribui o técnico (service_orders.assign)",
        transition(Some("ServiceOrderAssign")),
        false,
    );
    doc.op(
        "post",
        "/v1/service-orders/{id}/status",
        "ServiceOrders",
        "Move o status; em in_progress as peças são reservadas (service_orders.update)",
        transition(Some("ServiceOrderStatus")),
        false,
    );
    doc.op(
        "post",
        "/v1/service-orders/{id}/approval",
        "ServiceOrders",
        "A resposta do cliente ao orçamento (service_orders.update)",
        transition(Some("ServiceOrderApproval")),
        false,
    );
    doc.op(
        "post",
        "/v1/service-orders/{id}/complete",
        "ServiceOrders",
        "Conclui: as peças saem do estoque (service_orders.complete)",
        transition(Some("ServiceOrderComplete")),
        false,
    );
    doc.op(
        "post",
        "/v1/service-orders/{id}/deliver",
        "ServiceOrders",
        "Entrega com os pagamentos ou a condição de pagamento (service_orders.complete)",
        transition(Some("ServiceOrderDeliver")),
        false,
    );
    doc.op(
        "post",
        "/v1/service-orders/{id}/cancel",
        "ServiceOrders",
        "Cancela, devolvendo as peças (service_orders.cancel)",
        transition(Some("CancelRequest")),
        false,
    );
    let kind = json!({"type": "string", "enum": ["customer", "technician"]});
    let mut signature = transition(None);
    signature["requestBody"] = file_body(&[("kind", kind)]);
    doc.op(
        "put",
        "/v1/service-orders/{id}/signature",
        "ServiceOrders",
        "A assinatura do cliente ou do técnico (service_orders.update)",
        signature,
        false,
    );
    let party = || {
        props(&[
            ("name", s()),
            ("document", s()),
            ("email", s()),
            ("phone", s()),
            ("address", s()),
        ])
    };
    doc.schema(
        "ServiceOrderPrint",
        props(&[
            ("company", party()),
            ("store", party()),
            ("customer", party()),
            ("order", order),
            ("totalInWords", s()),
        ]),
    );
    doc.op("get", "/v1/service-orders/{id}/print", "ServiceOrders", "Os dados da OS impressa (service_orders.read)", json!({"responses": {"200": answer("O documento", Some(reference("ServiceOrderPrint"))), "404": problem("Não encontrado")}}), false);
    let count = || json!({"type": "integer"});
    doc.schema(
        "PartnerSummary",
        props(&[
            ("partnerId", uuid()),
            ("totalSold", decimal()),
            ("salesCount", count()),
            ("lastSaleAt", at()),
            ("totalPurchased", decimal()),
            ("receiptsCount", count()),
            ("openReceivable", decimal()),
            ("overdueReceivable", decimal()),
            ("openPayable", decimal()),
            ("openServiceOrders", count()),
        ]),
    );
    doc.op("get", "/v1/partners/{id}/summary", "Partners", "Vendas, compras, contas em aberto e OS do parceiro (partners.read)", json!({"responses": {"200": answer("O resumo", Some(reference("PartnerSummary"))), "404": problem("Não encontrado")}}), false);
}

/// The reports (04 §12.2, 02 §17): the catalog and each one in JSON, CSV or PDF
fn reports(doc: &mut Doc) {
    let column = props(&[
        ("key", s()),
        ("label", s()),
        (
            "type",
            json!({"type": "string", "enum": ["text", "money", "quantity", "percent", "integer", "date", "datetime"]}),
        ),
        ("sum", json!({"type": "boolean"})),
    ]);
    doc.schema("ReportColumn", column);
    let param = props(&[
        ("name", s()),
        ("label", s()),
        (
            "type",
            json!({"type": "string", "enum": ["date", "month", "uuid", "enum", "boolean", "decimal"]}),
        ),
        ("required", json!({"type": "boolean"})),
        ("defaultValue", s()),
        (
            "values",
            json!({"type": ["array", "null"], "items": {"type": "string"}}),
        ),
    ]);
    doc.schema("ReportParam", param);
    let strings = || json!({"type": "array", "items": {"type": "string"}});
    doc.schema(
        "ReportEntry",
        props(&[
            ("id", s()),
            ("title", s()),
            ("description", s()),
            ("permission", s()),
            (
                "orientation",
                json!({"type": "string", "enum": ["portrait", "landscape"]}),
            ),
            (
                "params",
                json!({"type": "array", "items": reference("ReportParam")}),
            ),
            (
                "columns",
                json!({"type": "array", "items": reference("ReportColumn")}),
            ),
            ("formats", strings()),
        ]),
    );
    let values = json!({"type": "object", "description": "Os valores por chave das colunas (e group, quando agrupado)", "additionalProperties": true});
    doc.schema(
        "ReportResult",
        props(&[
            ("report", s()),
            ("title", s()),
            ("filters", strings()),
            (
                "columns",
                json!({"type": "array", "items": reference("ReportColumn")}),
            ),
            ("rows", json!({"type": "array", "items": values.clone()})),
            ("totals", values),
            ("notes", strings()),
            ("generatedAt", at()),
        ]),
    );
    let catalog = json!({"type": "array", "items": reference("ReportEntry")});
    doc.op(
        "get",
        "/v1/reports",
        "Reports",
        "Os relatórios que o usuário pode emitir",
        json!({"responses": {"200": answer("O catálogo", Some(catalog))}}),
        false,
    );
    let format = json!({"type": "string", "enum": ["json", "csv", "pdf"]});
    let file = |kind: &str| json!({kind: {"schema": {"type": "string", "format": "binary"}}});
    let mut ok = answer(
        "O relatório; os demais parâmetros de consulta são os filtros do catálogo",
        Some(reference("ReportResult")),
    );
    ok["content"]["text/csv"] = file("text/csv")["text/csv"].clone();
    ok["content"]["application/pdf"] = file("application/pdf")["application/pdf"].clone();
    let emit = with_params(
        json!({"responses": {"200": ok, "403": problem("Sem permissão"), "404": problem("Relatório não encontrado"), "422": problem("Parâmetros inválidos ou relatório muito grande"), "503": problem("Muitos PDFs sendo gerados")}}),
        &[(
            "format",
            format,
            "json (padrão), csv ou pdf; sem ele, vale o Accept",
        )],
    );
    doc.op(
        "get",
        "/v1/reports/{id}",
        "Reports",
        "Emite o relatório em JSON, CSV ou PDF",
        emit,
        false,
    );
}

/// The dashboard (04 §12.1): the figures of the period and the sales over time
fn dashboard(doc: &mut Doc) {
    let figures = props(&[
        ("count", json!({"type": "integer"})),
        ("total", decimal()),
        ("averageTicket", decimal()),
    ]);
    doc.schema("DashboardFigures", figures);
    let due = json!({"type": ["object", "null"], "properties": {"today": decimal(), "overdue": decimal()}});
    let nullable = |items: Value| json!({"type": ["array", "null"], "items": items});
    doc.schema(
        "DashboardSummary",
        props(&[
            ("dateFrom", date()),
            ("dateTo", date()),
            ("sales", props(&[("current", reference("DashboardFigures")), ("previous", reference("DashboardFigures")), ("totalChangePercent", json!({"type": ["string", "null"]}))])),
            ("serviceOrders", nullable(props(&[("status", s()), ("count", json!({"type": "integer"}))]))),
            ("receivable", due.clone()),
            ("payable", due),
            ("accounts", nullable(props(&[("id", uuid()), ("name", s()), ("kind", s()), ("balance", decimal())]))),
            ("lowStock", json!({"type": "integer"})),
            ("topProducts", json!({"type": "array", "items": props(&[("productId", uuid()), ("sku", s()), ("name", s()), ("quantity", decimal()), ("total", decimal())])})),
        ]),
    );
    let period = json!({"type": "string", "enum": ["today", "7d", "30d", "month", "custom"]});
    let params = [
        ("storeId", uuid(), "Da loja"),
        (
            "period",
            period,
            "today (padrão do resumo), 7d, 30d (padrão do gráfico), month ou custom",
        ),
        ("dateFrom", date(), "Com custom"),
        ("dateTo", date(), "Com custom (até 366 dias)"),
    ];
    let summary = with_params(
        json!({"responses": {"200": answer("O resumo", Some(reference("DashboardSummary"))), "422": problem("Período inválido")}}),
        &params,
    );
    doc.op("get", "/v1/dashboard/summary", "Dashboard", "Vendas contra o período anterior, OS, contas, saldos, estoque baixo e mais vendidos (dashboard.read)", summary, false);
    let point = props(&[
        ("date", date()),
        ("count", json!({"type": "integer"})),
        ("total", decimal()),
    ]);
    let mut chart = with_params(
        json!({"responses": {"200": answer("Os pontos, também os sem vendas", Some(json!({"type": "array", "items": point}))), "422": problem("Período ou agrupamento inválido")}}),
        &params,
    );
    chart = with_params(
        chart,
        &[(
            "groupBy",
            json!({"type": "string", "enum": ["day", "week", "month"]}),
            "day (padrão), week ou month",
        )],
    );
    doc.op(
        "get",
        "/v1/dashboard/sales-chart",
        "Dashboard",
        "As vendas no tempo (dashboard.read)",
        chart,
        false,
    );
}

/// The resources and their paths, as nested by the routers
pub fn resources() -> Vec<(&'static str, &'static Spec)> {
    use crate::registers::{BRAND, COLOR, STORE, UNIT, WAREHOUSE};
    vec![
        ("/v1/roles", &crate::users::roles::ROLE),
        ("/v1/stock/transfers", &crate::stock::documents::TRANSFER),
        ("/v1/inventory-counts", &crate::stock::documents::INVENTORY),
        ("/v1/stores", &STORE),
        ("/v1/units", &UNIT),
        ("/v1/brands", &BRAND),
        ("/v1/colors", &COLOR),
        ("/v1/warehouses", &WAREHOUSE),
        (
            "/v1/product-categories",
            &crate::registers::catalog::CATEGORY,
        ),
        (
            "/v1/payment-methods",
            &crate::registers::catalog::PAYMENT_METHOD,
        ),
        (
            "/v1/payment-terms",
            &crate::registers::catalog::PAYMENT_TERM,
        ),
        ("/v1/partners", &crate::registers::partners::PARTNER),
        ("/v1/products", &crate::registers::products::PRODUCT),
        ("/v1/cost-centers", &crate::finance::COST_CENTER),
        ("/v1/financial-accounts", &crate::finance::ACCOUNT),
        ("/v1/financial-categories", &crate::finance::CATEGORY),
        ("/v1/financial-titles", &crate::finance::TITLE),
        ("/v1/financial-transfers", &crate::finance::TRANSFER),
        ("/v1/purchase-orders", &crate::purchases::ORDER),
        ("/v1/purchase-receipts", &crate::purchases::RECEIPT),
        ("/v1/sales-orders", &crate::sales::ORDER),
        ("/v1/service-orders", &crate::service_orders::ORDER),
    ]
}

static DOCUMENT: LazyLock<String> = LazyLock::new(|| {
    let mut doc = Doc {
        paths: Map::new(),
        schemas: Map::new(),
    };
    auth(&mut doc);
    users(&mut doc);
    for (path, spec) in resources() {
        doc.resource(path, spec);
    }
    catalog(&mut doc);
    stock(&mut doc);
    finance(&mut doc);
    purchases(&mut doc);
    sales(&mut doc);
    service_orders(&mut doc);
    reports(&mut doc);
    dashboard(&mut doc);
    utils(&mut doc);
    json!({
        "openapi": "3.1.1",
        "info": {"title": "Decisão API", "version": "v1"},
        "servers": [{"url": "/"}],
        "paths": doc.paths,
        "components": {
            "schemas": doc.schemas,
            "securitySchemes": {"Bearer": {"type": "http", "scheme": "bearer", "bearerFormat": "JWT"}},
        },
    })
    .to_string()
});

pub fn document() -> &'static str {
    &DOCUMENT
}

async fn openapi() -> Response {
    ([(header::CONTENT_TYPE, "application/json")], document()).into_response()
}

const SCALAR: &str = r#"<!doctype html>
<html>
<head>
<title>Decisão API</title>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
</head>
<body>
<script id="api-reference" data-url="/openapi/v1.json"></script>
<script src="https://cdn.jsdelivr.net/npm/@scalar/api-reference@1.25.130"></script>
</body>
</html>
"#;

async fn scalar() -> Response {
    ([(header::CONTENT_TYPE, "text/html; charset=utf-8")], SCALAR).into_response()
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .route("/openapi/v1.json", get(openapi))
        .route("/docs", get(scalar))
        .route("/docs/", get(scalar))
}
