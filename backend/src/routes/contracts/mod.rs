use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Datelike, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, PgConnection, Postgres, QueryBuilder};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, record_audit},
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{format_brl, new_id, now_utc, sao_paulo},
    pagination::{PageQuery, PageResponse, search_pattern},
};

pub const ENTITY: &str = "ContractTemplate";
pub const KIND_SALE: &str = "sale";
pub const KIND_SERVICE_ORDER: &str = "service_order";
pub const MAX_BODY: usize = 50_000;
pub const BLANK: &str = "________________";

pub type Values = HashMap<String, String>;

#[derive(Debug, Clone, Copy)]
pub struct ContractFieldDef {
    pub key: &'static str,
    pub label: &'static str,
    pub example: &'static str,
    pub kind_only: Option<&'static str>,
}

pub const FIELDS: &[ContractFieldDef] = &[
    ContractFieldDef { key: "cliente.nome", label: "Nome do cliente", example: "Maria da Silva", kind_only: None },
    ContractFieldDef { key: "cliente.documento", label: "CPF ou CNPJ do cliente", example: "CPF 123.456.789-09", kind_only: None },
    ContractFieldDef { key: "cliente.rg_ie", label: "Inscrição estadual do cliente", example: "123.456.789.110", kind_only: None },
    ContractFieldDef { key: "cliente.endereco", label: "Endereço do cliente", example: "Rua das Flores, 100 — Centro — São Paulo/SP", kind_only: None },
    ContractFieldDef { key: "cliente.telefone", label: "Telefone do cliente", example: "(11) 98765-4321", kind_only: None },
    ContractFieldDef { key: "cliente.email", label: "E-mail do cliente", example: "maria@exemplo.com.br", kind_only: None },
    ContractFieldDef { key: "empresa.nome", label: "Razão social da empresa", example: "Assistência Exemplo Ltda", kind_only: None },
    ContractFieldDef { key: "empresa.fantasia", label: "Nome fantasia da empresa", example: "Assistência Exemplo", kind_only: None },
    ContractFieldDef { key: "empresa.documento", label: "CNPJ ou CPF da empresa", example: "CNPJ 12.345.678/0001-95", kind_only: None },
    ContractFieldDef { key: "empresa.endereco", label: "Endereço da empresa", example: "Av. Brasil, 500 — Centro — São Paulo/SP", kind_only: None },
    ContractFieldDef { key: "empresa.telefone", label: "Telefone da empresa", example: "(11) 3333-4444", kind_only: None },
    ContractFieldDef { key: "empresa.email", label: "E-mail da empresa", example: "contato@exemplo.com.br", kind_only: None },
    ContractFieldDef { key: "empresa.cidade", label: "Cidade da empresa", example: "São Paulo/SP", kind_only: None },
    ContractFieldDef { key: "loja.nome", label: "Loja", example: "Loja Centro", kind_only: None },
    ContractFieldDef { key: "data", label: "Data da impressão", example: "03/12/2026", kind_only: None },
    ContractFieldDef { key: "data_extenso", label: "Data da impressão por extenso", example: "3 de dezembro de 2026", kind_only: None },
    ContractFieldDef { key: "os.numero", label: "Número da OS", example: "OS-000123", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "os.abertura", label: "Data de abertura da OS", example: "03/12/2026 14:30", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "os.previsao", label: "Previsão de entrega da OS", example: "10/12/2026", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "os.equipamentos", label: "Equipamentos deixados", example: "Celular Samsung Galaxy A54 (série R58N123)", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "os.problema", label: "Problema relatado", example: "Não liga", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "os.garantia_dias", label: "Dias de garantia", example: "90", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "os.total", label: "Valor total da OS", example: "R$ 350,00", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "os.total_extenso", label: "Valor total da OS por extenso", example: "trezentos e cinquenta reais", kind_only: Some(KIND_SERVICE_ORDER) },
    ContractFieldDef { key: "venda.numero", label: "Número da venda", example: "PV-000123", kind_only: Some(KIND_SALE) },
    ContractFieldDef { key: "venda.data", label: "Data de emissão da venda", example: "03/12/2026", kind_only: Some(KIND_SALE) },
    ContractFieldDef { key: "venda.entrega", label: "Data de entrega da venda", example: "10/12/2026", kind_only: Some(KIND_SALE) },
    ContractFieldDef { key: "venda.itens", label: "Itens da venda", example: "1 UN Geladeira Frost Free 450 L", kind_only: Some(KIND_SALE) },
    ContractFieldDef { key: "venda.pagamento", label: "Forma de pagamento da venda", example: "Cartão de crédito em 10x: R$ 3.500,00", kind_only: Some(KIND_SALE) },
    ContractFieldDef { key: "venda.total", label: "Valor total da venda", example: "R$ 3.500,00", kind_only: Some(KIND_SALE) },
    ContractFieldDef { key: "venda.total_extenso", label: "Valor total da venda por extenso", example: "três mil e quinhentos reais", kind_only: Some(KIND_SALE) },
];

