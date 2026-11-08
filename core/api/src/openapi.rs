//! The OpenAPI document of the API (02 §15), generated from the code by utoipa: the handlers
//! annotated with `#[utoipa::path]` and registered with `routes!`, the types of the bodies and
//! answers (`ToSchema`), and the operations of each generic CRUD built here from the types of
//! its `Resource`. A route registered with a plain `.route()` is served without a document;
//! tests/contract.rs keeps the document and the routes the same.

use std::collections::BTreeMap;

use serde_json::Value;
use utoipa::{IntoParams, IntoResponses, ToSchema};
use utoipa::openapi::path::{HttpMethod, Operation, OperationBuilder, ParameterBuilder, ParameterIn};
use utoipa::openapi::request_body::RequestBodyBuilder;
use utoipa::openapi::security::{Http, HttpAuthScheme, SecurityRequirement, SecurityScheme};
use utoipa::openapi::{
    ArrayBuilder, ComponentsBuilder, ContentBuilder, InfoBuilder, ObjectBuilder, OpenApi, OpenApiBuilder, Ref, RefOr,
    Required, Response, ResponseBuilder, Schema, ServerBuilder, Type, header::HeaderBuilder,
};

/// A problem+json answer (§8.2): `errors` has the messages of each field of a 422
#[derive(ToSchema)]
#[allow(dead_code)]
#[serde(rename_all = "camelCase")]
pub struct Problem {
    r#type: String,
    title: String,
    status: u16,
    code: String,
    detail: String,
    errors: Option<BTreeMap<String, Vec<String>>>,
    request_id: String,
}

/// The answers of an operation with a token besides its own: no token and no permission
#[derive(IntoResponses)]
#[allow(dead_code)]
pub enum Guarded {
    #[response(status = 401, description = "Autenticação necessária", content_type = "application/problem+json")]
    Unauthorized(Problem),
    #[response(status = 403, description = "Sem a permissão", content_type = "application/problem+json")]
    Forbidden(Problem),
}

/// The paging of a list (02 §8.3)
#[derive(IntoParams)]
#[into_params(parameter_in = Query)]
#[allow(dead_code)]
pub struct PageParams {
    /// Página, a partir de 0
    page: Option<u64>,
    /// Itens por página (padrão 20)
    size: Option<u64>,
    /// Campo da ordenação, com ,asc ou ,desc; pode repetir
    sort: Option<String>,
}

/// An image or a file sent as multipart/form-data
#[derive(ToSchema)]
#[allow(dead_code)]
pub struct FileUpload {
    #[schema(value_type = String, format = Binary)]
    file: Vec<u8>,
}

/// An image of the gallery, with its alternative text
#[derive(ToSchema)]
#[allow(dead_code)]
#[serde(rename_all = "camelCase")]
pub struct GalleryUpload {
    #[schema(value_type = String, format = Binary)]
    file: Vec<u8>,
    alt_text: Option<String>,
}

/// A signature of the customer or of the technician
#[derive(ToSchema)]
#[allow(dead_code)]
pub struct SignatureUpload {
    #[schema(value_type = String, format = Binary)]
    file: Vec<u8>,
    #[schema(value_type = String, pattern = "^(customer|technician)$")]
    kind: String,
}

/// A report of the catalog (service::reports writes it as JSON)
#[derive(ToSchema)]
#[allow(dead_code)]
pub struct ReportEntry {
    id: String,
    title: String,
    description: String,
    permission: String,
    /// portrait or landscape
    orientation: String,
    params: Vec<ReportParam>,
    columns: Vec<ReportColumn>,
    formats: Vec<String>,
}

/// A filter of a report
#[derive(ToSchema)]
#[allow(dead_code)]
#[serde(rename_all = "camelCase")]
pub struct ReportParam {
    name: String,
    label: String,
    /// date, month, uuid, enum, boolean or decimal
    r#type: String,
    required: bool,
    default_value: Option<String>,
    values: Option<Vec<String>>,
}

/// A column of a report
#[derive(ToSchema)]
#[allow(dead_code)]
pub struct ReportColumn {
    key: String,
    label: String,
    /// text, money, quantity, percent, integer, date or datetime
    r#type: String,
    sum: bool,
}

