use std::collections::{HashMap, HashSet};
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, Postgres, QueryBuilder, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{
        REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, notify_changes,
        record_audit,
    },
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc},
    pagination::{PageQuery, PageResponse, search_pattern},
};

pub const QUESTION_ENTITY: &str = "ServiceOrderQuestion";
pub const YES_ANSWER: &str = "Sim";
pub const NO_ANSWER: &str = "Não";
const MAX_OPTIONS: usize = 20;
const MAX_OPTION_LEN: usize = 100;

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route(
            "/v1/service-order-questions",
            get(list_questions).post(create_question),
        )
        .route("/v1/service-order-questions/trash", get(trash_questions))
        .route(
            "/v1/service-order-questions/{id}",
            get(get_question)
                .put(update_question)
                .delete(delete_question),
        )
        .route(
            "/v1/service-order-questions/{id}/restore",
            post(restore_question),
        )
        .route(
            "/v1/service-order-questions/{id}/revisions",
            get(question_revisions),
        )
}

#[derive(Debug, Clone, Serialize, Deserialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderQuestionView {
    pub id: Uuid,
    pub question: String,
    pub answer_type: String,
    pub options: Vec<String>,
    pub required: bool,
    pub position: i16,
    pub active: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub created_by: Option<Uuid>,
    pub updated_at: Option<DateTime<Utc>>,
    pub updated_by: Option<Uuid>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderQuestionInput {
    pub question: String,
    #[serde(default = "default_answer_type")]
    pub answer_type: String,
    #[serde(default)]
    pub options: Vec<String>,
    #[serde(default)]
    pub required: bool,
    #[serde(default)]
    pub position: i16,
    #[serde(default = "default_true")]
    pub active: bool,
}

fn default_answer_type() -> String {
    "text".to_string()
}

fn default_true() -> bool {
    true
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct QuestionListQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub active: Option<bool>,
}

fn validate_question_input(input: &mut ServiceOrderQuestionInput) -> AppResult<()> {
    let mut errs = ValidationErrors::default();
    input.question = input.question.trim().to_string();
    if input.question.is_empty() {
        errs.add("question", "Informe a pergunta.");
    } else if input.question.chars().count() > 500 {
        errs.add("question", "A pergunta pode ter no máximo 500 caracteres.");
    }

    if !matches!(input.answer_type.as_str(), "text" | "yes_no" | "choice") {
        errs.add("answerType", "Tipo de resposta inválido.");
    }

    if input.position < 0 || input.position > 9999 {
        errs.add("position", "A posição deve ficar entre 0 e 9999.");
    }

    if input.answer_type == "choice" {
        let mut clean = Vec::new();
        for raw in &input.options {
            let trimmed = raw.trim();
            if trimmed.is_empty() {
                continue;
            }
            if trimmed.chars().count() > MAX_OPTION_LEN {
                errs.add(
                    "options",
                    format!("Cada opção pode ter no máximo {MAX_OPTION_LEN} caracteres."),
                );
                break;
            }
            if clean
                .iter()
                .any(|existing: &String| existing.to_lowercase() == trimmed.to_lowercase())
            {
                errs.add("options", format!("A opção \"{trimmed}\" está repetida."));
                break;
            }
            clean.push(trimmed.to_string());
        }
        if errs.is_empty() && (clean.len() < 2 || clean.len() > MAX_OPTIONS) {
            errs.add(
                "options",
                format!("Uma pergunta de escolha tem de 2 a {MAX_OPTIONS} opções."),
            );
        }
        input.options = clean;
    } else {
        input.options.clear();
    }

    errs.check()
}

#[utoipa::path(
    get,
    path = "/v1/service-order-questions",
    tag = "ServiceOrders",
    params(QuestionListQuery),
    responses((status = 200, body = Vec<ServiceOrderQuestionView>)),
    security(("Bearer" = []))
)]
pub async fn list_questions(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<QuestionListQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("service_order_questions.read")?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;
    let offset = page * size;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.service_order_question WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    if let Some(active) = query.active {
        count_qb.push(" AND active = ");
        count_qb.push_bind(active);
    }
    if let Some(q) = query.q.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        count_qb.push(" AND public.search_text(question) LIKE ");
        count_qb.push_bind(search_pattern(q));
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT id, question, answer_type, options, required, "position", active,
               created_at, created_by, updated_at, updated_by
        FROM public.service_order_question
        WHERE tenant_id = "#,
    );
    qb.push_bind(tenant);
    if let Some(active) = query.active {
        qb.push(" AND active = ");
        qb.push_bind(active);
    }
    if let Some(q) = query.q.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        qb.push(" AND public.search_text(question) LIKE ");
        qb.push_bind(search_pattern(q));
    }
    qb.push(r#" ORDER BY "position", id LIMIT "#);
    qb.push_bind(size);
    qb.push(" OFFSET ");
    qb.push_bind(offset);

    let items: Vec<ServiceOrderQuestionView> = qb.build_query_as().fetch_all(&state.db).await?;
    Ok(PageResponse::new(
        items,
        page,
        size,
        total,
        "/v1/service-order-questions",
    )
    .into_response())
}

