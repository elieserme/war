using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261221010845_MonthlyBusinessPlan : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds monthly agreements and their billing schedule.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "monthly_contract",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                confirmed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                starts_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_monthly_contract", x => x.tenant_id);
                table.UniqueConstraint("AK_monthly_contract_tenant_id_company_id", x => new { x.tenant_id, x.company_id });
                table.CheckConstraint("ck_monthly_terms", "price = 499 AND starts_at >= confirmed_at");
                table.ForeignKey(
                    name: "FK_monthly_contract_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_monthly_contract_subscription_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "subscription",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "monthly_period",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                starts_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_monthly_period", x => new { x.tenant_id, x.number });
                table.CheckConstraint("ck_monthly_period", "number >= 0 AND ends_at > starts_at");
                table.ForeignKey(
                    name: "FK_monthly_period_invoice_tenant_id_company_id_invoice_id",
                    columns: x => new { x.tenant_id, x.company_id, x.invoice_id },
                    principalSchema: "saas",
                    principalTable: "invoice",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_monthly_period_monthly_contract_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "saas",
                    principalTable: "monthly_contract",
                    principalColumns: new[] { "tenant_id", "company_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_monthly_period_tenant_id_company_id_invoice_id",
            schema: "saas",
            table: "monthly_period",
            columns: new[] { "tenant_id", "company_id", "invoice_id" },
            unique: true);
        migrationBuilder.Sql("""
            ALTER TABLE saas.monthly_contract ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.monthly_contract FORCE ROW LEVEL SECURITY;
            CREATE POLICY contract_read ON saas.monthly_contract FOR SELECT USING (
                tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid);
            CREATE POLICY contract_insert ON saas.monthly_contract FOR INSERT WITH CHECK (
                tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid
                AND company_id = nullif(current_setting('app.company_id', true),'')::uuid
                AND requested_by = nullif(current_setting('app.actor_id', true),'')::uuid
                AND reporting.owns_all_companies(requested_by));
            ALTER TABLE saas.monthly_period ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.monthly_period FORCE ROW LEVEL SECURITY;
            CREATE POLICY period_scope ON saas.monthly_period USING (
                tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid
                AND company_id = nullif(current_setting('app.company_id', true),'')::uuid);
            CREATE FUNCTION saas.monthly_due() RETURNS TABLE (tenant_id uuid, company_id uuid)
                LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off AS $$
                SELECT c.tenant_id, c.company_id FROM saas.monthly_contract c
                WHERE c.starts_at <= now() AND NOT EXISTS (
                    SELECT FROM saas.monthly_period p WHERE p.tenant_id=c.tenant_id AND p.ends_at > now())
            $$;
            REVOKE ALL ON FUNCTION saas.monthly_due() FROM PUBLIC;
            """);
        ConfigureSeats(migrationBuilder, true);
    }

    /// <summary>Installs the seat policy for either side of the MonthlyBusinessPlan migration.</summary>
    private static void ConfigureSeats(MigrationBuilder migrationBuilder, bool enabled)
    {
        var guard = enabled ? "AND NOT EXISTS (SELECT FROM saas.monthly_contract WHERE tenant_id=NEW.tenant_id AND starts_at <= instant)" : "";
        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION saas.enforce_store_limit() RETURNS trigger LANGUAGE plpgsql
                SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off AS $body$
            DECLARE instant timestamptz;
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text, 75));
                instant := clock_timestamp();
                IF EXISTS (SELECT FROM saas.subscription WHERE tenant_id = NEW.tenant_id
                           AND plan_version_id = '019d7d26-dce5-7662-8ef6-d602096940a1')
                   AND NOT EXISTS (SELECT FROM saas.business_trial WHERE tenant_id = NEW.tenant_id
                                   AND started_at <= instant AND instant < ends_at)
                   {guard}
                   AND EXISTS (SELECT FROM organization.store WHERE tenant_id = NEW.tenant_id) THEN
                    RAISE EXCEPTION 'store_limit_reached' USING ERRCODE = 'P7003';
                END IF;
                RETURN NEW;
            END $body$;
            """);
        var paid = enabled ? "OR EXISTS (SELECT FROM saas.monthly_contract WHERE tenant_id=NEW.tenant_id AND starts_at <= cutoff)" : "";
        var baseLimit = $"""
            CASE WHEN plan_version_id = '019d7d26-dce5-7662-8ef6-d602096940a1' AND (EXISTS (
                SELECT FROM saas.business_trial WHERE tenant_id = NEW.tenant_id
                AND started_at <= cutoff AND cutoff < ends_at) {paid}) THEN 10 ELSE user_limit END
            """;
        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION saas.sync_seat() RETURNS trigger LANGUAGE plpgsql AS $sync$
            DECLARE
                pending boolean := TG_TABLE_NAME = 'invitation';
                source uuid;
                subject text;
                expiry timestamptz;
                capacity bigint;
                occupied integer;
                cutoff timestamptz;
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text, 75));
                cutoff := clock_timestamp();
                IF pending THEN
                    source := NEW.id;
                    subject := saas.seat_key(NEW.tenant_id, NEW.email);
                    expiry := CASE WHEN NEW.revoked_at IS NULL AND NEW.accepted_at IS NULL
                                   THEN NEW.expires_at ELSE cutoff END;
                ELSE
                    source := NEW.user_id;
                    SELECT saas.seat_key(NEW.tenant_id,email) INTO STRICT subject FROM identity.account WHERE id=source;
                    expiry := CASE WHEN NEW.active THEN NULL ELSE cutoff END;
                END IF;
                SELECT {baseLimit} + saas.additional_seats((cutoff AT TIME ZONE 'America/Sao_Paulo')::date) INTO capacity FROM saas.subscription WHERE tenant_id=NEW.tenant_id;
                IF capacity IS NOT NULL AND (expiry IS NULL OR expiry > cutoff) AND NOT EXISTS (
                    SELECT 1 FROM saas.seat_claim WHERE tenant_id=NEW.tenant_id AND subject_key=subject
                      AND (expires_at IS NULL OR expires_at > cutoff)
                ) THEN
                    SELECT count(DISTINCT subject_key) + (SELECT count(*) FROM saas.seat_reservation
                        WHERE tenant_id=NEW.tenant_id AND expires_at > cutoff)
                    INTO occupied FROM saas.seat_claim WHERE tenant_id=NEW.tenant_id
                        AND (expires_at IS NULL OR expires_at > cutoff);
                    IF occupied >= capacity THEN
                        RAISE EXCEPTION 'user_limit_reached' USING ERRCODE = 'P7002';
                    END IF;
                END IF;
                INSERT INTO saas.seat_claim(tenant_id,company_id,invitation,source_id,subject_key,expires_at)
                VALUES(NEW.tenant_id,NEW.company_id,pending,source,subject,expiry)
                ON CONFLICT(tenant_id,company_id,invitation,source_id) DO UPDATE SET expires_at=excluded.expires_at;
                RETURN NEW;
            END $sync$;
            """);
    }

    /// <inheritdoc />
    /// <remarks>Restores the previous seat rules and removes monthly contract data.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ConfigureSeats(migrationBuilder, false);
        migrationBuilder.Sql("DROP FUNCTION saas.monthly_due()");
        migrationBuilder.DropTable(
            name: "monthly_period",
            schema: "saas");

        migrationBuilder.DropTable(
            name: "monthly_contract",
            schema: "saas");
    }
}
