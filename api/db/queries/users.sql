-- The memberships of a company (by tenant_id), their global index and the invitations

-- name: MembershipByID :one
select id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
from membership where tenant_id = @tenant_id and id = @id;

-- name: MembershipByIDForUpdate :one
select id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
from membership where tenant_id = @tenant_id and id = @id for update;

-- name: MembershipPage :many
select id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
from membership where tenant_id = @tenant_id order by joined_at, id offset @page_offset limit @page_limit;

-- name: MembershipCount :one
select count(*) from membership where tenant_id = @tenant_id;

-- name: MembershipRoles :many
select mr.membership_id, r.id, r.code, r.name from membership_role mr join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id
where mr.tenant_id = @tenant_id and mr.membership_id = any(@ids::uuid[]) order by r.code;

-- name: MembershipStores :many
select membership_id, store_id from membership_store where tenant_id = @tenant_id and membership_id = any(@ids::uuid[]) order by store_id;

-- name: RolesByIDs :many
select id, code, name from role where tenant_id = @tenant_id and id = any(@ids::uuid[]) order by code;

-- name: StoresByIDs :many
select id from store where tenant_id = @tenant_id and id = any(@ids::uuid[]) order by id;

-- name: UsersByIDs :many
select id, name, email, (totp_enabled_at is not null)::boolean as mfa_enabled,
  (social_login_disabled_at is null)::boolean as social_login_enabled,
  array(select i.provider::text from user_identity i where i.user_id = custom_user.id
    order by array_position(array['google', 'apple']::text[], i.provider::text))::text[] as social_providers
from custom_user where id = any(@ids::uuid[]);

-- name: InsertMembership :exec
insert into membership (tenant_id, id, created_at, created_by, updated_at, updated_by, user_id, status, is_owner, job_title,
    commission_percent, default_store_id, joined_at)
values (@tenant_id, @id, @now, @actor, @now, @actor, @user_id, @status, @is_owner, @job_title, @commission_percent,
    @default_store_id, @joined_at);

-- name: InsertMembershipRoles :exec
insert into membership_role (tenant_id, membership_id, role_id) select @tenant_id, @membership_id, unnest(@role_ids::uuid[]);

-- name: InsertMembershipStores :exec
insert into membership_store (tenant_id, membership_id, store_id) select @tenant_id, @membership_id, unnest(@store_ids::uuid[]);

-- name: DeleteMembershipRoles :exec
delete from membership_role where tenant_id = @tenant_id and membership_id = @membership_id;

-- name: DeleteMembershipStores :exec
delete from membership_store where tenant_id = @tenant_id and membership_id = @membership_id;

-- The global index of a membership: its status and the codes of its roles
-- name: IndexMembership :exec
insert into user_company (membership_id, user_id, company_id, status, roles) values ($1, $2, $3, $4, $5)
on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles;

-- name: UpdateMembership :exec
update membership set status = @status, job_title = @job_title, commission_percent = @commission_percent,
    default_store_id = @default_store_id, updated_at = @now, updated_by = @actor where tenant_id = @tenant_id and id = @id;

-- name: ActiveOwners :one
select count(distinct m.id) from membership m
join membership_role mr on mr.tenant_id = m.tenant_id and mr.membership_id = m.id
join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id where m.tenant_id = @tenant_id and m.status = 'active' and r.code = 'owner';

-- name: RevokeUserInCompany :exec
update refresh_token set revoked_at = $1 where user_id = $2 and company_id = $3 and revoked_at is null;

-- name: Invitations :many
select id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at from invitation
where company_id = $1 order by created_at desc, id desc;

-- name: InvitationForUpdate :one
select id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at from invitation
where company_id = $1 and id = $2 for update;

-- name: SetInvitationToken :exec
update invitation set token_hash = $1, expires_at = $2, status = 'pending' where id = $3;

-- name: CompanyTradeName :one
select trade_name from company where id = $1;

-- name: EmailIsMember :one
select exists (select 1 from custom_user u join user_company c on c.user_id = u.id where u.email = $1 and c.company_id = $2);

-- name: LiveInvitation :one
select exists (select 1 from invitation where company_id = $1 and email = $2 and status = 'pending' and expires_at > now());

-- A pending one that expired gives way to the new one (unique pending per e-mail)
-- name: ExpirePendingInvitations :exec
update invitation set status = 'expired' where company_id = $1 and email = $2 and status = 'pending';

-- name: InsertInvitation :exec
insert into invitation (id, company_id, email, name, role_ids, store_ids, token_hash, status, expires_at, created_at, created_by)
values (@id, @company_id, @email, @name, @role_ids, @store_ids, @token_hash, 'pending', @now, @now, @created_by);

-- name: RevokeInvitation :exec
update invitation set status = 'revoked' where id = $1;