#[utoipa::path(
    get,
    path = "/v1/service-order-questions/{id}",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da pergunta")),
    responses((status = 200, body = ServiceOrderQuestionView)),
    security(("Bearer" = []))
)]
pub async fn get_question(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ServiceOrderQuestionView>> {
    let tenant = caller.allow("service_order_questions.read")?;
    let row: ServiceOrderQuestionView = sqlx::query_as(
        r#"
        SELECT id, question, answer_type, options, required, "position", active,
               created_at, created_by, updated_at, updated_by
        FROM public.service_order_question
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

#[utoipa::path(
    post,
    path = "/v1/service-order-questions",
    tag = "ServiceOrders",
    request_body = ServiceOrderQuestionInput,
    responses((status = 201, body = ServiceOrderQuestionView)),
    security(("Bearer" = []))
)]
pub async fn create_question(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(mut input): Json<ServiceOrderQuestionInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("service_order_questions.create")?;
    validate_question_input(&mut input)?;

    let now = now_utc();
    let id = new_id();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let row: ServiceOrderQuestionView = sqlx::query_as(
        r#"
        INSERT INTO public.service_order_question (
            tenant_id, id, question, answer_type, options, required, "position", active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $9, $10)
        RETURNING id, question, answer_type, options, required, "position", active,
                  created_at, created_by, updated_at, updated_by
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&input.question)
    .bind(&input.answer_type)
    .bind(&input.options)
    .bind(input.required)
    .bind(input.position)
    .bind(input.active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        QUESTION_ENTITY,
        id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap_or_default(),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order_question").await?;
    tx.commit().await?;

    let mut resp = (StatusCode::CREATED, Json(row)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/service-order-questions/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    put,
    path = "/v1/service-order-questions/{id}",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da pergunta")),
    request_body = ServiceOrderQuestionInput,
    responses((status = 200, body = ServiceOrderQuestionView)),
    security(("Bearer" = []))
)]
pub async fn update_question(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(mut input): Json<ServiceOrderQuestionInput>,
) -> AppResult<Json<ServiceOrderQuestionView>> {
    let tenant = caller.allow("service_order_questions.update")?;
    validate_question_input(&mut input)?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let row: ServiceOrderQuestionView = sqlx::query_as(
        r#"
        UPDATE public.service_order_question
        SET question = $3, answer_type = $4, options = $5, required = $6,
            "position" = $7, active = $8, updated_at = $9, updated_by = $10
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, question, answer_type, options, required, "position", active,
                  created_at, created_by, updated_at, updated_by
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&input.question)
    .bind(&input.answer_type)
    .bind(&input.options)
    .bind(input.required)
    .bind(input.position)
    .bind(input.active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        QUESTION_ENTITY,
        id,
        REV_MOD,
        &serde_json::to_value(&row).unwrap_or_default(),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order_question").await?;
    tx.commit().await?;

    Ok(Json(row))
}

#[utoipa::path(
    delete,
    path = "/v1/service-order-questions/{id}",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da pergunta")),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_question(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("service_order_questions.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let row: ServiceOrderQuestionView = sqlx::query_as(
        r#"
        SELECT id, question, answer_type, options, required, "position", active,
               created_at, created_by, updated_at, updated_by
        FROM public.service_order_question
        WHERE tenant_id = $1 AND id = $2
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let used: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.service_order_answer WHERE tenant_id = $1 AND question_id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    if used {
        return Err(AppError::conflict(
            "question_in_use",
            "Esta pergunta já foi respondida em ordens de serviço. Desative-a em vez de excluir.",
        ));
    }

    sqlx::query("DELETE FROM public.service_order_question WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        QUESTION_ENTITY,
        id,
        REV_DEL,
        &serde_json::to_value(&row).unwrap_or_default(),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order_question").await?;
    tx.commit().await?;

    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/service-order-questions/trash",
    tag = "ServiceOrders",
    params(PageQuery),
    responses((status = 200, body = Vec<RevisionView>)),
    security(("Bearer" = []))
)]
pub async fn trash_questions(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("service_order_questions.trash")?;
    let (page, size) = query.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, QUESTION_ENTITY, page, size).await?;
    Ok(PageResponse::new(
        items,
        page,
        size,
        total,
        "/v1/service-order-questions/trash",
    )
    .into_response())
}

#[utoipa::path(
    post,
    path = "/v1/service-order-questions/{id}/restore",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da pergunta")),
    responses((status = 200, body = ServiceOrderQuestionView)),
    security(("Bearer" = []))
)]
pub async fn restore_question(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ServiceOrderQuestionView>> {
    let tenant = caller.allow("service_order_questions.trash")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let snap: Option<serde_json::Value> = sqlx::query_scalar(
        r#"
        SELECT r.data
        FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3 AND r.rev_type = 2
          AND r.revision_id = (
              SELECT MAX(x.revision_id) FROM public.audit_record x
              WHERE x.tenant_id = r.tenant_id AND x.entity_type = r.entity_type AND x.entity_id = r.entity_id
          )
        "#,
    )
    .bind(tenant)
    .bind(QUESTION_ENTITY)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some(data) = snap else {
        return Err(AppError::not_found_because("Registro não encontrado na lixeira."));
    };
    let old: ServiceOrderQuestionView = serde_json::from_value(data)
        .map_err(|_| AppError::conflict("restore_failed", "Não foi possível restaurar o registro."))?;

    let row: ServiceOrderQuestionView = sqlx::query_as(
        r#"
        INSERT INTO public.service_order_question (
            tenant_id, id, question, answer_type, options, required, "position", active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
        RETURNING id, question, answer_type, options, required, "position", active,
                  created_at, created_by, updated_at, updated_by
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&old.question)
    .bind(&old.answer_type)
    .bind(&old.options)
    .bind(old.required)
    .bind(old.position)
    .bind(old.active)
    .bind(old.created_at.unwrap_or(now))
    .bind(old.created_by)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        QUESTION_ENTITY,
        id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap_or_default(),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order_question").await?;
    tx.commit().await?;

    Ok(Json(row))
}

#[utoipa::path(
    get,
    path = "/v1/service-order-questions/{id}/revisions",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da pergunta")),
    responses((status = 200, body = Vec<RevisionView>)),
    security(("Bearer" = []))
)]
pub async fn question_revisions(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("service_order_questions.audit")?;
    let items = list_revisions(&state.db, tenant, QUESTION_ENTITY, id).await?;
    Ok(Json(items))
}

