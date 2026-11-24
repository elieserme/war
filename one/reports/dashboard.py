"""
The dashboard (docs/04 §12.1), as the Go API's dashboard.go: the sales of the period against the
previous one, the open service orders, what is due today and overdue, the balances, the low stock
and the top products; and the sales over time. The same visibility as the screens: without
sales.view_all only the user's sales, without service_orders.view_all only their orders; titles
and balances only with their read permissions.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import date, timedelta
from decimal import Decimal

from django.db.models import Count, OuterRef, Q, Subquery, Sum, Value
from django.db.models.functions import Coalesce, TruncDate
from django.urls import path

from core import access, problems
from core.http import ok, origin_of, uuid_param
from core.json import scaled
from core.resources import View
from core.spec import parse_date
from core.text import sao_paulo_today, start_of_day
from finance.service import amount
from reports.base import SAO_PAULO, div_round
from reports.catalog import DECIMALS, minus, zero_or

OPEN_ORDERS = ("open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed")


@dataclass
class Period:
    start: date
    end: date

    def previous(self) -> Period:
        """The period of the same length right before"""
        days = (self.end - self.start).days + 1
        return Period(self.start - timedelta(days=days), self.start - timedelta(days=1))


def period_of(o, fallback: str) -> Period:
    today = sao_paulo_today()
    name = o.param("period")
    if name is None:
        name = fallback
    match name:
        case "today":
            return Period(today, today)
        case "7d":
            return Period(today - timedelta(days=6), today)
        case "30d":
            return Period(today - timedelta(days=29), today)
        case "month":
            return Period(today.replace(day=1), today)
        case "custom":
            found = {}
            for each in ("dateFrom", "dateTo"):
                found[each] = parse_date(o.param(each) or "")
                if found[each] is None:
                    raise problems.invalid(each, "Informe a data (AAAA-MM-DD).")
            start, end = found["dateFrom"], found["dateTo"]
            if end < start or (end - start).days >= 366:
                raise problems.invalid("dateTo", "Período inválido (até 366 dias).")
            return Period(start, end)
    raise problems.invalid("period", "Use today, 7d, 30d, month ou custom.")


def sales(caller, p: Period, store, model=None, prefix: str = ""):
    """The completed sales of the period: in the store; without sales.view_all, the user's"""
    from sales.models import SalesOrder

    query = (
        (model or SalesOrder)
        .objects.of(caller.company_id)
        .filter(
            **{
                prefix + "status": "completed",
                prefix + "completed_at__gte": start_of_day(p.start),
                prefix + "completed_at__lt": start_of_day(p.end + timedelta(days=1)),
            }
        )
    )
    if store is not None:
        query = query.filter(**{prefix + "store_id": store})
    if not caller.can("sales.view_all"):
        query = query.filter(**{prefix + "seller_id": caller.user_id})
    return query


def figures(caller, p: Period, store) -> tuple[int, Decimal]:
    found = sales(caller, p, store).aggregate(count=Count("id"), total=Sum("total"))
    return found["count"], Decimal(amount(found["total"]) or 0).quantize(Decimal("0.01"))


def figures_json(count: int, total: Decimal) -> dict:
    average = div_round(total, Decimal(count), 2) if count else Decimal(0)
    return {"count": count, "total": scaled(total, 2), "averageTicket": scaled(average, 2)}


def service_orders(caller, tenant: str, store):
    if not caller.can("service_orders.read"):
        return None
    from services.models import ServiceOrder

    query = ServiceOrder.objects.of(tenant).filter(status__in=OPEN_ORDERS)
    if store is not None:
        query = query.filter(store_id=store)
    if not caller.can("service_orders.view_all"):
        query = query.filter(Q(technician_id=caller.user_id) | Q(attendant_id=caller.user_id))
    counts = dict(query.values_list("status").annotate(n=Count("id")).values_list("status", "n"))
    return [{"status": s, "count": counts.get(s, 0)} for s in OPEN_ORDERS]


def due(tenant: str, kind: str) -> dict:
    """What is due today and what is overdue, of the open installments of the kind"""
    from finance.models import FinancialInstallment

    today = sao_paulo_today()
    left = minus("amount", "paid_amount")
    found = (
        FinancialInstallment.objects.of(tenant)
        .filter(title__kind=kind, status__in=("open", "partial"), due_date__lte=today)
        .aggregate(today=Sum(left, filter=Q(due_date=today)), overdue=Sum(left, filter=Q(due_date__lt=today)))
    )
    return {k: scaled(Decimal(found[k] or 0).quantize(Decimal("0.01")), 2) for k in ("today", "overdue")}


def accounts(tenant: str, store) -> list:
    from finance.models import FinancialAccount

    query = FinancialAccount.objects.of(tenant).filter(active=True)
    if store is not None:
        query = query.filter(Q(store_id=store) | Q(store_id__isnull=True))
    return [
        {"id": str(id_), "name": name, "kind": kind, "balance": scaled(balance, 2)}
        for id_, name, kind, balance in query.order_by("name").values_list("id", "name", "kind", "current_balance")
    ]


