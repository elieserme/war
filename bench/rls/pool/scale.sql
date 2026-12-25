-- Isolated synthetic records for plan inspection only, after the timing blocks.
begin;
create temp table fixtures on commit drop as
select uuidv7() as user_id, uuidv7() as member_id, n,
       c.tenant_id, c.company_uuid, c.id as company_id
from public.company c cross join generate_series(1, 3000) n
where c.id='11222333000181';
insert into public.custom_user(id,email,name,password_hash,blocked_at)
select user_id,'fixture-'||n||'@example.test','Fixture','disabled',now() from fixtures;
insert into public.membership(tenant_id,company_uuid,id,user_id,is_owner,status,joined_at)
select tenant_id,company_uuid,member_id,user_id,false,'active',now() from fixtures;
insert into public.refresh_token(id,tenant_id,company_uuid,company_id,created_at,expires_at,family_id,token_hash,user_id)
select uuidv7(),tenant_id,company_uuid,company_id,now(),now()+interval '1 day',uuidv7(),'fixture-'||n,user_id
from fixtures;
insert into public.membership_role(tenant_id,company_uuid,membership_id,role_id)
select f.tenant_id,f.company_uuid,f.member_id,r.id from fixtures f
join public.role r on r.tenant_id=f.tenant_id and r.company_uuid=f.company_uuid
where r.code in ('seller','technician','stock_keeper') and r.deleted_at is null;
insert into public.membership_store(tenant_id,company_uuid,membership_id,store_id)
select f.tenant_id,f.company_uuid,f.member_id,s.id from fixtures f
join public.store s on s.tenant_id=f.tenant_id and s.company_uuid=f.company_uuid
where s.deleted_at is null;
commit;