pub const SALE_DEFAULT_NAME: &str = "Contrato de compra e venda";
pub const SERVICE_ORDER_DEFAULT_NAME: &str = "Contrato de prestação de serviços";

pub const SERVICE_ORDER_DEFAULT_BODY: &str = "Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante CONTRATADA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante CONTRATANTE, firmam o presente contrato de prestação de serviços, referente à ordem de serviço **{{os.numero}}**, aberta em {{os.abertura}}, nas condições a seguir.

**1. Objeto.** A CONTRATADA recebe para diagnóstico e reparo o(s) equipamento(s) {{os.equipamentos}}, com o problema relatado pelo CONTRATANTE: {{os.problema}}. O estado de conservação, os acessórios deixados e as respostas do questionário de entrada constam desta ordem de serviço e foram conferidos pelo CONTRATANTE.

**2. Orçamento.** O serviço só é executado depois de aprovado o orçamento pelo CONTRATANTE. Não aprovado o orçamento, o equipamento é devolvido no estado em que foi recebido, podendo ser cobrada a taxa de diagnóstico informada no balcão.

**3. Prazo.** A previsão de entrega é {{os.previsao}}, podendo ser alterada pela espera de peças ou por defeitos não aparentes na entrada, com aviso ao CONTRATANTE.

**4. Dados e acessórios.** A CONTRATADA não se responsabiliza por dados, arquivos e programas armazenados no equipamento, cabendo ao CONTRATANTE a sua cópia de segurança, nem por acessórios que não constem desta ordem de serviço.

**5. Garantia.** O serviço executado e as peças trocadas têm garantia de {{os.garantia_dias}} dias a partir da entrega, que não cobre mau uso, quedas, contato com líquidos, oxidação ou a violação do equipamento por terceiros.

**6. Retirada.** Concluído o serviço ou recusado o orçamento, o CONTRATANTE será avisado e deverá retirar o equipamento em até 90 dias, apresentando esta ordem de serviço. Após esse prazo, o equipamento poderá ser considerado abandonado e ter a destinação prevista em lei.

**7. Pagamento.** O valor do serviço e das peças é pago na retirada do equipamento, salvo outra condição combinada nesta ordem de serviço.

**8. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.

E, por estarem de acordo, as partes assinam o presente contrato.

{{empresa.cidade}}, {{data_extenso}}.";

pub const SALE_DEFAULT_BODY: &str = "Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante VENDEDORA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante COMPRADOR, firmam o presente contrato de compra e venda, referente à venda **{{venda.numero}}**, de {{venda.data}}, nas condições a seguir.

**1. Objeto.** A VENDEDORA vende ao COMPRADOR os produtos e serviços relacionados nesta venda: {{venda.itens}}.

**2. Preço e pagamento.** O valor total é de {{venda.total}} ({{venda.total_extenso}}), pago da seguinte forma: {{venda.pagamento}}. O atraso no pagamento de uma parcela sujeita o COMPRADOR a multa de 2% e juros de 1% ao mês sobre o valor em atraso.

**3. Entrega.** Os produtos são entregues ao COMPRADOR na data combinada ({{venda.entrega}}), que confere o seu estado no recebimento.

**4. Garantia.** Os produtos têm a garantia legal prevista no Código de Defesa do Consumidor e, quando houver, a garantia do fabricante, que não cobrem o mau uso, a instalação inadequada ou a violação por terceiros.

**5. Trocas e devoluções.** As trocas e devoluções seguem o Código de Defesa do Consumidor e a política da VENDEDORA informada no momento da venda.

**6. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.

