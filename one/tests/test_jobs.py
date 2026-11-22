"""
The hourly jobs (celery-beat): the retention of inactive companies, the expiry of the quotes and
the cleanup of the sessions, ported from the Go API's tenancy_test.go
"""

from datetime import UTC, date, datetime, timedelta

from django.conf import settings
from django.core.files.base import ContentFile
from django.core.files.storage import default_storage

from accounts import tasks
from accounts.models import Company, CompanyDeletion, Invitation, Membership, RefreshToken, User
from accounts.retention import delete_company, retain
from billing.models import Subscription
from core.audit import now
from core.ids import new_id
from tests.conftest import PASSWORD, mails


def idle(company: str, days: int) -> None:
    Company.objects.filter(id=company).update(last_access_at=now() - timedelta(days=days))


def warnings(company: str) -> int:
    return Company.objects.get(id=company).inactivity_warnings


def kept(company: str) -> bool:
    return Company.objects.filter(id=company).exists()


def run(api, moment: datetime) -> tuple[int, int]:
    with api.capture(execute=True):
        return retain(moment)


def quote(company: str, number: int, valid_until: date):
    from registers.models import Store, Warehouse
    from sales.models import SalesOrder

    store = Store.objects.filter(tenant_id=company).order_by("id").first()
    warehouse = Warehouse.objects.filter(tenant_id=company, store=store).first()
    return SalesOrder.objects.create(
        tenant_id=company,
        id=new_id(),
        number=number,
        code=f"PV-{number:06d}",
        status="quote",
        store=store,
        warehouse=warehouse,
        issue_date=date(2026, 1, 1),
        valid_until=valid_until,
    )


def test_an_inactive_company_is_warned_twice_then_deleted(committed_api):
    """On committed transactions: the foreign keys are checked at the commit of the deletion"""
    api = committed_api
    c = api.signup("Loja Parada")
    api.create(c, "/v1/colors", {"name": "Azul"})
    quote(c.company_id, 1, date(2999, 1, 1))
    default_storage.save(f"{c.company_id}/products/x.png", ContentFile(b"x"))
    idle(c.company_id, 77)
    moment = now()
    # Day 77: the first warning, to the owner
    run(api, moment)
    assert (warnings(c.company_id), mails(c.email, "company_inactive")) == (1, 1)
    # The same day again: nothing new
    run(api, moment)
    assert (warnings(c.company_id), mails(c.email, "company_inactive")) == (1, 1)
    # A week later: the second warning; never deleted before it
    later = moment + timedelta(days=7)
    run(api, later)
    assert (warnings(c.company_id), mails(c.email, "company_inactive")) == (2, 2)
    assert kept(c.company_id)
    # Day 91: deleted, its rows, memberships, sessions, files and all; the user stays
    _, deleted = run(api, later + timedelta(days=7))
    assert deleted >= 1
    assert not kept(c.company_id)
    assert not Membership.objects.filter(tenant_id=c.company_id).exists()
    assert not RefreshToken.objects.filter(company_id=c.company_id).exists()
    assert not Subscription.objects.filter(company_id=c.company_id).exists()
    assert User.objects.filter(email=c.email.lower()).exists()
    deletion = CompanyDeletion.objects.get(company_id=c.company_id)
    assert (deletion.users_left, deletion.files_deleted) == (1, 1)
    assert not default_storage.exists(f"{c.company_id}/products/x.png")
    # Its token no longer opens anything
    api.get("/v1/units", c).problem(403, "membership_inactive")
    api.post("/v1/auth/signin", {"email": c.email, "password": PASSWORD}).problem(403, "membership_inactive")


def test_a_signin_cancels_the_countdown(api):
    c = api.signup("Loja Voltou")
    idle(c.company_id, 84)
    moment = now()
    run(api, moment)
    assert warnings(c.company_id) == 1
    api.signin(c.email, PASSWORD)
    assert warnings(c.company_id) == 0
    # Even two weeks later (well within 90 days of the signin) nothing happens
    run(api, moment + timedelta(days=14))
    assert warnings(c.company_id) == 0
    assert kept(c.company_id)


def test_a_refresh_counts_as_an_access(api):
    c = api.signup("Loja Renovada")
    idle(c.company_id, 80)
    api.post("/v1/auth/refresh", {"refreshToken": c.refresh}).expect(200)
    assert now() - Company.objects.get(id=c.company_id).last_access_at < timedelta(minutes=1)


def test_a_warned_company_without_the_second_warning_is_kept(api):
    c = api.signup("Loja Atrasada")
    # The job was down: the company is past 90 days with one warning only
    idle(c.company_id, 120)
    moment = now()
    run(api, moment)
    run(api, moment + timedelta(hours=1))
    assert warnings(c.company_id) == 1
    assert kept(c.company_id)
    # The second warning a week after the first, the deletion a week after that
    run(api, moment + timedelta(days=7))
    assert warnings(c.company_id) == 2
    assert kept(c.company_id)
    run(api, moment + timedelta(days=14))
    assert not kept(c.company_id)


def test_a_company_that_pays_is_kept_without_accesses(api):
    c = api.signup("Loja Pagante")
    idle(c.company_id, 120)
    Subscription.objects.filter(company_id=c.company_id).update(
        status="active", last_paid_at=now() - timedelta(days=30)
    )
    moment = now()
    for at in (moment, moment + timedelta(days=7), moment + timedelta(days=14)):
        run(api, at)
    assert warnings(c.company_id) == 0
    assert kept(c.company_id)
    # Nor by a call straight to the deletion
    Company.objects.filter(id=c.company_id).update(inactivity_warnings=2)
    assert not delete_company(c.company_id, moment + timedelta(days=30))
    assert kept(c.company_id)


def test_quotes_past_their_validity_expire(api):
    from sales.models import SalesOrder
    from sales.tasks import expire_quotes

    companies = []
    for name in ("Loja Orçamento A", "Loja Orçamento B"):
        c = api.signup(name)
        quote(c.company_id, 1, date(2026, 1, 16))
        quote(c.company_id, 2, date(2999, 1, 1))
        companies.append(c.company_id)
    assert expire_quotes() >= 2
    for company in companies:
        assert SalesOrder.objects.filter(tenant_id=company, status="expired").count() == 1
        assert SalesOrder.objects.filter(tenant_id=company, status="quote").count() == 1


def test_the_cleanup_removes_what_expired(api):
    c = api.signup("Loja Limpa")
    old = datetime.now(UTC) - timedelta(days=8)
    RefreshToken.objects.filter(company_id=c.company_id).update(expires_at=old)
    api.post("/v1/users/invitations", {"email": "velho@e2e.test", "roleIds": [api.role_id(c, "seller")]}, c).expect(201)
    Invitation.objects.filter(company_id=c.company_id).update(expires_at=old)
    assert tasks.cleanup() >= 2
    assert not RefreshToken.objects.filter(company_id=c.company_id).exists()
    assert not Invitation.objects.filter(company_id=c.company_id).exists()


def test_the_jobs_are_scheduled():
    tasks_of = {entry["task"] for entry in settings.CELERY_BEAT_SCHEDULE.values()}
    assert tasks_of == {
        "accounts.tasks.cleanup",
        "accounts.tasks.retain",
        "sales.tasks.expire_quotes",
        "billing.tasks.run_billing",
        "fiscal.tasks.warn_certificates",
        "fiscal.tasks.poll_documents",
    }
    from config.celery import app

    app.loader.import_default_modules()
    assert tasks_of <= set(app.tasks)
