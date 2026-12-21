using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261221020143_ResumeMonthlyPlan : Migration
{
    /// <inheritdoc />
    /// <remarks>Allows restoration of renewal against a specific cancellation.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_monthly_cancellation_monthly_contract_tenant_id_company_id",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.DropForeignKey(
            name: "FK_monthly_period_monthly_contract_tenant_id_company_id",
            schema: "saas",
            table: "monthly_period");

        migrationBuilder.DropPrimaryKey(
            name: "PK_monthly_period",
            schema: "saas",
            table: "monthly_period");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_monthly_contract_tenant_id_company_id",
            schema: "saas",
            table: "monthly_contract");

        migrationBuilder.DropPrimaryKey(
            name: "PK_monthly_contract",
            schema: "saas",
            table: "monthly_contract");

        migrationBuilder.DropPrimaryKey(
            name: "PK_monthly_cancellation",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.DropIndex(
            name: "IX_monthly_cancellation_tenant_id_company_id",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.AddColumn<Guid>(
            name: "operation_id",
            schema: "saas",
            table: "monthly_period",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        migrationBuilder.AddColumn<Guid>(
            name: "operation_id",
            schema: "saas",
            table: "monthly_cancellation",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        migrationBuilder.AddColumn<int>(
            name: "revision",
            schema: "saas",
            table: "monthly_cancellation",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        // Backfill the unique original contract before enforcing composite references.
        migrationBuilder.Sql("""
            UPDATE saas.monthly_period p SET operation_id=c.operation_id FROM saas.monthly_contract c
                WHERE p.tenant_id=c.tenant_id AND p.company_id=c.company_id;
            UPDATE saas.monthly_cancellation x SET operation_id=c.operation_id FROM saas.monthly_contract c
                WHERE x.tenant_id=c.tenant_id AND x.company_id=c.company_id;
            ALTER TABLE saas.monthly_period ALTER COLUMN operation_id DROP DEFAULT;
            ALTER TABLE saas.monthly_cancellation ALTER COLUMN operation_id DROP DEFAULT, ALTER COLUMN revision DROP DEFAULT;
            """);

        migrationBuilder.AddPrimaryKey(
            name: "PK_monthly_period",
            schema: "saas",
            table: "monthly_period",
            columns: new[] { "tenant_id", "operation_id", "number" });

        migrationBuilder.AddUniqueConstraint(
            name: "AK_monthly_contract_tenant_id_company_id_operation_id",
            schema: "saas",
            table: "monthly_contract",
            columns: new[] { "tenant_id", "company_id", "operation_id" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_monthly_contract",
            schema: "saas",
            table: "monthly_contract",
            columns: new[] { "tenant_id", "operation_id" });

        migrationBuilder.AddUniqueConstraint(
            name: "AK_monthly_cancellation_tenant_id_company_id_operation_id_revi~",
            schema: "saas",
            table: "monthly_cancellation",
            columns: new[] { "tenant_id", "company_id", "operation_id", "revision" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_monthly_cancellation",
            schema: "saas",
            table: "monthly_cancellation",
            columns: new[] { "tenant_id", "operation_id", "revision" });

        migrationBuilder.CreateTable(
            name: "monthly_restore",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                restored_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_monthly_restore", x => new { x.tenant_id, x.operation_id, x.revision });
                table.ForeignKey(
                    name: "FK_monthly_restore_monthly_cancellation_tenant_id_company_id_o~",
                    columns: x => new { x.tenant_id, x.company_id, x.operation_id, x.revision },
                    principalSchema: "saas",
                    principalTable: "monthly_cancellation",
                    principalColumns: new[] { "tenant_id", "company_id", "operation_id", "revision" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_monthly_period_tenant_id_company_id_operation_id",
            schema: "saas",
            table: "monthly_period",
            columns: new[] { "tenant_id", "company_id", "operation_id" });

        migrationBuilder.CreateIndex(
            name: "IX_monthly_contract_tenant_id_confirmed_at",
            schema: "saas",
            table: "monthly_contract",
            columns: new[] { "tenant_id", "confirmed_at" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_monthly_restore_tenant_id_company_id_operation_id_revision",
            schema: "saas",
            table: "monthly_restore",
            columns: new[] { "tenant_id", "company_id", "operation_id", "revision" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_monthly_cancellation_monthly_contract_tenant_id_company_id_~",
            schema: "saas",
            table: "monthly_cancellation",
            columns: new[] { "tenant_id", "company_id", "operation_id" },
            principalSchema: "saas",
            principalTable: "monthly_contract",
            principalColumns: new[] { "tenant_id", "company_id", "operation_id" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_monthly_period_monthly_contract_tenant_id_company_id_operat~",
            schema: "saas",
            table: "monthly_period",
            columns: new[] { "tenant_id", "company_id", "operation_id" },
            principalSchema: "saas",
            principalTable: "monthly_contract",
            principalColumns: new[] { "tenant_id", "company_id", "operation_id" },
            onDelete: ReferentialAction.Restrict);
        migrationBuilder.Sql("""
            ALTER TABLE saas.monthly_restore ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.monthly_restore FORCE ROW LEVEL SECURITY;
            CREATE POLICY restore_read ON saas.monthly_restore FOR SELECT USING (
                tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid);
            CREATE POLICY restore_insert ON saas.monthly_restore FOR INSERT WITH CHECK (
                tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid
                AND company_id = nullif(current_setting('app.company_id', true),'')::uuid
                AND requested_by = nullif(current_setting('app.actor_id', true),'')::uuid
                AND reporting.owns_all_companies(requested_by));
            """);
        ConfigureSeats(migrationBuilder, true);
    }

    /// <summary>Installs the seat policy for either side of the ResumeMonthlyPlan migration.</summary>
    private static void ConfigureSeats(MigrationBuilder migrationBuilder, bool enabled)
    {
        var active = enabled ? """
            AND x.operation_id=c.operation_id AND NOT EXISTS (
                SELECT FROM saas.monthly_restore r WHERE r.tenant_id=x.tenant_id
                AND r.operation_id=x.operation_id AND r.revision=x.revision)
            """ : "";
        var billed = enabled ? "AND billed.operation_id=c.operation_id" : "";
        var current = enabled ? "AND p.operation_id=c.operation_id" : "";
        var pending = $"""
            NOT EXISTS (
                SELECT FROM saas.monthly_cancellation x WHERE x.tenant_id=c.tenant_id {active}
                AND (x.ends_at=c.starts_at OR EXISTS (
                    SELECT FROM saas.monthly_period billed WHERE billed.tenant_id=c.tenant_id {billed}
                    AND billed.ends_at >= x.ends_at))) AND
            """;
        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION saas.monthly_due() RETURNS TABLE (tenant_id uuid, company_id uuid)
                LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off AS $due$
                SELECT DISTINCT c.tenant_id, c.company_id FROM saas.monthly_contract c
                WHERE {pending} c.starts_at <= now() AND NOT EXISTS (
                    SELECT FROM saas.monthly_period p WHERE p.tenant_id=c.tenant_id {current} AND p.ends_at > now())
            $due$;
            """);
        var eligible = $"AND NOT EXISTS (SELECT FROM saas.monthly_cancellation x WHERE x.tenant_id=NEW.tenant_id {active} AND x.ends_at <= instant)";
        var guard = $"AND NOT EXISTS (SELECT FROM saas.monthly_contract c WHERE tenant_id=NEW.tenant_id AND starts_at <= instant {eligible})";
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
        var seats = eligible.Replace("instant", "cutoff");
        var paid = $"OR EXISTS (SELECT FROM saas.monthly_contract c WHERE tenant_id=NEW.tenant_id AND starts_at <= cutoff {seats})";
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
    /// <remarks>Checks the existing restoration state before reverting renewal rules.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$ BEGIN
                IF EXISTS (SELECT FROM saas.monthly_restore) OR EXISTS (
                    SELECT tenant_id FROM saas.monthly_contract GROUP BY tenant_id HAVING count(*) > 1)
                THEN RAISE EXCEPTION 'Cannot discard historical monthly subscriptions'; END IF;
            END $guard$;
            """);
        ConfigureSeats(migrationBuilder, false);
        migrationBuilder.DropForeignKey(
            name: "FK_monthly_cancellation_monthly_contract_tenant_id_company_id_~",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.DropForeignKey(
            name: "FK_monthly_period_monthly_contract_tenant_id_company_id_operat~",
            schema: "saas",
            table: "monthly_period");

        migrationBuilder.DropTable(
            name: "monthly_restore",
            schema: "saas");

        migrationBuilder.DropPrimaryKey(
            name: "PK_monthly_period",
            schema: "saas",
            table: "monthly_period");

        migrationBuilder.DropIndex(
            name: "IX_monthly_period_tenant_id_company_id_operation_id",
            schema: "saas",
            table: "monthly_period");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_monthly_contract_tenant_id_company_id_operation_id",
            schema: "saas",
            table: "monthly_contract");

        migrationBuilder.DropPrimaryKey(
            name: "PK_monthly_contract",
            schema: "saas",
            table: "monthly_contract");

        migrationBuilder.DropIndex(
            name: "IX_monthly_contract_tenant_id_confirmed_at",
            schema: "saas",
            table: "monthly_contract");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_monthly_cancellation_tenant_id_company_id_operation_id_revi~",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.DropPrimaryKey(
            name: "PK_monthly_cancellation",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.DropColumn(
            name: "operation_id",
            schema: "saas",
            table: "monthly_period");

        migrationBuilder.DropColumn(
            name: "operation_id",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.DropColumn(
            name: "revision",
            schema: "saas",
            table: "monthly_cancellation");

        migrationBuilder.AddPrimaryKey(
            name: "PK_monthly_period",
            schema: "saas",
            table: "monthly_period",
            columns: new[] { "tenant_id", "number" });

        migrationBuilder.AddUniqueConstraint(
            name: "AK_monthly_contract_tenant_id_company_id",
            schema: "saas",
            table: "monthly_contract",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_monthly_contract",
            schema: "saas",
            table: "monthly_contract",
            column: "tenant_id");

        migrationBuilder.AddPrimaryKey(
            name: "PK_monthly_cancellation",
            schema: "saas",
            table: "monthly_cancellation",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "IX_monthly_cancellation_tenant_id_company_id",
            schema: "saas",
            table: "monthly_cancellation",
            columns: new[] { "tenant_id", "company_id" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_monthly_cancellation_monthly_contract_tenant_id_company_id",
            schema: "saas",
            table: "monthly_cancellation",
            columns: new[] { "tenant_id", "company_id" },
            principalSchema: "saas",
            principalTable: "monthly_contract",
            principalColumns: new[] { "tenant_id", "company_id" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_monthly_period_monthly_contract_tenant_id_company_id",
            schema: "saas",
            table: "monthly_period",
            columns: new[] { "tenant_id", "company_id" },
            principalSchema: "saas",
            principalTable: "monthly_contract",
            principalColumns: new[] { "tenant_id", "company_id" },
            onDelete: ReferentialAction.Restrict);
    }
}
