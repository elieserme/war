using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261221154118_SaleConditions : Migration
{
    /// <inheritdoc />
    /// <remarks>Links a sale to its commercial conditions and proposed schedule.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "delivery_date",
            schema: "sales",
            table: "sale",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "payment_term_id",
            schema: "sales",
            table: "sale",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_payment_term_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "payment_term_id" });

        migrationBuilder.AddForeignKey(
            name: "FK_sale_payment_term_tenant_id_company_id_payment_term_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "payment_term_id" },
            principalSchema: "catalog",
            principalTable: "payment_term",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    /// <remarks>Removes the sale condition relationship and its saved proposal.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_sale_payment_term_tenant_id_company_id_payment_term_id",
            schema: "sales",
            table: "sale");

        migrationBuilder.DropIndex(
            name: "IX_sale_tenant_id_company_id_payment_term_id",
            schema: "sales",
            table: "sale");

        migrationBuilder.DropColumn(
            name: "delivery_date",
            schema: "sales",
            table: "sale");

        migrationBuilder.DropColumn(
            name: "payment_term_id",
            schema: "sales",
            table: "sale");
    }
}
