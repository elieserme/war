"""
The Django admin of the platform (/django-admin/, docs/10 §3.1): the same second factor as the sign-in
of the platform (operators.auth). Its login asks for the e-mail, the password and the code of the
authenticator app; an account without the second factor turned on (it is turned on at the first
sign-in of the platform panel) does not get in. Wrong passwords and codes count towards the lock of
the account (five in a row, 15 minutes), as on POST /v1/platform/auth/signin and /verify, and a code
is taken once. A blocked account loses the admin at once.
"""

from __future__ import annotations

from django import forms
from django.contrib import admin
from django.contrib.admin.forms import AdminAuthenticationForm
from django.contrib.auth import authenticate
from django.core.exceptions import ValidationError
from django.db import transaction

MFA_REQUIRED = (
    "Ative o segundo fator no painel da plataforma (o primeiro acesso já pede) antes de entrar no Django admin."
)
INVALID_CODE = "Código inválido. Confira o horário do celular e tente o próximo."


class TOTPAdminAuthenticationForm(AdminAuthenticationForm):
    otp = forms.CharField(
        label="Código do autenticador",
        max_length=8,
        widget=forms.TextInput(attrs={"autocomplete": "one-time-code", "inputmode": "numeric"}),
    )

    def clean(self):
        from allauth.mfa.utils import decrypt

        from accounts.models import User
        from accounts.views import normalize_email
        from core.audit import now
        from operators.auth import LOCKED, check_totp, fail, mfa_enabled, totp_of

        email = self.cleaned_data.get("username")
        password = self.cleaned_data.get("password")
        code = (self.cleaned_data.get("otp") or "").replace(" ", "")
        if not email or not password or not code:
            return self.cleaned_data
        failure = None
        # The failures are committed: the error is raised after the transaction
        with transaction.atomic():
            moment = now()
            user = User.objects.select_for_update().filter(email=normalize_email(email)).first()
            if user is not None and user.locked_until is not None and user.locked_until > moment:
                raise ValidationError(LOCKED, code="locked")
            self.user_cache = authenticate(self.request, username=email, password=password)
            if self.user_cache is None:
                if user is not None:
                    fail(user, moment)
                failure = self.get_invalid_login_error()
            else:
                self.confirm_login_allowed(self.user_cache)
                totp = totp_of(user.id, lock=True)
                if not mfa_enabled(totp):
                    raise ValidationError(MFA_REQUIRED, code="mfa_required")
                step = check_totp(decrypt(totp.data["secret"]), code, moment, totp.data.get("last_step", 0))
                if step is None:
                    fail(user, moment)
                    failure = ValidationError(INVALID_CODE, code="invalid_code")
                else:
                    totp.data = totp.data | {"last_step": step}
                    totp.last_used_at = moment
                    totp.save(update_fields=["data", "last_used_at"])
                    User.objects.filter(id=user.id).update(failed_login_count=0, locked_until=None)
        if failure is not None:
            self.user_cache = None
            raise failure
        return self.cleaned_data

    def confirm_login_allowed(self, user):
        super().confirm_login_allowed(user)
        if user.blocked_at is not None:
            raise ValidationError("Esta conta está bloqueada.", code="account_blocked")


class PlatformAdminSite(admin.AdminSite):
    login_form = TOTPAdminAuthenticationForm
    login_template = "admin/operators/login.html"

    def has_permission(self, request):
        return super().has_permission(request) and request.user.blocked_at is None
