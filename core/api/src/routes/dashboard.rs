//! The dashboard (04 §12.1): the summary of the period and the sales over time

use axum::extract::State;
use axum::response::{IntoResponse, Response};
use axum::routing::get;
use axum::Json;
use service::dashboard;

use crate::error::AppResult;
use crate::extract::{Caller, Origin};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new().route("/v1/dashboard/summary", get(summary)).route("/v1/dashboard/sales-chart", get(sales_chart))
}

async fn summary(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(dashboard::summary(&state.db, &actor, &origin.params).await?).into_response())
}

async fn sales_chart(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(dashboard::sales_chart(&state.db, &actor, &origin.params).await?).into_response())
}
