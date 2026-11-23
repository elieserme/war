"""
The subscription of a company to a plan and its invoices (docs/10 §3.3-3.4), as the Go API's
billing package.

The trial starts at the signup; the limits of the plan (users with the pending invitations, and
stores) are checked where they grow. A subscription is paid through period_end (or, never paid,
is in its trial until trial_ends_at); the invoice of the next month is made
BILLING_INVOICE_DAYS_BEFORE days before that end, due on it. A paid invoice moves the period once
its month starts. The status follows from the open invoices: none due, active (or trialing); due,
past_due; due for BILLING_GRACE_DAYS, read_only.

Locks: the subscription first (load with lock), then its invoices, everywhere.
"""

from __future__ import annotations

import calendar
import logging
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from decimal import ROUND_HALF_UP, Decimal

from django.conf import settings
from django.db import transaction
from django.db.models import Min, Q, Sum

from billing.models import CompanyCredit, Counter, Invoice, InvoiceRefund, Plan, Subscription
from core import mail, problems
from core.audit import now as clock
from core.json import instant, scaled
from finance.service import amount

log = logging.getLogger("decisao")
CENT = Decimal("0.01")
HUNDRED = Decimal(100)


def money(value) -> str:
    return scaled(Decimal(amount(value)).quantize(CENT), 2)


def round2(value: Decimal) -> Decimal:
    return value.quantize(CENT, rounding=ROUND_HALF_UP)


# ---- the plans


def plan_view(p: Plan) -> dict:
    return {
        "id": str(p.id),
        "code": p.code,
        "name": p.name,
        "description": p.description,
        "price": money(p.price),
        "maxUsers": p.max_users,
        "maxStores": p.max_stores,
        "maxFiscalDocuments": p.max_fiscal_documents,
        "active": p.active,
        "public": p.public,
        "isDefault": p.is_default,
        "sortOrder": p.sort_order,
    }


# ---- the invoices


def paid_of(inv: Invoice) -> Decimal:
    """What was paid: the amount received, or the total"""
    return amount(inv.paid_amount) if inv.paid_amount is not None else amount(inv.total)


def refundable(inv: Invoice) -> Decimal:
    if inv.status != "paid":
        return Decimal(0)
    return max(paid_of(inv) - amount(inv.refunded), Decimal(0))


def invoice_view(inv: Invoice) -> dict:
    return {
        "id": str(inv.id),
        "number": inv.number,
        "companyId": inv.company_id,
        "companyName": inv.company_name,
        "plan": {"id": str(inv.plan_id), "name": inv.plan.name},
        "periodStart": instant(inv.period_start),
        "periodEnd": instant(inv.period_end),
        "amount": money(inv.amount),
        "discount": money(inv.discount),
        "creditApplied": money(inv.credit_applied),
        "total": money(inv.total),
        "refunded": money(inv.refunded),
        "refundable": money(refundable(inv)),
        "paidAmount": money(inv.paid_amount) if inv.paid_amount is not None else None,
        "status": inv.status,
        "dueAt": instant(inv.due_at),
        "paidAt": instant(inv.paid_at) if inv.paid_at else None,
        "paymentMethod": inv.payment_method,
        "paymentId": inv.mp_payment_id,
        "note": inv.note,
        "createdAt": instant(inv.created_at),
        "nfse": invoice_nfse(inv.id),
    }


def invoice_nfse(invoice_id) -> dict | None:
    """The latest NFS-e of the invoice, issued by decisao.net (docs/11 §8)"""
    from fiscal.models import PlatformFiscalDocument

    d = PlatformFiscalDocument.objects.filter(invoice_id=invoice_id).order_by("-created_at").first()
    if d is None:
        return None
    return {"id": str(d.id), "status": d.status, "number": d.number, "environment": d.environment}


def invoices() -> object:
    return Invoice.objects.select_related("plan")


