# Migrations

`sea-orm-migration` CLI, from `core/`:

```sh
DATABASE_URL=postgres://decisao_core:decisao@localhost:5435/decisao_core cargo run -p migration -- up
cargo run -p migration -- generate NAME   # a new migration file
```

The API also applies them at start (`MIGRATE_AT_START`, as the owner of `DATABASE_MIGRATION_URL`),
then `src/privileged.sql` as the superuser of `DATABASE_ADMIN_URL` when given (the searches on
their indexes under the row level security). The CLI here does not apply it: after a run of it,
apply `src/privileged.sql` with psql as a superuser.
A new company table needs its row level security policy (see `m20261108_000002_row_level_security`).