E, por estarem de acordo, as partes assinam o presente contrato.

{{empresa.cidade}}, {{data_extenso}}.";

pub fn default_of(kind: &str) -> (&'static str, &'static str) {
    match kind {
        KIND_SALE => (SALE_DEFAULT_NAME, SALE_DEFAULT_BODY),
        KIND_SERVICE_ORDER => (SERVICE_ORDER_DEFAULT_NAME, SERVICE_ORDER_DEFAULT_BODY),
        _ => ("", ""),
    }
}

pub fn fields_of(kind: &str) -> Vec<&'static ContractFieldDef> {
    FIELDS
        .iter()
        .filter(|f| f.kind_only.is_none() || f.kind_only == Some(kind))
        .collect()
}

/// Scans `body` for `{{ key }}` placeholders (`[a-zA-Z0-9_.]+`).
fn scan_placeholders(body: &str) -> Vec<(usize, usize, String)> {
    let bytes = body.as_bytes();
    let len = bytes.len();
    let mut out = Vec::new();
    let mut i = 0;
    while i + 3 < len {
        if bytes[i] == b'{' && bytes[i + 1] == b'{' {
            let start = i;
            let mut j = i + 2;
            while j < len && bytes[j].is_ascii_whitespace() {
                j += 1;
            }
            let key_start = j;
            while j < len
                && (bytes[j].is_ascii_alphanumeric() || bytes[j] == b'_' || bytes[j] == b'.')
            {
                j += 1;
            }
            let key_end = j;
            while j < len && bytes[j].is_ascii_whitespace() {
                j += 1;
            }
            if key_end > key_start && j + 1 < len && bytes[j] == b'}' && bytes[j + 1] == b'}' {
                let key = body[key_start..key_end].to_string();
                let end = j + 2;
                out.push((start, end, key));
                i = end;
                continue;
            }
        }
        i += 1;
    }
    out
}

pub fn unknown_fields(kind: &str, body: &str) -> Vec<String> {
    let allowed = fields_of(kind);
    let mut unknown = Vec::new();
    for (start, end, key) in scan_placeholders(body) {
        let lower = key.to_ascii_lowercase();
        let known = allowed.iter().any(|f| f.key == lower);
        if !known {
            let raw = body[start..end].to_string();
            if !unknown.contains(&raw) {
                unknown.push(raw);
            }
        }
    }
    unknown
}