/// A report emitted as JSON
#[derive(ToSchema)]
#[allow(dead_code)]
#[serde(rename_all = "camelCase")]
pub struct ReportResult {
    report: String,
    title: String,
    filters: Vec<String>,
    columns: Vec<ReportColumn>,
    /// The values by the keys of the columns (and group, when grouped)
    rows: Vec<serde_json::Map<String, Value>>,
    /// The values by the keys of the columns (and group, when grouped)
    totals: serde_json::Map<String, Value>,
    notes: Vec<String>,
    #[schema(format = DateTime)]
    generated_at: String,
}

/// A product category of the tree, with its children (service::categories::TreeNode)
#[derive(ToSchema)]
#[allow(dead_code)]
pub struct CategoryNode {
    data: service::categories::CategoryView,
    #[schema(no_recursion)]
    children: Vec<CategoryNode>,
}

/// A category of the chart of accounts, with its children (service::categories::TreeNode)
#[derive(ToSchema)]
#[allow(dead_code)]
pub struct FinancialCategoryNode {
    data: service::finance::FinancialCategoryView,
    #[schema(no_recursion)]
    children: Vec<FinancialCategoryNode>,
}

/// A revision of a member of the company
#[derive(ToSchema)]
#[schema(as = RevisionOfMembership)]
#[allow(dead_code)]
#[serde(rename_all = "camelCase")]
pub struct MembershipRevision {
    revision: i64,
    #[schema(format = DateTime)]
    timestamp: String,
    user_id: Option<uuid::Uuid>,
    /// create, update or delete
    r#type: String,
    data: service::memberships::MemberView,
}

/// The document before the routes: the title, the server (the same origin as the page),
/// the Bearer scheme (JWT) and the problem
pub fn base() -> OpenApi {
    let mut bearer = Http::new(HttpAuthScheme::Bearer);
    bearer.bearer_format = Some("JWT".into());
    OpenApiBuilder::new()
        .info(InfoBuilder::new().title("decisao.net API").version("v1").build())
        .servers(Some([ServerBuilder::new().url("/").build()]))
        .components(Some(
            ComponentsBuilder::new().security_scheme("Bearer", SecurityScheme::Http(bearer)).schema_from::<Problem>().build(),
        ))
        .build()
}

/// The JSON of the document as served: the record `XView` of a CRUD is named `X`, as its
/// revisions are (`Product`, `RevisionOfProduct`)
pub fn to_json(api: &OpenApi) -> Vec<u8> {
    let mut doc = serde_json::to_value(api).expect("openapi");
    // utoipa writes 3.1.0; the contract is 3.1.1 (the same schema dialect)
    doc["openapi"] = Value::from("3.1.1");
    let names: Vec<String> = doc["components"]["schemas"].as_object().map(|s| s.keys().cloned().collect()).unwrap_or_default();
    let renames: BTreeMap<String, String> = names
        .iter()
        .filter_map(|n| n.strip_suffix("View")
            .filter(|short| !names.iter().any(|m| m == short) && names.iter().any(|m| *m == format!("RevisionOf{short}")))
            .map(|short| (n.clone(), short.to_string())))
        .collect();
    if let Some(schemas) = doc["components"]["schemas"].as_object_mut() {
        for (from, to) in &renames {
            if let Some(s) = schemas.remove(from) {
                schemas.insert(to.clone(), s);
            }
        }
    }
    rename_refs(&mut doc, &renames);
    serde_json::to_vec(&doc).expect("openapi")
}

fn rename_refs(v: &mut Value, renames: &BTreeMap<String, String>) {
    match v {
        Value::Object(o) => {
            for (k, child) in o.iter_mut() {
                if k == "$ref"
                    && let Value::String(r) = child
                    && let Some(name) = r.strip_prefix("#/components/schemas/")
                    && let Some(to) = renames.get(name)
                {
                    *r = format!("#/components/schemas/{to}");
                } else {
                    rename_refs(child, renames);
                }
            }
        }
        Value::Array(a) => a.iter_mut().for_each(|c| rename_refs(c, renames)),
        _ => {}
    }
}

/// Adds the schema of `T` and those it refers to
pub fn register<T: ToSchema>(api: &mut OpenApi) {
    let mut schemas = vec![(T::name().into_owned(), T::schema())];
    T::schemas(&mut schemas);
    let components = api.components.get_or_insert_with(Default::default);
    for (name, schema) in schemas {
        components.schemas.entry(name).or_insert(schema);
    }
}

