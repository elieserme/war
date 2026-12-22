-- For a dedicated PostgreSQL cluster only. Passwords are transaction-local parameters.
DO $setup$
DECLARE
    principal text;
BEGIN
    FOREACH principal IN ARRAY ARRAY['decisao_api', 'decisao_billing', 'decisao_mail'] LOOP
        IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = principal) THEN
            EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD %L',
                principal, current_setting('deploy.' || principal));
        -- An existing privileged role must fail setup instead of silently retaining a way around row security.
        ELSIF EXISTS (SELECT FROM pg_roles WHERE rolname = principal AND
            (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls OR NOT rolcanlogin))
            OR EXISTS (SELECT FROM pg_auth_members m JOIN pg_roles r ON r.oid=m.member WHERE r.rolname=principal)
        THEN
            RAISE EXCEPTION 'Unexpected privileges on service role %', principal;
        END IF;
    END LOOP;
END $setup$;

GRANT USAGE ON SCHEMA saas, organization, inventory, audit TO decisao_api;
GRANT USAGE ON SCHEMA ledger TO decisao_api;
GRANT USAGE ON SCHEMA reporting TO decisao_api;
GRANT SELECT, INSERT ON reporting.report_version TO decisao_api;
GRANT SELECT, INSERT, UPDATE (revoked_at) ON reporting.report_share TO decisao_api;
GRANT EXECUTE ON FUNCTION reporting.owns_all_companies(uuid) TO decisao_api;
GRANT SELECT, INSERT ON ledger.period, ledger.late_sale_approval TO decisao_api;
GRANT USAGE ON SCHEMA identity TO decisao_api;
GRANT USAGE ON SCHEMA simulation TO decisao_api;
GRANT SELECT, INSERT ON simulation.document, simulation.document_event, simulation.return_document TO decisao_api;
GRANT UPDATE (status, revision, signed_xml, digest, protocol) ON simulation.document TO decisao_api;
GRANT USAGE ON SCHEMA tax TO decisao_api;
GRANT SELECT, INSERT ON tax.rule_version, tax.calculation_item TO decisao_api;
GRANT USAGE ON SCHEMA fiscal TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON fiscal.issuer, fiscal.credential, fiscal.number_series TO decisao_api;
GRANT SELECT, INSERT ON fiscal.alert_record TO decisao_api;
GRANT SELECT, INSERT ON fiscal.reservation TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON fiscal.invalidation TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON fiscal.dispatch TO decisao_api;
GRANT USAGE ON SCHEMA service TO decisao_api;
GRANT SELECT, INSERT ON service.asset, service.asset_visit, service.evidence TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON service.work_order TO decisao_api;
GRANT USAGE ON SCHEMA sales TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON sales.sale, sales.cash_session TO decisao_api;
GRANT SELECT, INSERT ON sales.sale_return TO decisao_api;
GRANT USAGE ON SCHEMA finance TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA finance TO decisao_api;
REVOKE UPDATE ON finance.cash_entry, finance.ledger_pair FROM decisao_api;
GRANT USAGE ON SCHEMA purchasing TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA purchasing TO decisao_api;
GRANT USAGE ON SCHEMA catalog TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA catalog TO decisao_api;
REVOKE UPDATE ON catalog.change FROM decisao_api;
GRANT SELECT, INSERT, UPDATE ON inventory.balance, inventory.store_cost, inventory.lot, inventory.lot_balance, inventory.document TO decisao_api;
GRANT SELECT, INSERT ON inventory.movement TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON identity.profile, identity.invitation, identity.mail_outbox TO decisao_api;
GRANT UPDATE ON identity.company_user, identity.store_user TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON identity.account, identity.login_session TO decisao_api;
GRANT SELECT, INSERT ON identity.tenant_user, identity.company_user, identity.store_user, identity.registration TO decisao_api;
GRANT SELECT, INSERT ON saas.tenant, saas.subscription, saas.invoice, saas.payment, saas.seat_reservation TO decisao_api;
GRANT USAGE ON SCHEMA platform TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON platform.account, platform.session TO decisao_api;
GRANT SELECT, INSERT ON platform.audit TO decisao_api;
GRANT SELECT, INSERT ON saas.business_trial, saas.monthly_contract, saas.monthly_cancellation, saas.monthly_restore, saas.monthly_period TO decisao_api;
GRANT SELECT, INSERT ON saas.refund_notice, saas.refund_dismissal TO decisao_api;
GRANT SELECT, INSERT ON saas.annual_seat_cycle, saas.seat_addon, saas.payment_refund, saas.refund_credit TO decisao_api;
GRANT EXECUTE ON FUNCTION saas.tenant_store_count(), saas.oldest_unpaid_monthly() TO decisao_api;
GRANT EXECUTE ON FUNCTION saas.additional_seats(date) TO decisao_api;
GRANT SELECT, INSERT ON saas.seat_claim TO decisao_api;
GRANT UPDATE (expires_at) ON saas.seat_reservation, saas.seat_claim TO decisao_api;
GRANT SELECT, INSERT, UPDATE ON organization.company, organization.store, inventory.warehouse TO decisao_api;
GRANT SELECT, INSERT ON audit.revision TO decisao_api;

GRANT USAGE ON SCHEMA saas, audit TO decisao_billing;
GRANT EXECUTE ON FUNCTION saas.monthly_due() TO decisao_billing;
GRANT SELECT ON saas.monthly_contract, saas.monthly_cancellation, saas.monthly_restore TO decisao_billing;
GRANT SELECT, INSERT ON saas.monthly_period, saas.invoice, audit.revision TO decisao_billing;

GRANT USAGE ON SCHEMA identity, audit TO decisao_mail;
GRANT SELECT ON audit.revision TO decisao_mail;
GRANT SELECT, UPDATE ON identity.mail_outbox TO decisao_mail;