def low_stock(tenant: str, store) -> int:
    """The products whose available quantity (of the store's warehouses) is below the minimum"""
    from registers.models import Product
    from stock.models import StockBalance

    balances = StockBalance.objects.filter(tenant_id=tenant, product_id=OuterRef("id"))
    if store is not None:
        balances = balances.filter(warehouse__store_id=store)
    available = (
        balances.values("product_id").annotate(total=Sum(minus("quantity", "reserved_quantity"))).values("total")
    )
    return (
        Product.objects.of(tenant)
        .filter(active=True, controls_stock=True, kind="product", min_stock__gt=0)
        .annotate(available=zero_or(Subquery(available, output_field=DECIMALS)))
        .filter(min_stock__gt=Coalesce("available", Value(Decimal(0)), output_field=DECIMALS))
        .count()
    )


def to_review(caller, store) -> int:
    """The sales made offline that took more stock than there was, not checked yet (docs/12 §4.2)"""
    from sales.models import SalesOrder

    if not caller.can("sales.read"):
        return 0
    query = SalesOrder.objects.of(caller.company_id).filter(stock_review=True).exclude(status="cancelled")
    if store is not None:
        query = query.filter(store_id=store)
    if not caller.can("sales.view_all"):
        query = query.filter(seller_id=caller.user_id)
    return query.count()


def top(caller, p: Period, store) -> list:
    from sales.models import SalesOrderItem

    found = (
        sales(caller, p, store, SalesOrderItem, "sales_order__")
        .values("product_id", "product__sku", "product__name")
        .annotate(sold=Sum("quantity"), total=Sum(minus("total", "apportioned_discount")))
        .order_by("-total", "product__name")[:5]
    )
    return [
        {
            "productId": str(each["product_id"]),
            "sku": each["product__sku"],
            "name": each["product__name"],
            "quantity": scaled(each["sold"], 4),
            "total": scaled(each["total"], 2),
        }
        for each in found
    ]


def start(request):
    caller, tenant = access.start(request, "dashboard.read")
    return caller, tenant, uuid_param(origin_of(request), "storeId")


class Summary(View):
    def get(self, request):
        caller, tenant, store = start(request)
        current = period_of(origin_of(request), "today")
        count, total = figures(caller, current, store)
        before_count, before_total = figures(caller, current.previous(), store)
        change = None
        if before_total:
            change = scaled(div_round((total - before_total) * 100, before_total, 2), 2)
        can_titles = caller.can("financial_titles.read")
        return ok(
            {
                "dateFrom": current.start.isoformat(),
                "dateTo": current.end.isoformat(),
                "sales": {
                    "current": figures_json(count, total),
                    "previous": figures_json(before_count, before_total),
                    "totalChangePercent": change,
                },
                "serviceOrders": service_orders(caller, tenant, store),
                "receivable": due(tenant, "receivable") if can_titles else None,
                "payable": due(tenant, "payable") if can_titles else None,
                "accounts": accounts(tenant, store) if caller.can("financial_accounts.read") else None,
                "lowStock": low_stock(tenant, store),
                "salesToReview": to_review(caller, store),
                "topProducts": top(caller, current, store),
            }
        )


def bucket(day: date, by: str) -> date:
    if by == "week":
        return day - timedelta(days=day.weekday())
    if by == "month":
        return day.replace(day=1)
    return day


def following(day: date, by: str) -> date:
    if by == "week":
        return day + timedelta(days=7)
    if by == "month":
        return date(day.year + day.month // 12, day.month % 12 + 1, 1)
    return day + timedelta(days=1)


class SalesChart(View):
    def get(self, request):
        caller, tenant, store = start(request)
        o = origin_of(request)
        current = period_of(o, "30d")
        by = o.param("groupBy")
        if by is None:
            by = "day"
        if by not in ("day", "week", "month"):
            raise problems.invalid("groupBy", "Use day, week ou month.")
        # Every bucket of the period, also the ones without sales
        counts: dict[date, int] = {}
        totals: dict[date, Decimal] = {}
        day = bucket(current.start, by)
        while day <= current.end:
            counts[day], totals[day] = 0, Decimal(0)
            day = following(day, by)
        # The sales summed by day of São Paulo, then into the buckets
        found = (
            sales(caller, current, store)
            .annotate(day=TruncDate("completed_at", tzinfo=SAO_PAULO))
            .values("day")
            .annotate(n=Count("id"), total=Sum("total"))
        )
        for each in found:
            key = bucket(each["day"], by)
            if key in totals:
                counts[key] += each["n"]
                totals[key] += amount(each["total"])
        return ok(
            [{"date": key.isoformat(), "count": counts[key], "total": scaled(totals[key], 2)} for key in sorted(totals)]
        )


urlpatterns = [
    path("v1/dashboard/summary", Summary.as_view()),
    path("v1/dashboard/sales-chart", SalesChart.as_view()),
]
