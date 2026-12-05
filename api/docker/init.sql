-- The API connects as decisao, an ordinary role that owns its database; the migrations run
-- as it too
create role decisao login password 'decisao' nosuperuser;
create database decisao owner decisao;

-- What only a superuser does for the row level security (db/privileged.sql, mounted at
-- /privileged.sql): the role of the companies and the LEAKPROOF of the searches, in the database
-- of the API. A volume made before it: docker compose exec database psql -U postgres -d decisao
-- -f /privileged.sql
\connect decisao
\i /privileged.sql
