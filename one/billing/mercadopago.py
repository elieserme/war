"""
The client of Mercado Pago (docs/10 §3.4): the payments of the Checkout Transparente (card and Pix)
and their refunds; every write carries X-Idempotency-Key. The webhook's x-signature is checked
here too. transport is the HTTP call (the tests put a fake Mercado Pago in its place).
"""

from __future__ import annotations

import hashlib
import hmac
import json
import urllib.error
import urllib.request
from datetime import timedelta
from decimal import Decimal

from django.conf import settings

from core import problems
from core.audit import now

PIX_MINUTES = 30


def unavailable() -> problems.Problem:
    return problems.Problem(
        503,
        "billing_unavailable",
        "Pagamento indisponível",
        "O pagamento on-line não está disponível no momento. Fale com o suporte.",
    )


def provider_error(error: Exception) -> problems.Problem:
    return problems.Problem(
        502,
        "payment_provider_error",
        "Falha no Mercado Pago",
        f"O Mercado Pago não respondeu como esperado. Tente de novo em instantes. ({error})",
    )


class ProviderResponse(Exception):
    """An answer of Mercado Pago other than 2xx"""

    def __init__(self, status: int, message: str):
        super().__init__(message)
        self.status = status


def transport(method: str, url: str, headers: dict, body: bytes | None) -> tuple[int, bytes]:
    request = urllib.request.Request(url, data=body, method=method, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=20) as response:  # noqa: S310 (the URL of the settings)
            return response.status, response.read(1 << 20)
    except urllib.error.HTTPError as error:
        return error.code, error.read(1 << 20)


class MercadoPago:
    def __init__(self, base: str, token: str):
        self.base, self.token = base.rstrip("/"), token

    def do(self, method: str, path: str, key: str = "", body: dict | None = None) -> dict:
        headers = {"Authorization": "Bearer " + self.token, "Accept": "application/json"}
        data = None
        if body is not None:
            data = json.dumps(body).encode()
            headers["Content-Type"] = "application/json"
        if key:
            headers["X-Idempotency-Key"] = key
        status, raw = transport(method, self.base + path, headers, data)
        if status >= 300:
            text = raw.decode(errors="replace").strip()[:300]
            raise ProviderResponse(status, f"{method} {path}: {status} {text}")
        return json.loads(raw or b"{}", parse_float=Decimal)

    def create_payment(self, inv, request: dict, key: str) -> dict:
        """Charges the open invoice: its total, never an amount of the client, in one installment;
        a Pix expires in PIX_MINUTES"""
        from billing.service import day

        payer = {"email": request["email"]}
        if request.get("documentNumber"):
            payer["identification"] = {"type": request["documentType"], "number": request["documentNumber"]}
        body = {
            "transaction_amount": float(inv.total.amount),
            "description": f"Plano {inv.plan.name} — fatura {inv.number} "
            f"({day(inv.period_start)} a {day(inv.period_end)})",
            "external_reference": str(inv.id),
            "payment_method_id": request["paymentMethodId"],
            "payer": payer,
            "statement_descriptor": "DECISAO",
            "metadata": {"company_id": inv.company_id, "invoice_number": inv.number},
        }
        if request["paymentMethodId"] == "pix":
            expires = now() + timedelta(minutes=PIX_MINUTES)
            body["date_of_expiration"] = expires.isoformat(timespec="milliseconds")
        else:
            body["token"], body["installments"] = request["token"], 1
            if request.get("issuerId"):
                body["issuer_id"] = int(request["issuerId"])
        if settings.MERCADOPAGO_NOTIFICATION_URL:
            body["notification_url"] = settings.MERCADOPAGO_NOTIFICATION_URL
        try:
            payment = self.do("POST", "/v1/payments", key, body)
        except ProviderResponse as error:
            # 400: the data of the payment (the e-mail, the document, the card token), not a
            # failure of Mercado Pago to try again
            if error.status == 400:
                raise problems.Problem(
                    422,
                    "payment_rejected",
                    "Pagamento recusado",
                    "O Mercado Pago não aceitou os dados do pagamento. Confira o e-mail, o CPF ou CNPJ e o "
                    f"cartão. ({error})",
                ) from None
            raise provider_error(error) from None
        except (OSError, ValueError) as error:
            raise provider_error(error) from None
        if not payment.get("id"):
            raise provider_error(ValueError("payment without id"))
        return payment

    def get_payment(self, id_: str) -> dict:
        """The payment (what a webhook only announces)"""
        try:
            return self.do("GET", "/v1/payments/" + id_)
        except (ProviderResponse, OSError, ValueError) as error:
            raise provider_error(error) from None

    def refund_payment(self, payment: str, value: Decimal | None, key: str) -> dict:
        """Refunds all the payment (value None) or a part"""
        body = {}
        if value is not None:
            body["amount"] = float(value)
        try:
            return self.do("POST", f"/v1/payments/{payment}/refunds", key, body)
        except (ProviderResponse, OSError, ValueError) as error:
            raise provider_error(error) from None


def client() -> MercadoPago | None:
    """The client of the settings, or None when the payments are off (no token)"""
    if not settings.MERCADOPAGO_ACCESS_TOKEN:
        return None
    return MercadoPago(settings.MERCADOPAGO_API_URL, settings.MERCADOPAGO_ACCESS_TOKEN)


def waiting(p: dict) -> bool:
    """Not decided yet: a Pix not paid, a card in review"""
    return p.get("status") in ("pending", "in_process", "authorized")


def method(p: dict) -> str:
    """How the payment was made, as the invoices say it"""
    kind = p.get("payment_type_id") or ""
    if p.get("payment_method_id") == "pix" or kind == "bank_transfer":
        return "pix"
    if kind == "ticket":
        return "boleto"
    return kind or "mercadopago"


def payment_id(p: dict) -> str:
    value = p.get("id")
    return str(value) if value is not None else ""


def signature_valid(secret: str, signature: str, request_id: str, data_id: str) -> bool:
    """The x-signature (ts=...,v1=...): the HMAC-SHA256 of "id:{data.id};request-id:{x-request-id};ts:{ts};",
    leaving out what is missing"""
    ts = v1 = ""
    for part in signature.split(","):
        key, _, value = part.strip().partition("=")
        if key == "ts":
            ts = value
        elif key == "v1":
            v1 = value
    if not ts or not v1:
        return False
    manifest = ""
    if data_id:
        manifest += f"id:{data_id.lower()};"
    if request_id:
        manifest += f"request-id:{request_id};"
    manifest += f"ts:{ts};"
    expected = hmac.new(secret.encode(), manifest.encode(), hashlib.sha256).hexdigest()
    return hmac.compare_digest(expected, v1.lower())


def sign(secret: str, request_id: str, data_id: str, ts: int) -> str:
    """The x-signature of signature_valid (for the tests)"""
    manifest = f"id:{data_id.lower()};request-id:{request_id};ts:{ts};"
    return f"ts={ts},v1={hmac.new(secret.encode(), manifest.encode(), hashlib.sha256).hexdigest()}"
