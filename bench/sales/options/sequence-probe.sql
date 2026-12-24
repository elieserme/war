-- Only in the instrumented run on the disposable database.
create table public.sequence_probe (
    key text not null,
    started timestamptz not null,
    updated timestamptz not null
);
grant insert on public.sequence_probe to core_app;
create function public.sequence_probe_write() returns trigger language plpgsql as $$
begin
    insert into public.sequence_probe values (new.key, statement_timestamp(), clock_timestamp());
    return null;
end
$$;
-- AFTER ROW runs with the row locked. Sort before log_write to exclude audit work.
create trigger bench_sequence after update on public.document_sequence
    for each row execute function public.sequence_probe_write();
