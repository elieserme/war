"""
The company of the token (docs/04 §3): its registration, read with company.read and edited with
company.update; the CNPJ is the tenant and never changes here. The logo of the company and the
avatar of the user are images (core.images).
"""

from accounts.models import Company, User
from accounts.views import TAX_REGIMES, company_view, me_response
from core import access, images, problems
from core.audit import now
from core.http import body_of, no_content, ok, required, text_of
from core.resources import View
from core.spec import EMAIL, NOT_BLANK, Errors, check, max_len
from fiscal.models import FiscalSettings

ADDRESS = {
    "zipCode": 8,
    "street": 255,
    "number": 255,
    "complement": 255,
    "district": 255,
    "city": 255,
    "cityIbgeCode": 7,
    "state": 2,
}


def detail_view(c: Company) -> dict:
    return {
        "id": c.id,
        "cnpj": c.id,
        "legalName": c.legal_name,
        "tradeName": c.trade_name,
        "taxRegime": c.tax_regime,
        "stateRegistration": c.state_registration,
        "municipalRegistration": c.municipal_registration,
        "email": c.email,
        "phone": c.phone,
        "zipCode": c.zip_code,
        "street": c.street,
        "number": c.number,
        "complement": c.complement,
        "district": c.district,
        "city": c.city,
        "cityIbgeCode": c.city_ibge_code,
        "state": c.state,
        "logoUrl": images.url(c.logo_path),
        "logoThumbUrl": images.thumbnail_url(c.logo_path),
        "createdAt": c.created_at,
    }


def detail(tenant: str):
    company = Company.objects.filter(id=tenant).first()
    if company is None:
        raise problems.not_found()
    return ok(detail_view(company))


def trimmed(value: str | None) -> str | None:
    if value is None:
        return None
    value = value.strip()
    return value or None


class CurrentCompany(View):
    def get(self, request):
        _, tenant = access.start(request, "company.read")
        return detail(tenant)

    def put(self, request):
        """The whole registration (a field left out is emptied), answered as GET answers it"""
        caller = access.authenticate(request)
        body = required(body_of(request))
        names = (
            "legalName",
            "tradeName",
            "taxRegime",
            "stateRegistration",
            "municipalRegistration",
            "email",
            "phone",
            *ADDRESS,
        )
        r = {name: text_of(body, name) for name in names}
        tenant = caller.allow("company.update")
        email = trimmed(r["email"])
        if email is not None:
            email = email.lower()
        e = Errors()
        check(e, "legalName", r["legalName"], [NOT_BLANK, max_len(255)])
        check(e, "tradeName", r["tradeName"], [NOT_BLANK, max_len(255)])
        check(e, "stateRegistration", r["stateRegistration"], [max_len(255)])
        check(e, "municipalRegistration", r["municipalRegistration"], [max_len(50)])
        check(e, "email", email, [EMAIL, max_len(255)])
        check(e, "phone", r["phone"], [max_len(30)])
        for name, size in ADDRESS.items():
            check(e, name, r[name], [max_len(size)])
        tax_regime = r["taxRegime"] or "simples_nacional"
        if tax_regime not in TAX_REGIMES:
            e.add("taxRegime", "Regime tributário inválido.")
        e.check()
        state = trimmed(r["state"])
        Company.objects.filter(id=tenant).update(
            updated_at=now(),
            updated_by=caller.user_id,
            legal_name=r["legalName"].strip(),
            trade_name=r["tradeName"].strip(),
            tax_regime=tax_regime,
            state_registration=trimmed(r["stateRegistration"]),
            municipal_registration=trimmed(r["municipalRegistration"]),
            email=email,
            phone=trimmed(r["phone"]),
            zip_code=trimmed(r["zipCode"]),
            street=trimmed(r["street"]),
            number=trimmed(r["number"]),
            complement=trimmed(r["complement"]),
            district=trimmed(r["district"]),
            city=trimmed(r["city"]),
            city_ibge_code=trimmed(r["cityIbgeCode"]),
            state=state.upper() if state else None,
        )
        # The ACBr API has the company as it was: the next fiscal write sends it again (docs/11 §3)
        FiscalSettings.objects.filter(tenant_id=tenant).update(acbr_synced_at=None)
        return detail(tenant)


def replace_logo(company: str, data: bytes | None) -> None:
    def swap(key):
        row = Company.objects.select_for_update().get(id=company)
        previous = row.logo_path
        Company.objects.filter(id=company).update(logo_path=key)
        return previous

    images.replace(f"{company}/company/logo", data, swap)


def replace_avatar(user_id, data: bytes | None) -> None:
    """The avatar is in users/{userId}/avatar: the user is global, without a company prefix"""

    def swap(key):
        row = User.objects.select_for_update().get(id=user_id)
        previous = row.avatar_path
        User.objects.filter(id=user_id).update(avatar_path=key)
        return previous

    images.replace(f"users/{user_id}/avatar", data, swap)


class Logo(View):
    def put(self, request):
        caller = access.authenticate(request)
        data = images.uploaded_file(request)
        caller.require("company.update")
        images.check_size(len(data))
        company = caller.company()
        replace_logo(company, data)
        return ok(company_view(Company.objects.get(id=company)))

    def delete(self, request):
        _, company = access.start(request, "company.update")
        replace_logo(company, None)
        return no_content()


class Avatar(View):
    def put(self, request):
        caller = access.authenticate(request)
        data = images.uploaded_file(request)
        images.check_size(len(data))
        replace_avatar(caller.user_id, data)
        return ok(me_response(caller))

    def delete(self, request):
        caller = access.authenticate(request)
        replace_avatar(caller.user_id, None)
        return no_content()
