-- Users, companies, sessions and password resets: the global tables of the authentication

-- name: UserByID :one
select id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id, failed_login_count, locked_until,
  (totp_enabled_at is not null)::boolean as mfa_enabled
from custom_user where id = $1;

-- name: UserByIDForUpdate :one
select id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id, failed_login_count, locked_until,
  (totp_enabled_at is not null)::boolean as mfa_enabled
from custom_user where id = $1 for update;

-- name: UserByEmail :one
select id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id, failed_login_count, locked_until
from custom_user where email = $1;

-- name: UserExistsByEmail :one
select exists (select 1 from custom_user where email = $1);

-- name: CompanyByID :one
select id, legal_name, trade_name, status, logo_path from company where id = $1;

-- name: CompanyExists :one
select exists (select 1 from company where id = $1);

-- Active memberships of active companies, by trade name
-- name: ActiveCompanies :many
select c.id, c.trade_name, uc.roles from user_company uc join company c on c.id = uc.company_id
where uc.user_id = $1 and uc.status = 'active' and c.status = 'active' order by c.trade_name, c.id;

-- name: ActiveMembership :one
select membership_id from user_company where user_id = $1 and company_id = $2 and status = 'active';

-- name: InsertCompany :exec
insert into company (id, created_at, updated_at, legal_name, trade_name, tax_regime, state_registration, email, phone,
    zip_code, street, number, complement, district, city, city_ibge_code, state, terms_version,
    last_access_at)
values (@id, @now, @now, @legal_name, @trade_name, @tax_regime, @state_registration, @email, @phone, @zip_code, @street,
    @number, @complement, @district, @city, @city_ibge_code, @state, @terms_version, @now);

-- name: InsertUser :exec
insert into custom_user (id, created_at, updated_at, name, email, password_hash, phone, terms_accepted_at)
values (@id, @now, @now, @name, @email, @password_hash, @phone, sqlc.narg(terms_accepted_at));

-- name: InsertRefreshToken :exec
insert into refresh_token (id, user_id, company_id, family_id, token_hash, expires_at, user_agent, ip, created_at)
values ($1, $2, $3, $4, $5, $6, $7, $8, $9);

-- name: SetLastTenant :exec
update custom_user set last_tenant_id = $1 where id = $2;

-- A user got tokens for the company: it is in use, so its inactivity warnings start over
-- name: TouchCompany :exec
update company set last_access_at = @now, inactivity_warnings = 0 where id = @id;

-- name: RecordFailedLogin :exec
update custom_user set failed_login_count = $1, locked_until = $2 where id = $3;

-- name: RecordLogin :exec
update custom_user set password_hash = $1, failed_login_count = 0, locked_until = null, last_login_at = $2 where id = $3;

-- name: RefreshByHash :one
select id, user_id, company_id, family_id, expires_at, revoked_at from refresh_token where token_hash = $1 for update;

-- name: RevokeRefreshToken :exec
update refresh_token set revoked_at = now() where id = $1;

-- name: SetReplacedBy :exec
update refresh_token set replaced_by = $1 where id = $2;

-- name: RevokeFamily :exec
update refresh_token set revoked_at = now() where family_id = $1 and revoked_at is null;

-- Every session of the user, but the one kept
-- name: RevokeUser :exec
update refresh_token set revoked_at = now() where user_id = @user_id and revoked_at is null
    and family_id is distinct from sqlc.narg(kept_family);

-- name: RefreshOwner :one
select user_id, family_id from refresh_token where token_hash = $1;

-- name: Sessions :many
select t.family_id, t.company_id, c.trade_name,
    (select min(s.created_at) from refresh_token s where s.user_id = t.user_id and s.family_id = t.family_id)::timestamptz as started_at,
    t.created_at, t.expires_at, t.user_agent, t.ip
from refresh_token t left join company c on c.id = t.company_id
where t.user_id = $1 and t.revoked_at is null and t.expires_at > now() order by t.created_at desc;

-- name: LiveSession :one
select exists (select 1 from refresh_token where user_id = $1 and family_id = $2 and revoked_at is null);

-- name: ChangePassword :exec
update custom_user set password_hash = $1, password_changed_at = now(), updated_at = now() where id = $2;

-- name: ResetPassword :exec
update custom_user set password_hash = $1, password_changed_at = now(), failed_login_count = 0, locked_until = null,
    updated_at = now() where id = $2;

-- name: InsertPasswordReset :exec
insert into password_reset_token (id, user_id, token_hash, expires_at, ip, created_at) values ($1, $2, $3, $4, $5, $6);

-- name: PasswordResetByHash :one
select id, user_id from password_reset_token where token_hash = $1 and used_at is null and expires_at > now() for update;

-- name: UsePasswordReset :exec
update password_reset_token set used_at = now() where id = $1;

-- name: UpdateMe :exec
update custom_user set name = @name, phone = sqlc.narg(phone), locale = coalesce(sqlc.narg(locale), locale), updated_at = now()
where id = @id;

-- name: AvatarForUpdate :one
select avatar_path from custom_user where id = $1 for update;

-- name: SetAvatar :exec
update custom_user set avatar_path = $1, updated_at = now() where id = $2;

-- name: LogoForUpdate :one
select logo_path from company where id = $1 for update;

-- name: SetLogo :exec
update company set logo_path = $1, updated_at = now() where id = $2;

-- name: PendingInvitation :one
select id, company_id, email, role_ids, store_ids, expires_at from invitation
where token_hash = $1 and status = 'pending' and expires_at > now();

-- name: UserInCompany :one
select exists (select 1 from user_company where user_id = $1 and company_id = $2);

-- name: InvitationStatusForUpdate :one
select status from invitation where id = $1 for update;

-- name: AcceptInvitation :exec
update invitation set status = 'accepted', accepted_at = $1, accepted_user_id = $2 where id = $3;

-- name: CompanyDetail :one
select id, legal_name, trade_name, tax_regime, state_registration, email, phone, zip_code, street,
  number, complement, district, city, city_ibge_code, state, municipal_registration, logo_path, created_at,
  cnae, website
from company where id = $1;

-- name: UpdateCompany :exec
update company set legal_name = @legal_name, trade_name = @trade_name, tax_regime = @tax_regime,
  state_registration = @state_registration, email = @email, phone = @phone, zip_code = @zip_code,
  street = @street, number = @number, complement = @complement, district = @district, city = @city,
  city_ibge_code = @city_ibge_code, state = @state, municipal_registration = @municipal_registration,
  cnae = @cnae, website = @website, updated_at = @now, updated_by = @updated_by
where id = @id;