// ---------------------------------------------------------------------------
// Answer validation & normalization for Service Orders
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderAnswerInput {
    pub question_id: Uuid,
    pub answer: String,
}

#[derive(Debug, Clone, Serialize, Deserialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderAnswerView {
    pub id: Uuid,
    pub line: i16,
    pub question_id: Uuid,
    pub question: String,
    pub answer_type: String,
    pub answer: String,
}

#[derive(Debug, Clone)]
pub struct ResolvedAnswer {
    pub line: i16,
    pub question_id: Uuid,
    pub question: String,
    pub answer_type: String,
    pub answer: String,
}

#[derive(Debug, Clone, FromRow)]
struct QuestionRow {
    id: Uuid,
    question: String,
    answer_type: String,
    options: Vec<String>,
    required: bool,
    active: bool,
}

/// Normalizes a single answer against its question type & options.
pub fn normalize_answer(answer_type: &str, options: &[String], given: &str) -> Option<String> {
    let trimmed = given.trim();
    match answer_type {
        "yes_no" => match trimmed.to_lowercase().as_str() {
            "sim" | "s" | "true" | "yes" | "1" => Some(YES_ANSWER.to_string()),
            "não" | "nao" | "n" | "false" | "no" | "0" => Some(NO_ANSWER.to_string()),
            _ => None,
        },
        "choice" => options
            .iter()
            .find(|opt| opt.to_lowercase() == trimmed.to_lowercase())
            .cloned(),
        _ => {
            if trimmed.is_empty() {
                None
            } else {
                Some(trimmed.to_string())
            }
        }
    }
}

