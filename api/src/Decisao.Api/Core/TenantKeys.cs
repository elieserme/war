namespace Decisao.Api.Core;

/// <summary>
/// The foreign keys between company tables include tenant_id, so the database itself refuses
/// a row that points at a row of another company. EF maps each relationship by id only (ids
/// are global); this SQL turns every such single-column key into (tenant_id, column) →
/// (tenant_id, id), under the same name and ON DELETE action, after a unique key
/// (tenant_id, id) on the referenced table. It reads the catalog, so it covers the tables of
/// every migration: a migration that adds a company table calls Apply again.
/// </summary>
public static class TenantKeys
{
    // Tables whose tenant_id is NOT NULL: the global tables and the history (null tenant_id) are left out
    private const string CompanyKeys = """
        select c.oid, c.conname, c.conrelid::regclass::text as child, a.attname as col,
               c.confrelid::regclass::text as parent, pa.attname as parent_col, c.confdeltype
        from pg_constraint c
        join pg_attribute a on a.attrelid = c.conrelid and a.attnum = c.conkey[1]
        join pg_attribute pa on pa.attrelid = c.confrelid and pa.attnum = c.confkey[1]
        where c.contype = 'f' and cardinality(c.conkey) = 1
          and c.connamespace = 'public'::regnamespace
          and exists (select 1 from pg_attribute t where t.attrelid = c.conrelid and t.attname = 'tenant_id' and t.attnotnull)
          and exists (select 1 from pg_attribute t where t.attrelid = c.confrelid and t.attname = 'tenant_id' and t.attnotnull)
        """;

    public const string Apply = $$"""
        do $$
        declare k record; action text;
        begin
            for k in {{CompanyKeys}}
            loop
                if not exists (select 1 from pg_constraint u where u.conrelid = k.parent::regclass and u.contype = 'u'
                        and u.conname = 'ak_' || k.parent || '_tenant_id_' || k.parent_col) then
                    execute format('alter table %I add constraint %I unique (tenant_id, %I)',
                        k.parent, 'ak_' || k.parent || '_tenant_id_' || k.parent_col, k.parent_col);
                end if;
                action := case k.confdeltype when 'c' then 'cascade' when 'n' then format('set null (%I)', k.col)
                    when 'd' then format('set default (%I)', k.col) when 'r' then 'restrict' else 'no action' end;
                execute format('alter table %I drop constraint %I', k.child, k.conname);
                execute format('alter table %I add constraint %I foreign key (tenant_id, %I) references %I (tenant_id, %I) on delete %s',
                    k.child, k.conname, k.col, k.parent, k.parent_col, action);
            end loop;
        end $$;
        """;

    public const string Revert = """
        do $$
        declare k record; action text;
        begin
            for k in
                select c.conname, c.conrelid::regclass::text as child, a.attname as col,
                       c.confrelid::regclass::text as parent, pa.attname as parent_col, c.confdeltype
                from pg_constraint c
                join pg_attribute t on t.attrelid = c.conrelid and t.attnum = c.conkey[1] and t.attname = 'tenant_id'
                join pg_attribute a on a.attrelid = c.conrelid and a.attnum = c.conkey[2]
                join pg_attribute pa on pa.attrelid = c.confrelid and pa.attnum = c.confkey[2]
                where c.contype = 'f' and cardinality(c.conkey) = 2 and c.connamespace = 'public'::regnamespace
            loop
                action := case k.confdeltype when 'c' then 'cascade' when 'n' then 'set null'
                    when 'd' then 'set default' when 'r' then 'restrict' else 'no action' end;
                execute format('alter table %I drop constraint %I', k.child, k.conname);
                execute format('alter table %I add constraint %I foreign key (%I) references %I (%I) on delete %s',
                    k.child, k.conname, k.col, k.parent, k.parent_col, action);
            end loop;
            for k in select conname, conrelid::regclass::text as parent from pg_constraint
                     where contype = 'u' and conname like 'ak\_%\_tenant\_id\_%' and connamespace = 'public'::regnamespace
            loop
                execute format('alter table %I drop constraint %I', k.parent, k.conname);
            end loop;
        end $$;
        """;
}
