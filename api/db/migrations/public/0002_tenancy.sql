-- Each company lives in its own schema (t_<cnpj in lower case>), made at signup with the
-- tenant migrations. A company nobody signs in to for TENANT_INACTIVE_DAYS (90) is deleted
-- with its schema; its owners are warned by e-mail 14 and 7 days before.

alter table company add column schema_name varchar(20)
    constraint uq_company_schema_name unique;
-- The last time a user of the company got tokens for it: signin, refresh, switch-tenant,
-- signup or accepting an invitation
alter table company add column last_access_at timestamptz;
-- Warnings sent since the last access (0, 1 or 2); any access resets it
alter table company add column inactivity_warnings smallint not null default 0;
-- The version of the tenant migrations the schema is at
alter table company add column schema_version int not null default 0;

create index ix_company_last_access_at on company (last_access_at);

-- What the API did to companies that stayed inactive: kept after the company is gone, so
-- there is a trace of each deletion
create table company_deletion (
    company_id varchar(14) not null,
    trade_name varchar(255) not null,
    last_access_at timestamptz,
    deleted_at timestamptz not null,
    users_left int not null,
    files_deleted int not null,
    primary key (company_id, deleted_at)
);

-- When the last warning went out: the next step waits 7 days after it, also when the job
-- was down for a while
alter table company add column inactivity_warned_at timestamptz;
