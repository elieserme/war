"""
The accounts (docs/02 §5, §6): the company (its id is the CNPJ), the user (global, one e-mail),
the roles of a company (each a Django Group with Django Permissions), the membership of a user
in a company with its roles and stores, the sessions (refresh tokens) and the invitations.
"""

from django.contrib.auth.base_user import AbstractBaseUser, BaseUserManager
from django.contrib.auth.models import Group, PermissionsMixin
from django.contrib.postgres.fields import ArrayField
from django.db import models

from accounts import catalog
from core.ids import new_id
from core.models import TenantModel


class Catalog(models.Model):
    """No table: the content type of the permissions of the catalog"""

    class Meta:
        managed = False
        default_permissions = ()
        permissions = [(code, description) for code, _, description in catalog.PERMISSIONS]

    def __str__(self):
        return "catalog"


class Company(models.Model):
    id = models.CharField(primary_key=True, max_length=14)
    created_at = models.DateTimeField(null=True, blank=True)
    created_by = models.UUIDField(null=True, blank=True)
    updated_at = models.DateTimeField(null=True, blank=True)
    updated_by = models.UUIDField(null=True, blank=True)
    legal_name = models.CharField(max_length=255)
    trade_name = models.CharField(max_length=255)
    tax_regime = models.CharField(max_length=30, default="simples_nacional")
    state_registration = models.CharField(max_length=255, null=True, blank=True)
    email = models.CharField(max_length=255, null=True, blank=True)
    phone = models.CharField(max_length=30, null=True, blank=True)
    zip_code = models.CharField(max_length=8, null=True, blank=True)
    street = models.CharField(max_length=255, null=True, blank=True)
    number = models.CharField(max_length=255, null=True, blank=True)
    complement = models.CharField(max_length=255, null=True, blank=True)
    district = models.CharField(max_length=255, null=True, blank=True)
    city = models.CharField(max_length=255, null=True, blank=True)
    city_ibge_code = models.CharField(max_length=7, null=True, blank=True)
    state = models.CharField(max_length=2, null=True, blank=True)
    # active, suspended (blocked by the platform), cancelled
    status = models.CharField(max_length=20, default="active")
    terms_version = models.CharField(max_length=20, null=True, blank=True)
    logo_path = models.CharField(max_length=500, null=True, blank=True)
    last_access_at = models.DateTimeField(null=True, blank=True)
    inactivity_warnings = models.SmallIntegerField(default=0)
    inactivity_warned_at = models.DateTimeField(null=True, blank=True)
    blocked_reason = models.CharField(max_length=500, null=True, blank=True)
    blocked_at = models.DateTimeField(null=True, blank=True)
    # The inscrição municipal, of the NFS-e (docs/11 §3)
    municipal_registration = models.CharField(max_length=50, null=True, blank=True)

    class Meta:
        verbose_name_plural = "companies"

    def __str__(self):
        return f"{self.trade_name} ({self.id})"


class UserManager(BaseUserManager):
    def create_user(self, email, password=None, **fields):
        user = self.model(email=self.normalize_email(email).lower(), **fields)
        user.set_password(password)
        user.save(using=self._db)
        return user

    def create_superuser(self, email, password=None, **fields):
        fields.setdefault("is_staff", True)
        fields.setdefault("is_superuser", True)
        fields.setdefault("name", email)
        return self.create_user(email, password, **fields)


class User(AbstractBaseUser, PermissionsMixin):
    """
    A person: one e-mail, one password, members of companies. is_staff marks the operators of
    the platform (with the platform roles as groups and TOTP by allauth.mfa).
    """

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    name = models.CharField(max_length=255)
    email = models.CharField(max_length=255, unique=True)
    phone = models.CharField(max_length=30, null=True, blank=True)
    locale = models.CharField(max_length=10, default="pt-BR")
    terms_accepted_at = models.DateTimeField(null=True, blank=True)
    password_changed_at = models.DateTimeField(null=True, blank=True)
    avatar_path = models.CharField(max_length=500, null=True, blank=True)
    last_tenant = models.ForeignKey(Company, models.SET_NULL, null=True, blank=True, related_name="+")
    failed_login_count = models.IntegerField(default=0)
    locked_until = models.DateTimeField(null=True, blank=True)
    created_at = models.DateTimeField(null=True, blank=True)
    created_by = models.UUIDField(null=True, blank=True)
    updated_at = models.DateTimeField(null=True, blank=True)
    updated_by = models.UUIDField(null=True, blank=True)
    blocked_at = models.DateTimeField(null=True, blank=True)
    blocked_reason = models.CharField(max_length=500, null=True, blank=True)
    is_active = models.BooleanField(default=True)
    is_staff = models.BooleanField(default=False)

    objects = UserManager()

    USERNAME_FIELD = "email"
    EMAIL_FIELD = "email"
    REQUIRED_FIELDS = ["name"]

    def __str__(self):
        return self.email


