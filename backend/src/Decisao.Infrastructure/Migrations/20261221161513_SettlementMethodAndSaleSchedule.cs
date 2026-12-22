using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261221161513_SettlementMethodAndSaleSchedule : Migration
{
    /// <inheritdoc />
    /// <remarks>Preserves settlement method identity and the reviewed installment split.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "payment_schedule",
            schema: "sales",
            table: "sale",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "payment_method_id",
            schema: "finance",
            table: "cash_entry",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "payment_method_name",
            schema: "finance",
            table: "cash_entry",
            type: "text",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_payment_method_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "payment_method_id" });

        migrationBuilder.AddForeignKey(
            name: "FK_cash_entry_payment_method_tenant_id_company_id_payment_meth~",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "payment_method_id" },
            principalSchema: "catalog",
            principalTable: "payment_method",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    /// <remarks>Removes the new settlement relationships and schedule data.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_cash_entry_payment_method_tenant_id_company_id_payment_meth~",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropIndex(
            name: "IX_cash_entry_tenant_id_company_id_payment_method_id",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropColumn(
            name: "payment_schedule",
            schema: "sales",
            table: "sale");

        migrationBuilder.DropColumn(
            name: "payment_method_id",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropColumn(
            name: "payment_method_name",
            schema: "finance",
            table: "cash_entry");
    }
}