pub fn render(body: &str, values: &Values) -> String {
    let matches = scan_placeholders(body);
    if matches.is_empty() {
        return body.to_string();
    }
    let mut out = String::with_capacity(body.len());
    let mut cursor = 0;
    for (start, end, key) in matches {
        out.push_str(&body[cursor..start]);
        let lower = key.to_ascii_lowercase();
        let val = values
            .get(&lower)
            .map(|s| s.trim())
            .filter(|s| !s.is_empty())
            .unwrap_or(BLANK);
        out.push_str(val);
        cursor = end;
    }
    out.push_str(&body[cursor..]);
    out
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FilledContractView {
    pub kind: String,
    pub name: String,
    pub body: String,
}

pub async fn filled_contract(
    conn: &mut PgConnection,
    tenant: &str,
    kind: &str,
    values: &Values,
) -> AppResult<FilledContractView> {
    let row: Option<(String, String)> = sqlx::query_as(
        "SELECT name, body FROM public.contract_template WHERE tenant_id = $1 AND kind = $2",
    )
    .bind(tenant)
    .bind(kind)
    .fetch_optional(&mut *conn)
    .await?;

    let (name, body) = match row {
        Some((n, b)) => (n, b),
        None => {
            let (n, b) = default_of(kind);
            (n.to_string(), b.to_string())
        }
    };
    Ok(FilledContractView {
        kind: kind.to_string(),
        name,
        body: render(&body, values),
    })
}

const MONTHS_PT: &[&str] = &[
    "janeiro",
    "fevereiro",
    "março",
    "abril",
    "maio",
    "junho",
    "julho",
    "agosto",
    "setembro",
    "outubro",
    "novembro",
    "dezembro",
];

pub fn fill_today(now: DateTime<Utc>, values: &mut Values) {
    let local = now.with_timezone(&sao_paulo());
    values.insert("data".to_string(), local.format("%d/%m/%Y").to_string());
    let month = MONTHS_PT
        .get((local.month() as usize).saturating_sub(1))
        .copied()
        .unwrap_or("");
    values.insert(
        "data_extenso".to_string(),
        format!("{} de {} de {}", local.day(), month, local.year()),
    );
}

pub fn format_day(d: Option<NaiveDate>) -> String {
    d.map(|date| date.format("%d/%m/%Y").to_string())
        .unwrap_or_default()
}

pub fn format_moment(dt: Option<DateTime<Utc>>) -> String {
    dt.map(|t| t.with_timezone(&sao_paulo()).format("%d/%m/%Y %H:%M").to_string())
        .unwrap_or_default()
}

pub fn format_money(d: Decimal) -> String {
    format_brl(d)
}

pub fn format_document(doc: &str) -> String {
    let trimmed = doc.trim();
    match trimmed.len() {
        11 => format!(
            "CPF {}.{}.{}-{}",
            &trimmed[..3],
            &trimmed[3..6],
            &trimmed[6..9],
            &trimmed[9..]
        ),
        14 => format!(
            "CNPJ {}.{}.{}/{}-{}",
            &trimmed[..2],
            &trimmed[2..5],
            &trimmed[5..8],
            &trimmed[8..12],
            &trimmed[12..]
        ),
        _ => trimmed.to_string(),
    }
}

pub fn format_phone(phone: &str) -> String {
    let trimmed = phone.trim();
    match trimmed.len() {
        10 => format!("({}) {}-{}", &trimmed[..2], &trimmed[2..6], &trimmed[6..]),
        11 => format!("({}) {}-{}", &trimmed[..2], &trimmed[2..7], &trimmed[7..]),
        _ => trimmed.to_string(),
    }
}

fn clean(s: Option<&str>) -> &str {
    s.map(str::trim).unwrap_or("")
}

pub fn format_city(city: Option<&str>, state: Option<&str>) -> String {
    let c = clean(city);
    let st = clean(state);
    if !c.is_empty() && !st.is_empty() {
        format!("{c}/{st}")
    } else {
        c.to_string()
    }
}

pub fn format_address(
    street: Option<&str>,
    number: Option<&str>,
    complement: Option<&str>,
    district: Option<&str>,
    city: Option<&str>,
    state: Option<&str>,
) -> String {
    let mut parts = Vec::new();
    let mut line = clean(street).to_string();
    if !line.is_empty() && !clean(number).is_empty() {
        line.push_str(", ");
        line.push_str(clean(number));
    }
    if !line.is_empty() && !clean(complement).is_empty() {
        line.push_str(", ");
        line.push_str(clean(complement));
    }
    if !line.is_empty() {
        parts.push(line);
    }
    if !clean(district).is_empty() {
        parts.push(clean(district).to_string());
    }
    let place = format_city(city, state);
    if !place.is_empty() {
        parts.push(place);
    }
    parts.join(" — ")
}

#[derive(FromRow)]
struct CompanyAddrRow {
    id: String,
    legal_name: String,
    trade_name: String,
    email: Option<String>,
    phone: Option<String>,
    street: Option<String>,
    number: Option<String>,
    complement: Option<String>,
    district: Option<String>,
    city: Option<String>,
    state: Option<String>,
}

pub async fn fill_company(
    conn: &mut PgConnection,
    tenant: &str,
    values: &mut Values,
) -> AppResult<()> {
    let row: Option<CompanyAddrRow> = sqlx::query_as(
        r#"
        SELECT id, legal_name, trade_name, email, phone, street, number, complement, district, city, state
        FROM public.company WHERE id = $1
        "#,
    )
    .bind(tenant)
    .fetch_optional(&mut *conn)
    .await?;

    if let Some(c) = row {
        values.insert("empresa.nome".to_string(), c.legal_name);
        values.insert("empresa.fantasia".to_string(), c.trade_name);
        values.insert("empresa.documento".to_string(), format_document(&c.id));
        values.insert(
            "empresa.endereco".to_string(),
            format_address(
                c.street.as_deref(),
                c.number.as_deref(),
                c.complement.as_deref(),
                c.district.as_deref(),
                c.city.as_deref(),
                c.state.as_deref(),
            ),
        );
        values.insert(
            "empresa.telefone".to_string(),
            format_phone(clean(c.phone.as_deref())),
        );
        values.insert(
            "empresa.email".to_string(),
            clean(c.email.as_deref()).to_string(),
        );
        values.insert(
            "empresa.cidade".to_string(),
            format_city(c.city.as_deref(), c.state.as_deref()),
        );
    }
    Ok(())
}

pub async fn fill_store(
    conn: &mut PgConnection,
    tenant: &str,
    store_id: Option<Uuid>,
    values: &mut Values,
) -> AppResult<()> {
    let Some(sid) = store_id else {
        return Ok(());
    };
    let name: Option<String> =
        sqlx::query_scalar("SELECT name FROM public.store WHERE tenant_id = $1 AND id = $2")
            .bind(tenant)
            .bind(sid)
            .fetch_optional(&mut *conn)
            .await?;
    if let Some(n) = name {
        values.insert("loja.nome".to_string(), n);
    }
    Ok(())
}

#[derive(FromRow)]
struct PartnerContactRow {
    name: String,
    document: Option<String>,
    state_registration: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    mobile: Option<String>,
}

#[derive(FromRow)]
struct PartnerAddrRow {
    street: Option<String>,
    number: Option<String>,
    complement: Option<String>,
    district: Option<String>,
    city: Option<String>,
    state: Option<String>,
}

pub async fn fill_customer(
    conn: &mut PgConnection,
    tenant: &str,
    partner_id: Option<Uuid>,
    values: &mut Values,
) -> AppResult<()> {
    let Some(pid) = partner_id else {
        return Ok(());
    };
    let row: Option<PartnerContactRow> = sqlx::query_as(
        r#"
        SELECT name, document, state_registration, email, phone, mobile
        FROM public.partner WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(pid)
    .fetch_optional(&mut *conn)
    .await?;

    let Some(p) = row else {
        return Ok(());
    };
    values.insert("cliente.nome".to_string(), p.name);
    values.insert(
        "cliente.documento".to_string(),
        format_document(clean(p.document.as_deref())),
    );
    values.insert(
        "cliente.rg_ie".to_string(),
        clean(p.state_registration.as_deref()).to_string(),
    );
    values.insert(
        "cliente.email".to_string(),
        clean(p.email.as_deref()).to_string(),
    );
    let tel = if !clean(p.mobile.as_deref()).is_empty() {
        clean(p.mobile.as_deref())
    } else {
        clean(p.phone.as_deref())
    };
    values.insert("cliente.telefone".to_string(), format_phone(tel));

    let addr: Option<PartnerAddrRow> = sqlx::query_as(
        r#"
        SELECT street, number, complement, district, city, state
        FROM public.partner_address
        WHERE tenant_id = $1 AND partner_id = $2
        ORDER BY is_default DESC, (kind = 'main') DESC, id
        LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(pid)
    .fetch_optional(&mut *conn)
    .await?;

    if let Some(a) = addr {
        values.insert(
            "cliente.endereco".to_string(),
            format_address(
                a.street.as_deref(),
                a.number.as_deref(),
                a.complement.as_deref(),
                a.district.as_deref(),
                a.city.as_deref(),
                a.state.as_deref(),
            ),
        );
    }
    Ok(())
}

// ============================================================================
// HTTP ROUTES
// ============================================================================

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/contract-templates/defaults", get(list_defaults))
        .route(
            "/v1/contract-templates",
            get(list_templates).post(create_template),
        )
        .route("/v1/contract-templates/trash", get(trash_templates))
        .route(
            "/v1/contract-templates/{id}",
            get(get_template)
                .put(update_template)
                .delete(delete_template),
        )
        .route(
            "/v1/contract-templates/{id}/restore",
            post(restore_template),
        )
        .route(
            "/v1/contract-templates/{id}/revisions",
            get(revisions_template),
        )
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ContractFieldView {
    pub key: String,
    pub label: String,
    pub example: String,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ContractTemplateDefaultView {
    pub kind: String,
    pub name: String,
    pub body: String,
    pub fields: Vec<ContractFieldView>,
}

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ContractTemplateView {
    pub id: Uuid,
    pub kind: String,
    pub name: String,
    pub body: String,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ContractTemplateInput {
    pub kind: Option<String>,
    pub name: Option<String>,
    pub body: Option<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct ContractTemplateQuery {
    pub q: Option<String>,
    pub kind: Option<String>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

fn validate_template(
    input: &ContractTemplateInput,
    existing_kind: Option<&str>,
) -> AppResult<(String, String, String)> {
    let mut errs = ValidationErrors::new();
    let kind = input
        .kind
        .as_deref()
        .map(str::trim)
        .unwrap_or("")
        .to_string();
    if kind.is_empty() {
        errs.add("kind", "não deve ser nulo");
    } else if kind != KIND_SALE && kind != KIND_SERVICE_ORDER {
        errs.add("kind", "valor inválido");
    }
    let name = input
        .name
        .as_deref()
        .map(str::trim)
        .unwrap_or("")
        .to_string();
    if name.is_empty() {
        errs.add("name", "não deve estar em branco");
    } else if name.chars().count() > 255 {
        errs.add("name", "tamanho deve ser no máximo 255");
    }
    let body = input
        .body
        .as_deref()
        .map(|s| s.replace("\r\n", "\n").trim().to_string())
        .unwrap_or_default();
    if body.is_empty() {
        errs.add("body", "não deve estar em branco");
    } else if body.chars().count() > MAX_BODY {
        errs.add("body", "tamanho deve ser no máximo 50000");
    }
    errs.check()?;

    if let Some(was) = existing_kind {
        if was != kind {
            return Err(AppError::invalid(
                "kind",
                "O tipo do contrato não muda: exclua este e personalize o outro.",
            ));
        }
    }
    let unknown = unknown_fields(&kind, &body);
    if !unknown.is_empty() {
        return Err(AppError::invalid(
            "body",
            format!("Campo desconhecido no contrato: {}.", unknown.join(", ")),
        ));
    }
    Ok((kind, name, body))
}

#[utoipa::path(
    get,
    path = "/v1/contract-templates/defaults",
    tag = "ContractTemplate",
    responses((status = 200, body = [ContractTemplateDefaultView])),
    security(("Bearer" = []))
)]
pub async fn list_defaults(caller: Caller) -> AppResult<Json<Vec<ContractTemplateDefaultView>>> {
    caller.allow("contract_templates.read")?;
    let list = [KIND_SALE, KIND_SERVICE_ORDER]
        .into_iter()
        .map(|kind| {
            let (name, body) = default_of(kind);
            let fields = fields_of(kind)
                .into_iter()
                .map(|f| ContractFieldView {
                    key: f.key.to_string(),
                    label: f.label.to_string(),
                    example: f.example.to_string(),
                })
                .collect();
            ContractTemplateDefaultView {
                kind: kind.to_string(),
                name: name.to_string(),
                body: body.to_string(),
                fields,
            }
        })
        .collect();
    Ok(Json(list))
}

#[utoipa::path(
    get,
    path = "/v1/contract-templates",
    tag = "ContractTemplate",
    params(ContractTemplateQuery),
    responses((status = 200, body = [ContractTemplateView])),
    security(("Bearer" = []))
)]
pub async fn list_templates(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<ContractTemplateQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("contract_templates.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.contract_template WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    if let Some(kind) = q.kind.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        count_qb.push(" AND kind = ").push_bind(kind.to_string());
    }
    if let Some(text) = q.q.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        count_qb
            .push(" AND unaccent(name) ILIKE unaccent(")
            .push_bind(search_pattern(text))
            .push(") ESCAPE '\\'");
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        "SELECT id, kind, name, body, created_at, updated_at FROM public.contract_template WHERE tenant_id = ",
    );
    qb.push_bind(tenant);
    if let Some(kind) = q.kind.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        qb.push(" AND kind = ").push_bind(kind.to_string());
    }
    if let Some(text) = q.q.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        qb.push(" AND unaccent(name) ILIKE unaccent(")
            .push_bind(search_pattern(text))
            .push(") ESCAPE '\\'");
    }
    qb.push(" ORDER BY id LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let items: Vec<ContractTemplateView> = qb.build_query_as().fetch_all(&state.db).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/contract-templates").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/contract-templates/{id}",
    tag = "ContractTemplate",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = ContractTemplateView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_template(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ContractTemplateView>> {
    let tenant = caller.allow("contract_templates.read")?;
    let row: Option<ContractTemplateView> = sqlx::query_as(
        "SELECT id, kind, name, body, created_at, updated_at FROM public.contract_template WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?;
    Ok(Json(row.ok_or_else(AppError::not_found)?))
}

#[utoipa::path(
    post,
    path = "/v1/contract-templates",
    tag = "ContractTemplate",
    request_body = ContractTemplateInput,
    responses((status = 201, body = ContractTemplateView)),
    security(("Bearer" = []))
)]
pub async fn create_template(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<ContractTemplateInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("contract_templates.create")?;
    let (kind, name, body) = validate_template(&input, None)?;
    let id = new_id();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    sqlx::query(
        r#"
        INSERT INTO public.contract_template (tenant_id, id, kind, name, body, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&kind)
    .bind(&name)
    .bind(&body)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = ContractTemplateView {
        id,
        kind,
        name,
        body,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    let mut resp = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/contract-templates/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    put,
    path = "/v1/contract-templates/{id}",
    tag = "ContractTemplate",
    params(("id" = Uuid, Path)),
    request_body = ContractTemplateInput,
    responses((status = 200, body = ContractTemplateView)),
    security(("Bearer" = []))
)]
pub async fn update_template(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<ContractTemplateInput>,
) -> AppResult<Json<ContractTemplateView>> {
    let tenant = caller.allow("contract_templates.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: Option<ContractTemplateView> = sqlx::query_as(
        "SELECT id, kind, name, body, created_at, updated_at FROM public.contract_template WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(existing) = existing else {
        return Err(AppError::not_found());
    };
    let (kind, name, body) = validate_template(&input, Some(&existing.kind))?;

    sqlx::query(
        r#"
        UPDATE public.contract_template
        SET name = $3, body = $4, updated_at = $5, updated_by = $6
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&body)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = ContractTemplateView {
        id,
        kind,
        name,
        body,
        created_at: existing.created_at,
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/contract-templates/{id}",
    tag = "ContractTemplate",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_template(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("contract_templates.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: Option<ContractTemplateView> = sqlx::query_as(
        "SELECT id, kind, name, body, created_at, updated_at FROM public.contract_template WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(existing) = existing else {
        return Err(AppError::not_found());
    };
    sqlx::query("DELETE FROM public.contract_template WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_DEL,
        &serde_json::to_value(&existing).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/contract-templates/trash",
    tag = "ContractTemplate",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_templates(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("contract_templates.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY, page, size).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/contract-templates/trash").into_response())
}

#[utoipa::path(
    post,
    path = "/v1/contract-templates/{id}/restore",
    tag = "ContractTemplate",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = ContractTemplateView)),
    security(("Bearer" = []))
)]
pub async fn restore_template(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ContractTemplateView>> {
    let tenant = caller.allow("contract_templates.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data: Option<serde_json::Value> = sqlx::query_scalar(
        r#"
        SELECT r.data FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3 AND r.rev_type = 2
        ORDER BY r.revision_id DESC LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(ENTITY)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(data) = data else {
        return Err(AppError::not_found());
    };
    let kind = data
        .get("kind")
        .and_then(|v| v.as_str())
        .unwrap_or(KIND_SALE)
        .to_string();
    let name = data
        .get("name")
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .to_string();
    let body = data
        .get("body")
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .to_string();
    sqlx::query(
        r#"
        INSERT INTO public.contract_template (tenant_id, id, kind, name, body, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&kind)
    .bind(&name)
    .bind(&body)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = ContractTemplateView {
        id,
        kind,
        name,
        body,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/contract-templates/{id}/revisions",
    tag = "ContractTemplate",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_template(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("contract_templates.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY, id).await?;
    Ok(Json(list))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn placeholder_validation_and_rendering() {
        assert!(unknown_fields(KIND_SALE, SALE_DEFAULT_BODY).is_empty());
        assert!(unknown_fields(KIND_SERVICE_ORDER, SERVICE_ORDER_DEFAULT_BODY).is_empty());
        let bad = unknown_fields(KIND_SALE, "Olá {{cliente.nome}} {{os.numero}} {{foo.bar}}");
        assert_eq!(bad, vec!["{{os.numero}}", "{{foo.bar}}"]);

        let mut vals = Values::new();
        vals.insert("cliente.nome".into(), "Maria".into());
        assert_eq!(
            render("Oi {{ cliente.nome }}, tel {{cliente.telefone}}", &vals),
            format!("Oi Maria, tel {BLANK}")
        );
    }
}