class Role(TenantModel):
    """A role of a company: its permissions are those of its Group"""

    group = models.OneToOneField(Group, models.CASCADE, related_name="role")
    code = models.CharField(max_length=50)
    name = models.CharField(max_length=255)
    description = models.CharField(max_length=1000, null=True, blank=True)
    is_system = models.BooleanField(default=False)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "code"], name="uq_role_code")]

    def __str__(self):
        return f"{self.name} ({self.tenant_id})"


class Membership(TenantModel):
    """A user in a company: active or inactive, the roles and the stores they work in"""

    user = models.ForeignKey(User, models.CASCADE, related_name="memberships")
    status = models.CharField(max_length=20, default="active")
    is_owner = models.BooleanField(default=False)
    job_title = models.CharField(max_length=255, null=True, blank=True)
    commission_percent = models.DecimalField(max_digits=7, decimal_places=4, default=0)
    default_store = models.ForeignKey(
        "registers.Store", models.SET_NULL, null=True, blank=True, related_name="+", db_constraint=True
    )
    joined_at = models.DateTimeField()
    roles = models.ManyToManyField(Role, through="MembershipRole", related_name="memberships", blank=True)
    stores = models.ManyToManyField(
        "registers.Store", through="MembershipStore", related_name="memberships", blank=True
    )

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "user"], name="uq_membership_user")]


class MembershipRole(models.Model):
    """A role of a membership: a role in use cannot be deleted (409)"""

    membership = models.ForeignKey(Membership, models.CASCADE)
    role = models.ForeignKey(Role, models.PROTECT)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["membership", "role"], name="uq_membership_role")]

    def __str__(self):
        return f"{self.membership_id} {self.role_id}"


class MembershipStore(models.Model):
    """A store a membership operates: a store in use cannot be deleted (409)"""

    membership = models.ForeignKey(Membership, models.CASCADE)
    store = models.ForeignKey("registers.Store", models.PROTECT)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["membership", "store"], name="uq_membership_store")]

    def __str__(self):
        return f"{self.membership_id} {self.store_id}"


class RefreshToken(models.Model):
    """One link of a session (family): used once, it is revoked and replaced by the next"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    user = models.ForeignKey(User, models.CASCADE, related_name="+")
    company = models.ForeignKey(Company, models.CASCADE, related_name="+")
    family_id = models.UUIDField(db_index=True)
    token_hash = models.CharField(max_length=64, unique=True)
    expires_at = models.DateTimeField()
    revoked_at = models.DateTimeField(null=True, blank=True)
    replaced_by = models.UUIDField(null=True, blank=True)
    user_agent = models.CharField(max_length=500, null=True, blank=True)
    ip = models.CharField(max_length=45, null=True, blank=True)
    created_at = models.DateTimeField()

    class Meta:
        indexes = [models.Index(fields=["user", "revoked_at"], name="ix_refresh_token_user")]

    def __str__(self):
        return f"{self.user_id} {self.family_id}"


class Invitation(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    company = models.ForeignKey(Company, models.CASCADE, related_name="+")
    email = models.CharField(max_length=255)
    name = models.CharField(max_length=255, null=True, blank=True)
    role_ids = ArrayField(models.UUIDField(), default=list)
    store_ids = ArrayField(models.UUIDField(), default=list)
    token_hash = models.CharField(max_length=64, unique=True)
    # pending, accepted, revoked
    status = models.CharField(max_length=20, default="pending")
    expires_at = models.DateTimeField()
    accepted_at = models.DateTimeField(null=True, blank=True)
    accepted_user_id = models.UUIDField(null=True, blank=True)
    created_at = models.DateTimeField()
    created_by = models.UUIDField(null=True, blank=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(
                fields=["company", "email"], condition=models.Q(status="pending"), name="uq_invitation_pending_email"
            )
        ]

    def __str__(self):
        return self.email


class CompanyDeletion(models.Model):
    """The record of a company deleted by the retention (its rows went with it)"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    company_id = models.CharField(max_length=14)
    trade_name = models.CharField(max_length=255)
    last_access_at = models.DateTimeField(null=True, blank=True)
    deleted_at = models.DateTimeField()
    users_left = models.IntegerField(default=0)
    files_deleted = models.IntegerField(default=0)

    def __str__(self):
        return f"{self.company_id} {self.deleted_at}"