pub fn schema_ref(name: &str) -> RefOr<Schema> {
    RefOr::Ref(Ref::from_schema_name(name))
}

fn json(description: &str, schema: RefOr<Schema>) -> Response {
    ResponseBuilder::new().description(description).content("application/json", ContentBuilder::new().schema(Some(schema)).build()).build()
}

fn problem(description: &str) -> Response {
    ResponseBuilder::new()
        .description(description)
        .content("application/problem+json", ContentBuilder::new().schema(Some(schema_ref("Problem"))).build())
        .build()
}

fn empty(description: &str) -> Response {
    ResponseBuilder::new().description(description).build()
}

fn array_of(name: &str) -> RefOr<Schema> {
    ArrayBuilder::new().items(schema_ref(name)).into()
}

/// An operation with a token: 401 and 403 besides its own answers
fn operation(tag: &str, summary: &str) -> OperationBuilder {
    OperationBuilder::new()
        .tag(tag)
        .summary(Some(summary))
        .security(SecurityRequirement::new("Bearer", Vec::<String>::new()))
        .response("401", problem("Autenticação necessária"))
        .response("403", problem("Sem a permissão"))
}

fn with_id(o: OperationBuilder) -> OperationBuilder {
    o.parameter(ParameterBuilder::new().name("id").parameter_in(ParameterIn::Path).required(Required::True)
        .schema(Some(ObjectBuilder::new().schema_type(Type::String).format(Some(utoipa::openapi::SchemaFormat::KnownFormat(
            utoipa::openapi::KnownFormat::Uuid))))))
}

fn query(name: &str, description: &str, schema: RefOr<Schema>) -> utoipa::openapi::path::Parameter {
    ParameterBuilder::new().name(name).parameter_in(ParameterIn::Query).description(Some(description)).schema(Some(schema)).build()
}

fn integer() -> RefOr<Schema> {
    ObjectBuilder::new().schema_type(Type::Integer).minimum(Some(0)).into()
}

fn string() -> RefOr<Schema> {
    ObjectBuilder::new().schema_type(Type::String).into()
}

/// The paging of a list: page, size and sort (02 §8.3)
pub fn paged(o: OperationBuilder) -> OperationBuilder {
    o.parameter(query("page", "Página, a partir de 0", integer()))
        .parameter(query("size", "Itens por página (padrão 20)", integer()))
        .parameter(query("sort", "Campo da ordenação, com ,asc ou ,desc; pode repetir", string()))
}

/// A page of the records: the array, X-Total-Count and Link
pub fn page_of(name: &str) -> Response {
    ResponseBuilder::new()
        .description("Uma página; X-Total-Count tem o total e Link as outras páginas")
        .header("X-Total-Count", HeaderBuilder::new().schema(Some(ObjectBuilder::new().schema_type(Type::Integer))).build())
        .header("Link", HeaderBuilder::new().schema(Some(ObjectBuilder::new().schema_type(Type::String))).build())
        .content("application/json", ContentBuilder::new().schema(Some(array_of(name))).build())
        .build()
}

/// The tag of a path: `/v1/payment-methods` → `PaymentMethods`
pub fn tag_of(path: &str) -> String {
    path.trim_start_matches("/v1/").replace('/', "-").split('-').map(|w| {
        let mut c = w.chars();
        c.next().map(|f| f.to_uppercase().collect::<String>() + c.as_str()).unwrap_or_default()
    }).collect()
}

