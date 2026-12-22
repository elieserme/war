using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217111009_Inventory : Migration
{
    /// <inheritdoc />
    /// <remarks>Introduces warehouse balances, stock movements and inventory documents.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_warehouse_tenant_id_company_id_store_id",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.AddColumn<bool>(
            name: "active",
            schema: "inventory",
            table: "warehouse",
            type: "boolean",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "allow_sale",
            schema: "inventory",
            table: "warehouse",
            type: "boolean",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "archived",
            schema: "inventory",
            table: "warehouse",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "code",
            schema: "inventory",
            table: "warehouse",
            type: "text",
            nullable: false,
            defaultValue: "PRINCIPAL");

        migrationBuilder.AddColumn<bool>(
            name: "is_default",
            schema: "inventory",
            table: "warehouse",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "location",
            schema: "inventory",
            table: "warehouse",
            type: "text",
            nullable: true);

        // Backfill existing stores in this migration's transaction before adding unique indexes.
        migrationBuilder.Sql("""
            ALTER TABLE inventory.warehouse NO FORCE ROW LEVEL SECURITY;
            WITH ordered AS (
                SELECT tenant_id, company_id, id, row_number() OVER
                    (PARTITION BY tenant_id, company_id, store_id ORDER BY id) AS n
                FROM inventory.warehouse
            )
            UPDATE inventory.warehouse w SET is_default = (o.n = 1),
                code = CASE WHEN o.n = 1 THEN 'PRINCIPAL' ELSE 'D' || o.n::text END
            FROM ordered o WHERE (w.tenant_id,w.company_id,w.id) = (o.tenant_id,o.company_id,o.id);
            ALTER TABLE catalog.change NO FORCE ROW LEVEL SECURITY;
            INSERT INTO catalog.change (tenant_id, company_id, record_id, store_id, entity, payload)
            SELECT tenant_id, company_id, id, store_id, 'warehouse',
                jsonb_build_object('id', id, 'storeId', store_id, 'code', code, 'name', name,
                    'isDefault', is_default, 'allowSale', allow_sale, 'active', active, 'location', location)
            FROM inventory.warehouse;
            ALTER TABLE catalog.change FORCE ROW LEVEL SECURITY;
            ALTER TABLE inventory.warehouse FORCE ROW LEVEL SECURITY;
            """);

        migrationBuilder.AddUniqueConstraint(
            name: "AK_warehouse_tenant_id_company_id_store_id_id",
            schema: "inventory",
            table: "warehouse",
            columns: new[] { "tenant_id", "company_id", "store_id", "id" });

        migrationBuilder.AddUniqueConstraint(
            name: "AK_product_variant_tenant_id_company_id_product_id_id",
            schema: "catalog",
            table: "product_variant",
            columns: new[] { "tenant_id", "company_id", "product_id", "id" });

        migrationBuilder.CreateTable(
            name: "balance",
            schema: "inventory",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                reserved = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                blocked = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                location = table.Column<string>(type: "text", nullable: true),
                last_movement_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_balance", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_available", "reserved >= 0 AND blocked >= 0 AND quantity >= reserved + blocked");
                table.ForeignKey(
                    name: "FK_balance_product_variant_tenant_id_company_id_product_id_var~",
                    columns: x => new { x.tenant_id, x.company_id, x.product_id, x.variant_id },
                    principalSchema: "catalog",
                    principalTable: "product_variant",
                    principalColumns: new[] { "tenant_id", "company_id", "product_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_balance_warehouse_tenant_id_company_id_store_id_warehouse_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.warehouse_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "document",
            schema: "inventory",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                destination_id = table.Column<Guid>(type: "uuid", nullable: true),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false),
                scope = table.Column<string>(type: "text", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                notes = table.Column<string>(type: "text", nullable: true),
                reference = table.Column<string>(type: "text", nullable: true),
                lines = table.Column<string>(type: "jsonb", nullable: false),
                freeze = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_document", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_document_warehouse_tenant_id_company_id_destination_id",
                    columns: x => new { x.tenant_id, x.company_id, x.destination_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_document_warehouse_tenant_id_company_id_warehouse_id",
                    columns: x => new { x.tenant_id, x.company_id, x.warehouse_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "lot",
            schema: "inventory",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                expiration_date = table.Column<DateOnly>(type: "date", nullable: true),
                manufacturing_date = table.Column<DateOnly>(type: "date", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lot", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_lot_product_variant_tenant_id_company_id_variant_id",
                    columns: x => new { x.tenant_id, x.company_id, x.variant_id },
                    principalSchema: "catalog",
                    principalTable: "product_variant",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "movement",
            schema: "inventory",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_id = table.Column<Guid>(type: "uuid", nullable: false),
                reversal_of = table.Column<Guid>(type: "uuid", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                sku = table.Column<string>(type: "text", nullable: false),
                source_type = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                delta = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                average_cost_after = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                balance_after = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                notes = table.Column<string>(type: "text", nullable: true),
                lots = table.Column<string>(type: "jsonb", nullable: false),
                occurred_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_movement", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_movement", "delta <> 0 AND unit_cost >= 0 AND balance_after >= 0");
                table.ForeignKey(
                    name: "FK_movement_movement_tenant_id_company_id_reversal_of",
                    columns: x => new { x.tenant_id, x.company_id, x.reversal_of },
                    principalSchema: "inventory",
                    principalTable: "movement",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_movement_product_variant_tenant_id_company_id_product_id_va~",
                    columns: x => new { x.tenant_id, x.company_id, x.product_id, x.variant_id },
                    principalSchema: "catalog",
                    principalTable: "product_variant",
                    principalColumns: new[] { "tenant_id", "company_id", "product_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_movement_warehouse_tenant_id_company_id_store_id_warehouse_~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.warehouse_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "store_cost",
            schema: "inventory",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                average = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_store_cost", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_cost", "average >= 0 AND quantity >= 0");
                table.ForeignKey(
                    name: "FK_store_cost_product_variant_tenant_id_company_id_variant_id",
                    columns: x => new { x.tenant_id, x.company_id, x.variant_id },
                    principalSchema: "catalog",
                    principalTable: "product_variant",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_store_cost_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "lot_balance",
            schema: "inventory",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                reserved = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lot_balance", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_lot_available", "reserved >= 0 AND quantity >= reserved");
                table.ForeignKey(
                    name: "FK_lot_balance_lot_tenant_id_company_id_lot_id",
                    columns: x => new { x.tenant_id, x.company_id, x.lot_id },
                    principalSchema: "inventory",
                    principalTable: "lot",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_lot_balance_warehouse_tenant_id_company_id_warehouse_id",
                    columns: x => new { x.tenant_id, x.company_id, x.warehouse_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_warehouse_tenant_id_company_id_store_id",
            schema: "inventory",
            table: "warehouse",
            columns: new[] { "tenant_id", "company_id", "store_id" },
            unique: true,
            filter: "is_default");

        migrationBuilder.CreateIndex(
            name: "IX_warehouse_tenant_id_company_id_store_id_code",
            schema: "inventory",
            table: "warehouse",
            columns: new[] { "tenant_id", "company_id", "store_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_balance_tenant_id_company_id_product_id_variant_id",
            schema: "inventory",
            table: "balance",
            columns: new[] { "tenant_id", "company_id", "product_id", "variant_id" });

        migrationBuilder.CreateIndex(
            name: "IX_balance_tenant_id_company_id_store_id_warehouse_id",
            schema: "inventory",
            table: "balance",
            columns: new[] { "tenant_id", "company_id", "store_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "IX_balance_tenant_id_company_id_warehouse_id_variant_id",
            schema: "inventory",
            table: "balance",
            columns: new[] { "tenant_id", "company_id", "warehouse_id", "variant_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_destination_id",
            schema: "inventory",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "destination_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_kind_number",
            schema: "inventory",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "kind", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_kind_status",
            schema: "inventory",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "kind", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_warehouse_id",
            schema: "inventory",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "IX_lot_tenant_id_company_id_variant_id_code",
            schema: "inventory",
            table: "lot",
            columns: new[] { "tenant_id", "company_id", "variant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_lot_balance_tenant_id_company_id_lot_id",
            schema: "inventory",
            table: "lot_balance",
            columns: new[] { "tenant_id", "company_id", "lot_id" });

        migrationBuilder.CreateIndex(
            name: "IX_lot_balance_tenant_id_company_id_warehouse_id_lot_id",
            schema: "inventory",
            table: "lot_balance",
            columns: new[] { "tenant_id", "company_id", "warehouse_id", "lot_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_movement_tenant_id_company_id_product_id_variant_id",
            schema: "inventory",
            table: "movement",
            columns: new[] { "tenant_id", "company_id", "product_id", "variant_id" });

        migrationBuilder.CreateIndex(
            name: "IX_movement_tenant_id_company_id_reversal_of",
            schema: "inventory",
            table: "movement",
            columns: new[] { "tenant_id", "company_id", "reversal_of" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_movement_tenant_id_company_id_source_id",
            schema: "inventory",
            table: "movement",
            columns: new[] { "tenant_id", "company_id", "source_id" });

        migrationBuilder.CreateIndex(
            name: "IX_movement_tenant_id_company_id_store_id_warehouse_id",
            schema: "inventory",
            table: "movement",
            columns: new[] { "tenant_id", "company_id", "store_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "IX_movement_tenant_id_company_id_variant_id_occurred_at",
            schema: "inventory",
            table: "movement",
            columns: new[] { "tenant_id", "company_id", "variant_id", "occurred_at" });

        migrationBuilder.CreateIndex(
            name: "IX_store_cost_tenant_id_company_id_store_id_variant_id",
            schema: "inventory",
            table: "store_cost",
            columns: new[] { "tenant_id", "company_id", "store_id", "variant_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_store_cost_tenant_id_company_id_variant_id",
            schema: "inventory",
            table: "store_cost",
            columns: new[] { "tenant_id", "company_id", "variant_id" });

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "balance", "store_cost", "lot", "lot_balance", "movement", "document" })
            migrationBuilder.Sql($"""
                ALTER TABLE inventory.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE inventory.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON inventory.{table} USING ({scope}) WITH CHECK ({scope});
                """);
        migrationBuilder.Sql("""
            CREATE FUNCTION inventory.immutable_movement() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Use a reversing movement'; END $$;
            CREATE TRIGGER movement_append_only BEFORE UPDATE OR DELETE ON inventory.movement
            FOR EACH ROW EXECUTE FUNCTION inventory.immutable_movement();
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes inventory enforcement and stock history.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER movement_append_only ON inventory.movement; DROP FUNCTION inventory.immutable_movement();");
        migrationBuilder.DropTable(
            name: "balance",
            schema: "inventory");

        migrationBuilder.DropTable(
            name: "document",
            schema: "inventory");

        migrationBuilder.DropTable(
            name: "lot_balance",
            schema: "inventory");

        migrationBuilder.DropTable(
            name: "movement",
            schema: "inventory");

        migrationBuilder.DropTable(
            name: "store_cost",
            schema: "inventory");

        migrationBuilder.DropTable(
            name: "lot",
            schema: "inventory");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_warehouse_tenant_id_company_id_store_id_id",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropIndex(
            name: "IX_warehouse_tenant_id_company_id_store_id",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropIndex(
            name: "IX_warehouse_tenant_id_company_id_store_id_code",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_product_variant_tenant_id_company_id_product_id_id",
            schema: "catalog",
            table: "product_variant");

        migrationBuilder.DropColumn(
            name: "active",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropColumn(
            name: "allow_sale",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropColumn(
            name: "archived",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropColumn(
            name: "code",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropColumn(
            name: "is_default",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.DropColumn(
            name: "location",
            schema: "inventory",
            table: "warehouse");

        migrationBuilder.CreateIndex(
            name: "IX_warehouse_tenant_id_company_id_store_id",
            schema: "inventory",
            table: "warehouse",
            columns: new[] { "tenant_id", "company_id", "store_id" });
    }
}