def load_invoice(id_, company: str = "", lock: bool = False) -> Invoice | None:
    query = invoices().filter(id=id_)
    if company:
        query = query.filter(company_id=company)
    if lock:
        query = query.select_for_update(of=("self",))
    return query.first()


def refunds_of(invoice_id) -> list:
    rows = InvoiceRefund.objects.filter(invoice_id=invoice_id).select_related("account").order_by("created_at", "id")
    return [
        {
            "id": str(r.id),
            "amount": money(r.amount),
            "reason": r.reason,
            "mercadoPagoRefundId": r.mp_refund_id,
            "by": r.account.name if r.account else None,
            "createdAt": instant(r.created_at),
        }
        for r in rows
    ]


def invoice_detail(inv: Invoice) -> dict:
    return invoice_view(inv) | {"refunds": refunds_of(inv.id)}


# ---- the subscription


@dataclass
class Loaded:
    """The subscription with its usage, its credit balance and the open invoice due first"""

    row: Subscription
    users: int
    stores: int
    credit: Decimal
    open: Invoice | None
    # The notas of the month (docs/11 §11.3)
    fiscal_documents: int = 0

    @property
    def company_id(self) -> str:
        return self.row.company_id

    @property
    def status(self) -> str:
        return self.row.status


def usage(company: str) -> tuple[int, int]:
    """What the limits count: the active members with the pending invitations, and the stores"""
    from accounts.models import Invitation, Membership
    from registers.models import Store

    users = Membership.objects.filter(tenant_id=company, status="active").count()
    users += Invitation.objects.filter(company_id=company, status="pending", expires_at__gt=clock()).count()
    return users, Store.objects.filter(tenant_id=company).count()


def credit(company: str) -> Decimal:
    """The balance of the credits (grants less what invoices took)"""
    total = CompanyCredit.objects.filter(company_id=company).aggregate(total=Sum("amount"))["total"]
    return amount(total)


def load(company: str, lock: bool = False) -> Loaded | None:
    """The subscription of the company (lock: for a change that depends on it), or None"""
    query = Subscription.objects.select_related("plan", "next_plan").filter(company_id=company)
    if lock:
        query = query.select_for_update(of=("self",))
    row = query.first()
    if row is None:
        return None
    users, stores = usage(company)
    first = invoices().filter(company_id=company, status="open").order_by("due_at", "number").first()
    from fiscal.limit import month_documents

    return Loaded(row, users, stores, credit(company), first, month_documents(company, clock()))


def subscription_view(s: Loaded) -> dict:
    r = s.row
    return {
        "status": r.status,
        "readOnly": r.status == "read_only",
        "plan": plan_view(r.plan),
        "nextPlan": plan_view(r.next_plan) if r.next_plan else None,
        "trialEndsAt": instant(r.trial_ends_at) if r.trial_ends_at else None,
        "periodStart": instant(r.period_start) if r.period_start else None,
        "periodEnd": instant(r.period_end) if r.period_end else None,
        "lastPaidAt": instant(r.last_paid_at) if r.last_paid_at else None,
        "usage": {"users": s.users, "stores": s.stores, "fiscalDocuments": s.fiscal_documents},
        "discountPercent": scaled(r.discount_percent, 2) if r.discount_percent is not None else None,
        "discountUntil": instant(r.discount_until) if r.discount_until else None,
        "credit": money(s.credit),
        "openInvoice": invoice_view(s.open) if s.open else None,
        "createdAt": instant(r.created_at),
    }


def start(company, moment: datetime) -> None:
    """Subscribes a new company to the default plan, in its trial; without a default, the first
    active public plan; without any plan, no subscription (no limits)"""
    plan = Plan.objects.filter(active=True, public=True).order_by("-is_default", "sort_order", "price").first()
    if plan is None:
        return
    Subscription.objects.create(
        company=company,
        plan=plan,
        status="trialing",
        trial_ends_at=moment + timedelta(days=settings.BILLING_TRIAL_DAYS),
        created_at=moment,
    )


# ---- the limits