/// The nine operations of a generic CRUD at `path` (02 §8.1), with the record `view` and
/// the body `body`; `action` names the permission of each action in the summaries, as the
/// resource checks it (`Resource::action`)
pub fn crud(api: &mut OpenApi, path: &str, view: &str, body: &str, action: impl Fn(&str) -> String) {
    let tag = tag_of(path);
    let revision = format!("RevisionOf{}", view.strip_suffix("View").unwrap_or(view));
    let components = api.components.get_or_insert_with(Default::default);
    components.schemas.entry(revision.clone()).or_insert_with(|| {
        ObjectBuilder::new()
            .property("revision", ObjectBuilder::new().schema_type(Type::Integer).format(Some(
                utoipa::openapi::SchemaFormat::KnownFormat(utoipa::openapi::KnownFormat::Int64))))
            .property("timestamp", ObjectBuilder::new().schema_type(Type::String).format(Some(
                utoipa::openapi::SchemaFormat::KnownFormat(utoipa::openapi::KnownFormat::DateTime))))
            .property("userId", ObjectBuilder::new().schema_type(Type::String).format(Some(
                utoipa::openapi::SchemaFormat::KnownFormat(utoipa::openapi::KnownFormat::Uuid))))
            .property("type", ObjectBuilder::new().schema_type(Type::String).enum_values(Some(["create", "update", "delete"])))
            .property("data", schema_ref(view))
            .into()
    });
    let body_of = || Some(RequestBodyBuilder::new().required(Some(Required::True))
        .content("application/json", ContentBuilder::new().schema(Some(schema_ref(body))).build()).build());
    let invalid = || problem("Dados inválidos");
    let missing = || problem("Não encontrado");
    let conflict = || problem("Conflito");
    let list: Operation = paged(operation(&tag, &format!("Lista ({})", action("read")))
        .parameter(query("q", "Busca por texto", string()))
        .parameter(ParameterBuilder::new().name("filters").parameter_in(ParameterIn::Query)
            .description(Some("Filtros por campo: campo=valor, campo:contains=, campo:in=a&campo:in=b, campo:gte=, campo:null=true ..."))
            .style(Some(utoipa::openapi::path::ParameterStyle::Form)).explode(Some(true))
            .schema(Some(ObjectBuilder::new().schema_type(Type::Object).additional_properties(Some(ObjectBuilder::new()
                .schema_type(Type::String)))))))
        .response("200", page_of(view))
        .build();
    let create = operation(&tag, &format!("Cria ({})", action("create")))
        .request_body(body_of())
        .response("201", json("Criado; Location aponta para ele", schema_ref(view)))
        .response("409", problem("Já existe"))
        .response("422", invalid())
        .build();
    let count = operation(&tag, "Total de registros")
        .response("200", json("O total", ObjectBuilder::new().schema_type(Type::Integer).into()))
        .build();
    let trash = paged(operation(&tag, "Lixeira")).response("200", page_of(&revision)).build();
    let one = with_id(operation(&tag, "Um registro")).response("200", json("O registro", schema_ref(view)))
        .response("404", missing()).build();
    let put = with_id(operation(&tag, &format!("Altera ou cria com o id ({} / {})", action("update"), action("create"))))
        .request_body(body_of())
        .response("201", json("Criado", schema_ref(view)))
        .response("204", empty("Alterado"))
        .response("409", conflict())
        .response("422", invalid())
        .build();
    let delete = with_id(operation(&tag, &format!("Exclui ({})", action("delete"))))
        .response("204", empty("Excluído"))
        .response("404", missing())
        .response("409", problem("Em uso"))
        .build();
    let revisions = with_id(operation(&tag, &format!("Histórico ({})", action("audit"))))
        .response("200", json("As revisões, da mais antiga", array_of(&revision)))
        .response("404", missing())
        .build();
    let restore = with_id(operation(&tag, "Restaura da lixeira"))
        .response("200", json("Restaurado", schema_ref(view)))
        .response("404", problem("Não está na lixeira"))
        .response("409", problem("Já existe"))
        .build();
    let paths = &mut api.paths;
    paths.add_path_operation(path, vec![HttpMethod::Get], list);
    paths.add_path_operation(path, vec![HttpMethod::Post], create);
    paths.add_path_operation(format!("{path}/count"), vec![HttpMethod::Get], count);
    paths.add_path_operation(format!("{path}/trash"), vec![HttpMethod::Get], trash);
    paths.add_path_operation(format!("{path}/{{id}}"), vec![HttpMethod::Get], one);
    paths.add_path_operation(format!("{path}/{{id}}"), vec![HttpMethod::Put], put);
    paths.add_path_operation(format!("{path}/{{id}}"), vec![HttpMethod::Delete], delete);
    paths.add_path_operation(format!("{path}/{{id}}/revisions"), vec![HttpMethod::Get], revisions);
    paths.add_path_operation(format!("{path}/{{id}}/restore"), vec![HttpMethod::Post], restore);
}
