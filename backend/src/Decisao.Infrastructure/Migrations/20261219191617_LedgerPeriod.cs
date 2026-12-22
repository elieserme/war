using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219191617_LedgerPeriod : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds accounting period locks and database posting guards.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "ledger");

        migrationBuilder.CreateTable(
            name: "period",
            schema: "ledger",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                month = table.Column<DateOnly>(type: "date", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                closed = table.Column<bool>(type: "boolean", nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                recorded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_period", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_period", "extract(day from month) = 1 AND revision > 0 AND length(trim(reason)) > 0");
                table.ForeignKey(
                    name: "FK_period_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_period_tenant_id_company_id_month_revision",
            schema: "ledger",
            table: "period",
            columns: new[] { "tenant_id", "company_id", "month", "revision" },
            unique: true);
        migrationBuilder.Sql("""
            ALTER TABLE ledger.period ENABLE ROW LEVEL SECURITY;
            ALTER TABLE ledger.period FORCE ROW LEVEL SECURITY;
            CREATE POLICY period_read ON ledger.period FOR SELECT USING (
                tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND
                company_id = nullif(current_setting('app.company_id', true), '')::uuid);
            CREATE POLICY period_add ON ledger.period FOR INSERT WITH CHECK (
                tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND
                company_id = nullif(current_setting('app.company_id', true), '')::uuid);

            CREATE FUNCTION ledger.guard_period() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended(NEW.company_id::text, 73));
                IF TG_TABLE_SCHEMA = 'finance' THEN
                    IF (SELECT closed FROM ledger.period
                        WHERE tenant_id = NEW.tenant_id AND company_id = NEW.company_id
                          AND month = date_trunc('month', NEW.date::timestamp)::date
                        ORDER BY revision DESC LIMIT 1) THEN
                        RAISE EXCEPTION 'period_closed' USING ERRCODE = 'P7001';
                    END IF;
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER check_period BEFORE INSERT ON finance.ledger_pair
                FOR EACH ROW EXECUTE FUNCTION ledger.guard_period();
            CREATE TRIGGER serialize_period BEFORE INSERT ON ledger.period
                FOR EACH ROW EXECUTE FUNCTION ledger.guard_period();
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes period enforcement and its decision history.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER check_period ON finance.ledger_pair;
            DROP TRIGGER serialize_period ON ledger.period;
            DROP FUNCTION ledger.guard_period();
            """);
        migrationBuilder.DropTable(
            name: "period",
            schema: "ledger");
    }
}