def plan_limit(detail: str) -> problems.Problem:
    return problems.conflict("plan_limit", detail + " Troque de plano em Configurações > Assinatura.")


def plural(n: int, one: str, many: str) -> str:
    return f"1 {one}" if n == 1 else f"{n} {many}"


def fits(p: Plan, users: int, stores: int) -> None:
    if p.max_users is not None and users > p.max_users:
        raise plan_limit(
            f"O plano {p.name} permite até {plural(p.max_users, 'usuário', 'usuários')}, e a empresa tem "
            f"{users} (com os convites pendentes)."
        )
    if p.max_stores is not None and stores > p.max_stores:
        raise plan_limit(
            f"O plano {p.name} permite até {plural(p.max_stores, 'loja', 'lojas')}, e a empresa tem {stores}."
        )


def check_users(tenant: str) -> None:
    """After a change that adds a user (an invitation, its acceptance, a membership active again):
    the users fit the plan. The subscription is locked, so two in parallel count in turn."""
    s = load(tenant, lock=True)
    if s is None:
        return
    p = s.row.plan
    if p.max_users is not None and s.users > p.max_users:
        raise plan_limit(
            f"O plano {p.name} permite até {plural(p.max_users, 'usuário', 'usuários')}, "
            "contando os convites pendentes."
        )


def check_stores(tenant: str) -> None:
    """After a store is created or restored: the stores fit the plan"""
    s = load(tenant, lock=True)
    if s is None:
        return
    p = s.row.plan
    if p.max_stores is not None and s.stores > p.max_stores:
        raise plan_limit(f"O plano {p.name} permite até {plural(p.max_stores, 'loja', 'lojas')}.")


# ---- pricing and paying


def add_month(t: datetime) -> datetime:
    """The same day of the next month, or its last day (31/01 → 28/02)"""
    year, month = (t.year + 1, 1) if t.month == 12 else (t.year, t.month + 1)
    last = calendar.monthrange(year, month)[1]
    return t.replace(year=year, month=month, day=min(t.day, last))


def add_months(t: datetime, n: int) -> datetime:
    for _ in range(n):
        t = add_month(t)
    return t


def next_number() -> int:
    counter, _ = Counter.objects.select_for_update().get_or_create(name="invoice")
    counter.value += 1
    counter.save(update_fields=["value"])
    return counter.value


def price(s: Loaded, inv: Invoice, moment: datetime) -> None:
    """The amounts of an open invoice: the plan from then (the scheduled one, if any), the
    discount and the credits; a new total drops the Pix waiting for the old one. A total of zero
    is paid at once, by the credits."""
    r = s.row
    plan = r.next_plan or r.plan
    full, discount = amount(plan.price), Decimal(0)
    if r.discount_percent is not None and (r.discount_until is None or inv.period_start < r.discount_until):
        discount = round2(full * r.discount_percent / HUNDRED)
    CompanyCredit.objects.filter(invoice=inv).delete()
    balance = credit(r.company_id)
    rest, taken = full - discount, Decimal(0)
    if balance > 0:
        taken = min(balance, rest)
        CompanyCredit.objects.create(
            company_id=r.company_id, amount=-taken, invoice=inv, reason="Abatido na fatura", created_at=moment
        )
    total = rest - taken
    if amount(inv.total) != total:
        inv.pending_payment_id = None
    inv.plan = plan
    inv.amount, inv.discount, inv.credit_applied, inv.total = full, discount, taken, total
    inv.updated_at = moment
    inv.save(
        update_fields=["plan", "amount", "discount", "credit_applied", "total", "pending_payment_id", "updated_at"]
    )
    if total == 0:
        mark_paid(inv, "credit", Decimal(0), None, None, moment)


def reprice(s: Loaded, moment: datetime) -> None:
    """Prices again the open invoices of the subscription (locked), after a change of its plan,
    discount or credits"""
    for inv in invoices().filter(company_id=s.company_id, status="open").order_by("period_start"):
        price(s, inv, moment)


