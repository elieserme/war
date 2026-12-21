using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219213140_AnnualSeatProration : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds priced annual cycles and prorated seat purchases.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "annual_seat_cycle",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                start_date = table.Column<DateOnly>(type: "date", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                renewal_date = table.Column<DateOnly>(type: "date", nullable: false),
                annual_unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_annual_seat_cycle", x => new { x.tenant_id, x.start_date });
                table.UniqueConstraint("AK_annual_seat_cycle_tenant_id_company_id_start_date_renewal_d~", x => new { x.tenant_id, x.company_id, x.start_date, x.renewal_date });
                table.CheckConstraint("ck_annual_seat_cycle", "annual_unit_price > 0 AND renewal_date = (start_date + INTERVAL '1 year')::date");
                table.ForeignKey(
                    name: "FK_annual_seat_cycle_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_annual_seat_cycle_subscription_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "subscription",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "seat_addon",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                start_date = table.Column<DateOnly>(type: "date", nullable: false),
                renewal_date = table.Column<DateOnly>(type: "date", nullable: false),
                activation_date = table.Column<DateOnly>(type: "date", nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_seat_addon", x => new { x.tenant_id, x.operation_id });
                table.CheckConstraint("ck_seat_addon", "quantity > 0 AND activation_date >= start_date AND activation_date < renewal_date");
                table.ForeignKey(
                    name: "FK_seat_addon_annual_seat_cycle_tenant_id_company_id_start_dat~",
                    columns: x => new { x.tenant_id, x.company_id, x.start_date, x.renewal_date },
                    principalSchema: "saas",
                    principalTable: "annual_seat_cycle",
                    principalColumns: new[] { "tenant_id", "company_id", "start_date", "renewal_date" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_seat_addon_invoice_tenant_id_company_id_invoice_id",
                    columns: x => new { x.tenant_id, x.company_id, x.invoice_id },
                    principalSchema: "saas",
                    principalTable: "invoice",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_seat_addon_tenant_id_company_id_invoice_id",
            schema: "saas",
            table: "seat_addon",
            columns: new[] { "tenant_id", "company_id", "invoice_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_seat_addon_tenant_id_company_id_start_date_renewal_date",
            schema: "saas",
            table: "seat_addon",
            columns: new[] { "tenant_id", "company_id", "start_date", "renewal_date" });

        migrationBuilder.CreateIndex(
            name: "IX_seat_addon_tenant_id_renewal_date_activation_date",
            schema: "saas",
            table: "seat_addon",
            columns: new[] { "tenant_id", "renewal_date", "activation_date" });

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid AND company_id = nullif(current_setting('app.company_id',true),'')::uuid";
        migrationBuilder.Sql($"""
            CREATE EXTENSION IF NOT EXISTS btree_gist;
            ALTER TABLE saas.annual_seat_cycle ADD CONSTRAINT annual_seat_cycles_no_overlap
                EXCLUDE USING gist (tenant_id WITH =, daterange(start_date, renewal_date, '[)') WITH &&);
            ALTER TABLE saas.annual_seat_cycle ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.annual_seat_cycle FORCE ROW LEVEL SECURITY;
            CREATE POLICY cycle_scope ON saas.annual_seat_cycle FOR SELECT USING ({scope});
            CREATE POLICY cycle_insert ON saas.annual_seat_cycle FOR INSERT WITH CHECK ({scope});
            ALTER TABLE saas.seat_addon ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.seat_addon FORCE ROW LEVEL SECURITY;
            CREATE POLICY addon_scope ON saas.seat_addon FOR SELECT USING ({scope});
            CREATE POLICY addon_insert ON saas.seat_addon FOR INSERT WITH CHECK (
                {scope} AND reporting.owns_all_companies(nullif(current_setting('app.actor_id',true),'')::uuid));
            CREATE FUNCTION saas.additional_seats(on_day date) RETURNS bigint
                LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off
                AS $body$
                    SELECT coalesce(sum(quantity), 0) FROM saas.seat_addon
                    WHERE tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid
                      AND activation_date <= on_day AND on_day < renewal_date
                $body$;
            REVOKE ALL ON FUNCTION saas.additional_seats(date) FROM PUBLIC;
            """);
        ConfigureCapacity(migrationBuilder, true);
    }

    /// <summary>Selects the pre- or post-migration capacity calculation for AnnualSeatProration.</summary>
    private static void ConfigureCapacity(MigrationBuilder migrationBuilder, bool enabled)
    {
        var extra = enabled ? " + saas.additional_seats((cutoff AT TIME ZONE 'America/Sao_Paulo')::date)" : "";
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
                SELECT user_limit{extra} INTO capacity FROM saas.subscription WHERE tenant_id=NEW.tenant_id;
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
    /// <remarks>Restores earlier capacity calculation before removing annual seat data.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ConfigureCapacity(migrationBuilder, false);
        migrationBuilder.Sql("DROP FUNCTION saas.additional_seats(date)");
        migrationBuilder.DropTable(
            name: "seat_addon",
            schema: "saas");

        migrationBuilder.DropTable(
            name: "annual_seat_cycle",
            schema: "saas");
    }
}
