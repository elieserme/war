-- The memberships of a company (its rows), their global index and the invitations

-- name: MembershipByID :one
select id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
from membership where tenant_id = $2 and id = $1;

-- name: MembershipByIDForUpdate :one
select id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
from membership where tenant_id = $2 and id = $1 for update;

-- name: MembershipPage :many
select id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
from membership where tenant_id = $3 order by joined_at, id offset $1 limit $2;

-- name: MembershipCount :one
select count(*) from membership where tenant_id = $1;

-- name: MembershipRoles :many
select mr.membership_id, r.id, r.code, r.name from membership_role mr join role r on r.id = mr.role_id
where mr.tenant_id = @tenant_id::varchar and mr.membership_id = any(@ids::uuid[]) order by r.code;

-- name: MembershipStores :many
select membership_id, store_id from membership_store
where tenant_id = @tenant_id::varchar and membership_id = any(@ids::uuid[]) order by store_id;

-- name: RolesByIDs :many
select id, code, name from role where tenant_id = @tenant_id::varchar and id = any(@ids::uuid[]) order by code;

-- name: StoresByIDs :many
select id from store where tenant_id = @tenant_id::varchar and id = any(@ids::uuid[]) order by id;

-- name: UsersByIDs :many
select id, name, email from custom_user where id = any(@ids::uuid[]);

-- name: InsertMembership :exec
insert into membership (tenant_id, id, created_at, created_by, updated_at, updated_by, user_id, status, is_owner,
    job_title, commission_percent, default_store_id, joined_at)
values (@tenant_id, @id, @now, @actor, @now, @actor, @user_id, @status, @is_owner, @job_title, @commission_percent,
    @default_store_id, @joined_at);

-- name: InsertMembershipRoles :exec
insert into membership_role (tenant_id, membership_id, role_id)
select @tenant_id, @membership_id, unnest(@role_ids::uuid[]);

-- name: InsertMembershipStores :exec
insert into membership_store (tenant_id, membership_id, store_id)
select @tenant_id, @membership_id, unnest(@store_ids::uuid[]);

-- name: DeleteMembershipRoles :exec
delete from membership_role where tenant_id = $2 and membership_id = $1;

-- name: DeleteMembershipStores :exec
delete from membership_store where tenant_id = $2 and membership_id = $1;

-- The global index of a membership: its status and the codes of its roles
-- name: IndexMembership :exec
insert into user_company (membership_id, user_id, company_id, status, roles) values ($1, $2, $3, $4, $5)
on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles;

-- name: UpdateMembership :exec
update membership set status = @status, job_title = @job_title, commission_percent = @commission_percent,
    default_store_id = @default_store_id, updated_at = @now, updated_by = @actor
where tenant_id = @tenant_id and id = @id;

-- name: ActiveOwners :one
select count(distinct m.id) from membership m join membership_role mr on mr.membership_id = m.id
join role r on r.id = mr.role_id where m.tenant_id = $1 and m.status = 'active' and r.code = 'owner';

-- name: RevokeUserInCompany :exec
update refresh_token set revoked_at = $1 where user_id = $2 and company_id = $3 and revoked_at is null;

-- name: DeleteMembership :exec
delete from membership where tenant_id = $2 and id = $1;

-- name: DeleteUserCompany :exec
delete from user_company where membership_id = $1;

-- name: UserIsMember :one
select exists (select 1 from membership where tenant_id = $2 and user_id = $1);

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
