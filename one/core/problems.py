"""
Failures as application/problem+json (RFC 9457, docs/02 §8.2): a Problem carries the status, the
stable code clients switch on, the title and the detail; the request id goes in every body. A
constraint violation of the database is 409 without a body.
"""

import logging

from django.db import IntegrityError
from django.http import HttpResponse
from rest_framework import exceptions as drf

from core.json import dumps

log = logging.getLogger("decisao")
ERROR_TYPE = "https://decisao.net/errors/"


class Problem(Exception):
    def __init__(self, status: int, code: str, title: str, detail: str, errors: dict | None = None):
        super().__init__(f"{status} {code}: {detail}")
        self.status, self.code, self.title, self.detail, self.errors = status, code, title, detail, errors

    def response(self, request_id: str) -> HttpResponse:
        body = {
            "type": ERROR_TYPE + self.code,
            "title": self.title,
            "status": self.status,
            "code": self.code,
            "detail": self.detail,
        }
        if self.errors is not None:
            body["errors"] = self.errors
        body["requestId"] = request_id
        response = HttpResponse(dumps(body), status=self.status, content_type="application/problem+json")
        if self.status == 503:
            response["Retry-After"] = "1"
        return response


class Conflict(Exception):
    """A constraint of the database refused the write: 409 without a body"""


def validation(errors: dict[str, list[str]]) -> Problem:
    return Problem(
        422,
        "validation_error",
        "Dados inválidos",
        "Um ou mais campos são inválidos.",
        {k: sorted(v) for k, v in errors.items()},
    )


def invalid(field: str, message: str) -> Problem:
    return validation({field: [message]})


def unauthorized(code: str = "unauthorized", detail: str = "Autenticação necessária.") -> Problem:
    return Problem(401, code, "Não autenticado", detail)


def forbidden(code: str, detail: str) -> Problem:
    return Problem(403, code, "Acesso negado", detail)


def not_found(detail: str = "Registro não encontrado.") -> Problem:
    return Problem(404, "not_found", "Não encontrado", detail)


def conflict(code: str, detail: str) -> Problem:
    return Problem(409, code, "Conflito", detail)


def bad_request(detail: str) -> Problem:
    return Problem(400, "bad_request", "Requisição inválida", detail)


def unsupported_media_type() -> Problem:
    return Problem(
        415, "unsupported_media_type", "Tipo de conteúdo não suportado", "Tipo de conteúdo não suportado nesta rota."
    )


def too_large() -> Problem:
    return Problem(413, "payload_too_large", "Requisição muito grande", "O corpo da requisição excede o limite.")


def unavailable() -> Problem:
    return Problem(
        503, "service_unavailable", "Serviço indisponível", "A API está ocupada; tente de novo em instantes."
    )


def internal() -> Problem:
    return Problem(500, "internal_error", "Erro interno", "Erro inesperado. Informe o requestId ao suporte.")


def invalid_reference(field: str) -> Problem:
    return Problem(
        422,
        "invalid_reference",
        "Referência inválida",
        "Um ou mais registros informados não existem.",
        {field: ["Registro não encontrado."]},
    )


def of_status(status: int) -> Problem | None:
    """The problem of a status the routing or the server answers"""
    return {
        401: unauthorized(),
        404: not_found(),
        405: Problem(405, "method_not_allowed", "Método não permitido", "Método não permitido nesta rota."),
        406: Problem(406, "not_acceptable", "Formato não aceito", "A API responde em application/json."),
        413: too_large(),
        415: unsupported_media_type(),
    }.get(status)


def request_id_of(request) -> str:
    return getattr(request, "request_id", "") or ""


def respond(request, error: Exception) -> HttpResponse:
    """The answer of any failure of a view"""
    from django.core.exceptions import RequestDataTooBig
    from django.db import OperationalError

    if isinstance(error, RequestDataTooBig):
        return too_large().response(request_id_of(request))
    if isinstance(error, OperationalError) and _pool_timeout(error):
        return unavailable().response(request_id_of(request))
    from django.db.models import ProtectedError, RestrictedError

    if isinstance(error, Conflict | IntegrityError | ProtectedError | RestrictedError):
        return HttpResponse(status=409)
    if isinstance(error, Problem):
        problem = error
    elif isinstance(error, drf.ParseError):
        problem = bad_request("JSON inválido.")
    elif isinstance(error, drf.UnsupportedMediaType):
        problem = unsupported_media_type()
    elif isinstance(error, drf.MethodNotAllowed):
        problem = of_status(405)
    elif isinstance(error, drf.NotAcceptable):
        problem = of_status(406)
    elif isinstance(error, drf.NotFound):
        problem = not_found()
    elif isinstance(error, drf.APIException) and error.status_code < 500:
        problem = of_status(error.status_code) or bad_request(str(error.detail))
    else:
        log.exception(
            "unexpected failure requestId=%s method=%s path=%s", request_id_of(request), request.method, request.path
        )
        problem = internal()
    return problem.response(request_id_of(request))


def _pool_timeout(error) -> bool:
    """A connection the pool did not give within DATABASE_ACQUISITION_TIMEOUT"""
    from psycopg_pool import PoolTimeout

    cause = error
    while cause is not None:
        if isinstance(cause, PoolTimeout):
            return True
        cause = cause.__cause__
    return False


def exception_handler(error, context):
    """DRF's EXCEPTION_HANDLER"""
    return respond(context["request"], error)
