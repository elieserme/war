BEGIN;
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'core_app') THEN
        CREATE ROLE core_app LOGIN PASSWORD 'core_local';
    END IF;
END $$;

GRANT USAGE ON SCHEMA public TO core_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO core_app;
REVOKE ALL ON TABLE "__EFMigrationsHistory" FROM core_app;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO core_app;
COMMIT;
