using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261221005426_EssentialBusinessTrial : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds trial eligibility and its effect on capacity.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "business_trial",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_business_trial", x => x.tenant_id);
                table.CheckConstraint("ck_trial_duration", "ends_at = started_at + interval '336 hours'");
                table.ForeignKey(
                    name: "FK_business_trial_subscription_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "subscription",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.Sql("""
            ALTER TABLE saas.business_trial ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.business_trial FORCE ROW LEVEL SECURITY;
            CREATE POLICY trial_read ON saas.business_trial FOR SELECT USING (
                tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid);
            CREATE POLICY trial_insert ON saas.business_trial FOR INSERT WITH CHECK (
                tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid
                AND requested_by = nullif(current_setting('app.actor_id',true),'')::uuid);
            CREATE FUNCTION saas.enforce_store_limit() RETURNS trigger LANGUAGE plpgsql
                SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off AS $body$
            DECLARE instant timestamptz;
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text, 75));
                instant := clock_timestamp();
                IF EXISTS (SELECT FROM saas.subscription WHERE tenant_id = NEW.tenant_id
                           AND plan_version_id = '019d7d26-dce5-7662-8ef6-d602096940a1')
                   AND NOT EXISTS (SELECT FROM saas.business_trial WHERE tenant_id = NEW.tenant_id
                                   AND started_at <= instant AND instant < ends_at)
                   AND EXISTS (SELECT FROM organization.store WHERE tenant_id = NEW.tenant_id) THEN
                    RAISE EXCEPTION 'store_limit_reached' USING ERRCODE = 'P7003';
                END IF;
                RETURN NEW;
            END $body$;
            REVOKE ALL ON FUNCTION saas.enforce_store_limit() FROM PUBLIC;
            CREATE TRIGGER store_limit BEFORE INSERT ON organization.store
                FOR EACH ROW EXECUTE FUNCTION saas.enforce_store_limit();
            """);
        ConfigureSeats(migrationBuilder, true);
    }

    /// <inheritdoc />
    /// <remarks>Restores pre-trial capacity checks and removes trial tracking.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ConfigureSeats(migrationBuilder, false);
        migrationBuilder.Sql("""
            DROP TRIGGER store_limit ON organization.store;
            DROP FUNCTION saas.enforce_store_limit();
            """);
        migrationBuilder.DropTable(
            name: "business_trial",
            schema: "saas");
    }

    /// <summary>Installs the seat policy for either side of the EssentialBusinessTrial migration.</summary>
    private static void ConfigureSeats(MigrationBuilder migrationBuilder, bool enabled)
    {
        var baseLimit = enabled ? """
            CASE WHEN plan_version_id = '019d7d26-dce5-7662-8ef6-d602096940a1' AND EXISTS (
                SELECT FROM saas.business_trial WHERE tenant_id = NEW.tenant_id
                AND started_at <= cutoff AND cutoff < ends_at) THEN 10 ELSE user_limit END
            """ : "user_limit";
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
}
