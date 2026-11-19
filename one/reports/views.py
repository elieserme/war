"""GET /v1/reports (the catalog the caller may emit) and GET /v1/reports/{id} in JSON, CSV or PDF"""

from __future__ import annotations

import logging
import time

from django.conf import settings
from django.core.files.storage import default_storage
from django.http import HttpResponse
from django.urls import path

from accounts.models import Company, User
from core import access, enums, problems
from core.http import ok, origin_of
from core.json import instant
from core.resources import View
from core.text import sao_paulo_today
from reports import pdf
from reports.base import Context, cell_json, cnpj, csv_of, filters_of, now, totals_of, values_of
from reports.catalog import BY_ID, CATALOG

log = logging.getLogger(__name__)


class Catalog(View):
    def get(self, request):
        caller = access.authenticate(request)
        return ok([r.entry() for r in CATALOG if r.allowed(caller)])


def format_of(given: str | None, accept: str) -> str:
    text = (given or "").strip()
    if not text:
        if "application/pdf" in accept:
            return "pdf"
        if "text/csv" in accept:
            return "csv"
        return "json"
    if text in ("json", "csv", "pdf"):
        return text
    raise problems.invalid("format", "Use json, csv ou pdf.")


def download(body: bytes, content_type: str, report, c: Context, extension: str) -> HttpResponse:
    """curva-abc-2026-07-01-a-2026-09-30.pdf: the period, the month or the day of emission
    (docs/02 §17.3)"""
    start, end, month = c.date("dateFrom"), c.date("dateTo"), c.date("month")
    if start is not None and end is not None:
        suffix = f"{start.isoformat()}-a-{end.isoformat()}"
    elif month is not None:
        suffix = month.strftime("%Y-%m")
    else:
        suffix = sao_paulo_today().isoformat()
    response = HttpResponse(body, content_type=content_type)
    response["Content-Disposition"] = f'attachment; filename="{report.file_name}-{suffix}.{extension}"'
    response["Cache-Control"] = "no-store"
    return response


def header_of(caller, report, filters: list[str]) -> pdf.Header:
    company = Company.objects.get(id=caller.company_id)
    user = User.objects.filter(id=caller.user_id).values_list("name", flat=True).first()
    logo = None
    if company.logo_path:
        try:
            with default_storage.open(company.logo_path) as f:
                logo = f.read()
        except Exception:
            log.warning("Could not read the logo path=%s", company.logo_path, exc_info=True)
    name = company.trade_name if company.trade_name.strip() else company.legal_name
    return pdf.Header(name, cnpj(company.id), logo, report.title, " · ".join(filters), now(), user)


class Emit(View):
    def get(self, request, id):
        caller = access.authenticate(request)
        tenant = caller.company()
        report = BY_ID.get(id)
        if report is None:
            raise problems.not_found()
        if not report.allowed(caller):
            permission = "cash_sessions.open" if report.access.cash_session else report.access.permission
            raise problems.forbidden("forbidden", "Permissão necessária: " + permission)
        o = origin_of(request)
        format_ = format_of(o.param("format"), request.headers.get("Accept", ""))
        context = Context(caller, tenant, values_of(report, o))
        clock = time.monotonic()
        data = report.query(context)
        if len(data.rows) > settings.REPORT_MAX_ROWS:
            raise problems.Problem(
                422,
                "report_too_large",
                "Relatório muito grande",
                f"O relatório passa de {settings.REPORT_MAX_ROWS} linhas; restrinja os filtros.",
            )
        filters = filters_of(context)
        totals = totals_of(data)
        try:
            if format_ == "csv":
                return download(csv_of(report, data).encode(), "text/csv; charset=UTF-8", report, context, "csv")
            if format_ == "pdf":
                body = pdf.render(report, data, totals, header_of(caller, report, filters))
                return download(body, "application/pdf", report, context, "pdf")
            return ok(
                {
                    "report": report.id,
                    "title": report.title,
                    "filters": filters,
                    "columns": [c.json() for c in data.columns],
                    "rows": [{k: cell_json(v) for k, v in row.items()} for row in data.rows],
                    "totals": {k: cell_json(v) for k, v in totals},
                    "notes": data.notes,
                    "generatedAt": instant(now()),
                }
            )
        finally:
            elapsed = int((time.monotonic() - clock) * 1000)
            log.info(
                "Report %s (%s): %d rows in %d ms, tenant %s, user %s",
                report.id,
                format_,
                len(data.rows),
                elapsed,
                tenant,
                caller.user_id,
            )


class Enums(View):
    def get(self, request):
        access.authenticate(request)
        return ok(enums.all_enums())


urlpatterns = [
    path("v1/enums", Enums.as_view()),
    path("v1/reports", Catalog.as_view()),
    path("v1/reports/<str:id>", Emit.as_view()),
]