def mark_paid(inv: Invoice, method: str, paid: Decimal, payment: str | None, note: str | None, moment) -> None:
    """Pays the open invoice: by Mercado Pago (its payment), by hand (manual, with a note) or by the
    credits (credit, zero). The caller settles the subscription after."""
    inv.status, inv.paid_at, inv.payment_method, inv.paid_amount = "paid", moment, method, paid
    if payment is not None:
        inv.mp_payment_id = payment
    if note is not None:
        inv.note = note
    inv.pending_payment_id, inv.updated_at = None, moment
    inv.save(
        update_fields=[
            "status",
            "paid_at",
            "payment_method",
            "paid_amount",
            "mp_payment_id",
            "note",
            "pending_payment_id",
            "updated_at",
        ]
    )
    if paid > 0:
        Subscription.objects.filter(company_id=inv.company_id).update(last_paid_at=moment, updated_at=moment)
        # The NFS-e of decisao.net, pending in this transaction (docs/11 §8)
        from fiscal.platform import queue_invoice_nfse

        queue_invoice_nfse(inv, moment)
    notify(inv, "invoice_paid", 0)


def record_refund(inv: Invoice, value: Decimal, reason: str, refund: str | None, account, moment) -> None:
    """A refund of the paid invoice (the whole paid: refunded)"""
    InvoiceRefund.objects.create(
        invoice=inv, amount=value, reason=reason, mp_refund_id=refund, account_id=account, created_at=moment
    )
    inv.refunded = amount(inv.refunded) + value
    inv.status = "paid" if amount(inv.refunded) < paid_of(inv) else "refunded"
    inv.updated_at = moment
    inv.save(update_fields=["refunded", "status", "updated_at"])


def void_open(company: str, moment: datetime) -> None:
    """Cancels the open invoices, giving back their credits (the trial extended)"""
    CompanyCredit.objects.filter(invoice__company_id=company, invoice__status="open").delete()
    Invoice.objects.filter(company_id=company, status="open").update(
        status="void", pending_payment_id=None, updated_at=moment
    )


def settle(s: Loaded, moment: datetime, grace: int | None = None) -> bool:
    """Moves the period by the paid invoices whose month started, and sets the status by the open
    ones; True when the status changed"""
    if grace is None:
        grace = settings.BILLING_GRACE_DAYS
    r = s.row
    if r.status == "canceled":
        return False
    months = Invoice.objects.filter(company_id=r.company_id, status="paid", period_start__lte=moment)
    if r.period_end is not None:
        months = months.filter(period_end__gt=r.period_end)
    for m in months.order_by("period_start"):
        r.period_start, r.period_end, r.plan_id = m.period_start, m.period_end, m.plan_id
        if r.next_plan_id == m.plan_id:
            r.next_plan = None
        r.updated_at = moment
        r.save(update_fields=["period_start", "period_end", "plan", "next_plan", "updated_at"])
    due = Invoice.objects.filter(company_id=r.company_id, status="open").aggregate(due=Min("due_at"))["due"]
    status = "trialing"
    if due is not None and moment >= due + timedelta(days=grace):
        status = "read_only"
    elif due is not None and moment >= due:
        status = "past_due"
    elif r.period_end is not None:
        status = "active"
    if status == r.status:
        return False
    r.status, r.updated_at = status, moment
    r.save(update_fields=["status", "updated_at"])
    return True


def generate(s: Loaded, moment: datetime, days_before: int) -> bool:
    """The invoice of the next month when its time has come; True when made"""
    from accounts.models import Company

    r = s.row
    end = r.period_end or r.trial_ends_at
    if r.status == "canceled" or end is None or moment < end - timedelta(days=days_before):
        return False
    if Invoice.objects.filter(company_id=r.company_id, period_start=end, status__in=("open", "paid")).exists():
        return False
    company = Company.objects.get(id=r.company_id)
    inv = Invoice.objects.create(
        number=next_number(),
        company_id=r.company_id,
        company_name=company.trade_name or company.legal_name,
        plan=r.plan,
        period_start=end,
        period_end=add_month(end),
        amount=Decimal(0),
        total=Decimal(0),
        status="open",
        due_at=end,
        created_at=moment,
    )
    price(s, inv, moment)
    if inv.status == "open":
        notify(inv, "invoice_created", 0)
    return True


