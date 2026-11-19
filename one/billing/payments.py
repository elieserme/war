"""
A payment of Mercado Pago brought to its invoice (the external reference): approved pays the open
invoice and settles the subscription; refunded or charged back (the panel of Mercado Pago, a
dispute) refunds what was left of a paid one. An approved payment of an invoice no longer open (a
second Pix, a payment of a voided invoice) is refunded whole at Mercado Pago: the company is never
charged twice.
"""

from __future__ import annotations

from decimal import Decimal

from django.db import transaction

from billing import mercadopago, service
from core.audit import now
from core.ids import parse_uuid


def sync(p: dict) -> tuple[object | None, str]:
    """The invoice as it is now, and a note of what was done with the payment"""
    id_ = parse_uuid(p.get("external_reference"))
    if id_ is None:
        return None, "external_reference is not an invoice"
    found = service.load_invoice(id_)
    if found is None:
        return None, "invoice not found"
    payment = mercadopago.payment_id(p)
    status = p.get("status")
    duplicate = False
    with transaction.atomic():
        moment = now()
        # The subscription first, then the invoice
        s = service.load(found.company_id, lock=True)
        inv = service.load_invoice(id_, lock=True)
        if status == "approved":
            if inv.status == "open":
                paid = Decimal(str(p.get("transaction_amount") or 0))
                service.mark_paid(inv, mercadopago.method(p), paid, payment, None, moment)
                if s is not None:
                    service.settle(s, moment)
            elif inv.mp_payment_id != payment:
                duplicate = True
        elif status in ("refunded", "charged_back"):
            left = service.refundable(inv)
            if inv.status == "paid" and inv.mp_payment_id == payment and left > 0:
                reason = "Estornado no Mercado Pago"
                if status == "charged_back":
                    reason = "Contestação do pagamento (chargeback)"
                service.record_refund(inv, left, reason, None, None, moment)
        inv = service.load_invoice(id_)
    note = ""
    if duplicate:
        note = f"payment {payment} approved for invoice {inv.number}, which is {inv.status}: refunded"
        mp = mercadopago.client()
        if mp is None:
            raise RuntimeError(f"payment {payment} to refund, without Mercado Pago")
        mp.refund_payment(payment, None, "duplicate-" + payment)
    return inv, note