/// Validates and snapshots questionnaire answers for a service order create/update.
/// Matches Go's `checkAnswers`:
/// - On update, answers whose text hasn't changed keep their original snapshot even if the question
///   was modified or deactivated.
/// - On online create (`creating && !is_offline`), all active required questions must be answered.
/// - On offline create (`is_offline`), required questions are not enforced.
pub async fn check_answers(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    inputs: &[ServiceOrderAnswerInput],
    existing: &[ServiceOrderAnswerView],
    creating: bool,
    is_offline: bool,
) -> AppResult<Vec<ResolvedAnswer>> {
    let all_questions: Vec<QuestionRow> = sqlx::query_as(
        r#"
        SELECT id, question, answer_type, options, required, active
        FROM public.service_order_question
        WHERE tenant_id = $1
        ORDER BY "position", id
        "#,
    )
    .bind(tenant)
    .fetch_all(&mut **tx)
    .await?;

    let by_id: HashMap<Uuid, &QuestionRow> = all_questions.iter().map(|q| (q.id, q)).collect();
    let existing_by_q: HashMap<Uuid, &ServiceOrderAnswerView> =
        existing.iter().map(|a| (a.question_id, a)).collect();

    let mut seen = HashSet::new();
    let mut resolved = Vec::with_capacity(inputs.len());

    for (idx, item) in inputs.iter().enumerate() {
        let field = format!("answers[{idx}]");
        if !seen.insert(item.question_id) {
            return Err(AppError::invalid(
                format!("{field}.questionId"),
                "Esta pergunta já foi respondida.",
            ));
        }

        let trimmed = item.answer.trim();
        if trimmed.is_empty() {
            continue;
        }
        if trimmed.chars().count() > 2000 {
            return Err(AppError::invalid(
                format!("{field}.answer"),
                "A resposta pode ter no máximo 2000 caracteres.",
            ));
        }

        // Preserve unchanged historical answers on update.
        if !creating {
            if let Some(prev) = existing_by_q.get(&item.question_id) {
                if prev.answer == trimmed {
                    resolved.push(ResolvedAnswer {
                        line: (resolved.len() + 1) as i16,
                        question_id: prev.question_id,
                        question: prev.question.clone(),
                        answer_type: prev.answer_type.clone(),
                        answer: prev.answer.clone(),
                    });
                    continue;
                }
            }
        }

        let Some(q) = by_id.get(&item.question_id) else {
            return Err(AppError::invalid(
                format!("{field}.questionId"),
                "Pergunta não encontrada.",
            ));
        };

        if !q.active && !existing_by_q.contains_key(&item.question_id) && !is_offline {
            return Err(AppError::invalid(
                format!("{field}.questionId"),
                "Esta pergunta está inativa.",
            ));
        }

        let normalized = match normalize_answer(&q.answer_type, &q.options, trimmed) {
            Some(v) => v,
            None => {
                let msg = match q.answer_type.as_str() {
                    "yes_no" => "Responda Sim ou Não.".to_string(),
                    "choice" => format!(
                        "Escolha uma das opções: {}.",
                        q.options.join(", ")
                    ),
                    _ => "Informe a resposta.".to_string(),
                };
                return Err(AppError::invalid(format!("{field}.answer"), msg));
            }
        };

        resolved.push(ResolvedAnswer {
            line: (resolved.len() + 1) as i16,
            question_id: q.id,
            question: q.question.clone(),
            answer_type: q.answer_type.clone(),
            answer: normalized,
        });
    }

    if creating && !is_offline {
        let answered: HashSet<Uuid> = resolved.iter().map(|a| a.question_id).collect();
        for q in &all_questions {
            if q.active && q.required && !answered.contains(&q.id) {
                return Err(AppError::invalid(
                    "answers",
                    format!("Responda a pergunta obrigatória: \"{}\".", q.question),
                ));
            }
        }
    }

    // Reorder answers to match questionnaire order (with any remaining at the end)
    let order_map: HashMap<Uuid, usize> = all_questions
        .iter()
        .enumerate()
        .map(|(i, q)| (q.id, i))
        .collect();
    resolved.sort_by_key(|a| order_map.get(&a.question_id).copied().unwrap_or(usize::MAX));
    for (idx, a) in resolved.iter_mut().enumerate() {
        a.line = (idx + 1) as i16;
    }

    Ok(resolved)
}