def reminders(company: str, moment: datetime, grace: int) -> None:
    """The e-mails of the open invoices: due tomorrow, overdue, read only"""
    for inv in invoices().filter(company_id=company, status="open"):
        due = inv.due_at
        if inv.read_only_sent_at is None and moment >= due + timedelta(days=grace):
            template, level = "subscription_read_only", 3
        elif inv.overdue_sent_at is None and due <= moment < due + timedelta(days=grace):
            template, level = "invoice_overdue", 2
        elif inv.due_soon_sent_at is None and due - timedelta(hours=24) <= moment < due:
            template, level = "invoice_due_soon", 1
        else:
            continue
        # The later e-mails stand for the earlier ones not sent (a job that did not run)
        inv.due_soon_sent_at = inv.due_soon_sent_at or moment
        if level >= 2:
            inv.overdue_sent_at = inv.overdue_sent_at or moment
        if level >= 3:
            inv.read_only_sent_at = inv.read_only_sent_at or moment
        inv.save(update_fields=["due_soon_sent_at", "overdue_sent_at", "read_only_sent_at"])
        notify(inv, template, grace)


BRT = timezone(timedelta(hours=-3))


def day(t: datetime) -> str:
    return t.astimezone(BRT).strftime("%d/%m/%Y")


def brl(value: Decimal) -> str:
    """R$ 1.234,56"""
    text = f"{abs(value):,.2f}".replace(",", "_").replace(".", ",").replace("_", ".")
    return ("-" if value < 0 else "") + "R$ " + text


def notify(inv: Invoice, template: str, grace: int) -> None:
    """E-mails the active owners of the company about the invoice"""
    from accounts import catalog
    from accounts.models import Membership

    owners = (
        Membership.objects.filter(
            tenant_id=inv.company_id, status="active", roles__code=catalog.OWNER, user__blocked_at__isnull=True
        )
        .select_related("user")
        .order_by("user__email")
        .distinct()
    )
    total = paid_of(inv) if template == "invoice_paid" else amount(inv.total)
    plan = Plan.objects.filter(id=inv.plan_id).values_list("name", flat=True).first() or ""
    for m in owners:
        mail.enqueue(
            m.user.email,
            template,
            {
                "name": m.user.name,
                "company": inv.company_name,
                "number": str(inv.number),
                "total": brl(total),
                "plan": plan,
                "period": day(inv.period_start) + " a " + day(inv.period_end),
                "dueOn": day(inv.due_at),
                "readOnlyOn": day(inv.due_at + timedelta(days=grace)),
                "link": settings.WEB_URL + "/settings/billing",
            },
        )


# ---- the job


def cycle(company: str, moment: datetime | None = None) -> tuple[bool, bool]:
    """The job for one company (the tests run it with their own clock): the invoice made, the
    status changed"""
    moment = moment or clock()
    with transaction.atomic():
        s = load(company, lock=True)
        if s is None:
            return False, False
        made = generate(s, moment, settings.BILLING_INVOICE_DAYS_BEFORE)
        changed = settle(s, moment)
        reminders(company, moment, settings.BILLING_GRACE_DAYS)
    return made, changed


def run(moment: datetime | None = None) -> tuple[int, int]:
    """The job of the invoices (hourly): for each subscription, the invoice of the next month, the
    period, the status and the reminders. The invoices made and the statuses changed."""
    made = changed = 0
    companies = Subscription.objects.filter(~Q(status="canceled")).order_by("company_id")
    for company in companies.values_list("company_id", flat=True):
        try:
            m, c = cycle(company, moment)
        except Exception:
            log.warning("Billing company=%s", company, exc_info=True)
            continue
        made += m
        changed += c
    return made, changed
