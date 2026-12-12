-- The rows every new company starts with (02 §11), of its tenant_id, without history

-- name: SeedRole :exec
insert into role (tenant_id, id, created_at, created_by, updated_at, updated_by, code, name, description, is_system, permission_codes)
values (@tenant_id, @id, @now, @actor, @now, @actor, @code, @name, @description, true, @permission_codes);

-- name: SeedUnit :exec
insert into unit (tenant_id, id, created_at, created_by, updated_at, updated_by, code, description, decimals)
values (@tenant_id, @id, @now, @actor, @now, @actor, @code, @description, @decimals);

-- name: SeedAccount :exec
insert into financial_account (tenant_id, id, created_at, created_by, updated_at, updated_by, name, kind, opening_balance,
    opening_date, current_balance)
values (@tenant_id, @id, @now, @actor, @now, @actor, @name, @kind, 0.00, @opening_date, 0.00);

-- name: SeedPaymentMethod :exec
insert into payment_method (tenant_id, id, created_at, created_by, updated_at, updated_by, name, kind, financial_account_id,
    fee_percent, days_to_settle, max_installments, generates_receivable, allows_change, available_in_pos, sort_order, active)
values (@tenant_id, @id, @now, @actor, @now, @actor, @name, @kind, @financial_account_id, 0.0000, @days_to_settle, @max_installments,
    @generates_receivable, @allows_change, true, @sort_order, true);

-- name: SeedPaymentTerm :exec
insert into payment_term (tenant_id, id, created_at, created_by, updated_at, updated_by, name, installments, active)
values (@tenant_id, @id, @now, @actor, @now, @actor, @name, @installments, true);

-- name: SeedCategory :exec
insert into financial_category (tenant_id, id, created_at, created_by, updated_at, updated_by, parent_id, code, name, kind,
    dre_group, is_system, active)
values (@tenant_id, @id, @now, @actor, @now, @actor, @parent_id, @code, @name, @kind, @dre_group, true, true);

-- name: SeedSequence :exec
insert into document_sequence (tenant_id, key, prefix, padding, next_value) values (@tenant_id, @key, @prefix, 6, 1);

-- name: SeedStore :exec
insert into store (tenant_id, id, created_at, created_by, updated_at, updated_by, name, cnpj, is_headquarters)
values (@tenant_id, @id, @now, @actor, @now, @actor, 'MATRIZ', @cnpj, true);

-- name: SeedWarehouse :exec
insert into warehouse (tenant_id, id, created_at, created_by, updated_at, updated_by, store_id, code, name, is_default, allow_sale, active)
values (@tenant_id, @id, @now, @actor, @now, @actor, @store_id, 'D01', 'Principal', true, true, true);

-- The permission catalog, kept in step with the code at every start

-- name: UpsertPermission :exec
insert into permission (code, module, description) values ($1, $2, $3)
on conflict (code) do update set module = excluded.module, description = excluded.description;

-- name: DeleteOtherPermissions :exec
delete from permission where not (code = any(@codes::text[]));
