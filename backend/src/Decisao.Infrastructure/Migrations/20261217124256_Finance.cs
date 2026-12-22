using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217124256_Finance : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds accounts, titles, installments and journal entries.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "finance");

        migrationBuilder.AddColumn<Guid>(
            name: "financial_category_id",
            schema: "purchasing",
            table: "document",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "account",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                bank_code = table.Column<string>(type: "text", nullable: true),
                bank_name = table.Column<string>(type: "text", nullable: true),
                agency = table.Column<string>(type: "text", nullable: true),
                account_number = table.Column<string>(type: "text", nullable: true),
                pix_key = table.Column<string>(type: "text", nullable: true),
                opening_balance = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                opening_date = table.Column<DateOnly>(type: "date", nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_account_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_account_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "category",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: true),
                name = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                dre_group = table.Column<string>(type: "text", nullable: true),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_category", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_category_category_tenant_id_company_id_parent_id",
                    columns: x => new { x.tenant_id, x.company_id, x.parent_id },
                    principalSchema: "finance",
                    principalTable: "category",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_category_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "cost_center",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: true),
                name = table.Column<string>(type: "text", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cost_center", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_cost_center_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ledger_pair",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                event_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                debit = table.Column<string>(type: "text", nullable: false),
                credit = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ledger_pair", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_pair", "amount > 0 AND debit <> credit");
                table.ForeignKey(
                    name: "FK_ledger_pair_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ledger_pair_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "title",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false),
                receipt_id = table.Column<Guid>(type: "uuid", nullable: true),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                kind = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: false),
                document_number = table.Column<string>(type: "text", nullable: true),
                notes = table.Column<string>(type: "text", nullable: true),
                issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                competence_date = table.Column<DateOnly>(type: "date", nullable: false),
                total_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                cancel_reason = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_title", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_title", "total_amount > 0 AND kind IN ('payable','receivable')");
                table.ForeignKey(
                    name: "FK_title_category_tenant_id_company_id_category_id",
                    columns: x => new { x.tenant_id, x.company_id, x.category_id },
                    principalSchema: "finance",
                    principalTable: "category",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_title_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_title_cost_center_tenant_id_company_id_cost_center_id",
                    columns: x => new { x.tenant_id, x.company_id, x.cost_center_id },
                    principalSchema: "finance",
                    principalTable: "cost_center",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_title_document_tenant_id_company_id_receipt_id",
                    columns: x => new { x.tenant_id, x.company_id, x.receipt_id },
                    principalSchema: "purchasing",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_title_partner_tenant_id_company_id_partner_id",
                    columns: x => new { x.tenant_id, x.company_id, x.partner_id },
                    principalSchema: "catalog",
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_title_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "installment",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                title_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_method_id = table.Column<Guid>(type: "uuid", nullable: true),
                number = table.Column<int>(type: "integer", nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                paid = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                credited = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                cancelled = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_installment", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_installment", "amount > 0 AND paid >= 0 AND credited >= 0 AND paid + credited <= amount AND (NOT cancelled OR paid = 0)");
                table.ForeignKey(
                    name: "FK_installment_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_installment_payment_method_tenant_id_company_id_payment_met~",
                    columns: x => new { x.tenant_id, x.company_id, x.payment_method_id },
                    principalSchema: "catalog",
                    principalTable: "payment_method",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_installment_title_tenant_id_company_id_title_id",
                    columns: x => new { x.tenant_id, x.company_id, x.title_id },
                    principalSchema: "finance",
                    principalTable: "title",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "cash_entry",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                installment_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                reversal_of = table.Column<Guid>(type: "uuid", nullable: true),
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                description = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                delta = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                principal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                interest = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                fine = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                discount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                fee = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cash_entry", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_cash", "delta <> 0 AND principal > 0 AND interest >= 0 AND fine >= 0 AND discount >= 0 AND fee >= 0");
                table.ForeignKey(
                    name: "FK_cash_entry_account_tenant_id_company_id_account_id",
                    columns: x => new { x.tenant_id, x.company_id, x.account_id },
                    principalSchema: "finance",
                    principalTable: "account",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_cash_entry_cash_entry_tenant_id_company_id_reversal_of",
                    columns: x => new { x.tenant_id, x.company_id, x.reversal_of },
                    principalSchema: "finance",
                    principalTable: "cash_entry",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_cash_entry_category_tenant_id_company_id_category_id",
                    columns: x => new { x.tenant_id, x.company_id, x.category_id },
                    principalSchema: "finance",
                    principalTable: "category",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_cash_entry_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_cash_entry_cost_center_tenant_id_company_id_cost_center_id",
                    columns: x => new { x.tenant_id, x.company_id, x.cost_center_id },
                    principalSchema: "finance",
                    principalTable: "cost_center",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_cash_entry_installment_tenant_id_company_id_installment_id",
                    columns: x => new { x.tenant_id, x.company_id, x.installment_id },
                    principalSchema: "finance",
                    principalTable: "installment",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "bank_line",
            schema: "finance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                fit_id = table.Column<string>(type: "text", nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                entry_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bank_line", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_bank_line_account_tenant_id_company_id_account_id",
                    columns: x => new { x.tenant_id, x.company_id, x.account_id },
                    principalSchema: "finance",
                    principalTable: "account",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_bank_line_cash_entry_tenant_id_company_id_entry_id",
                    columns: x => new { x.tenant_id, x.company_id, x.entry_id },
                    principalSchema: "finance",
                    principalTable: "cash_entry",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_bank_line_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_payment_method_tenant_id_company_id_financial_account_id",
            schema: "catalog",
            table: "payment_method",
            columns: new[] { "tenant_id", "company_id", "financial_account_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_financial_category_id",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "financial_category_id" });

        migrationBuilder.CreateIndex(
            name: "IX_account_tenant_id_company_id_store_id",
            schema: "finance",
            table: "account",
            columns: new[] { "tenant_id", "company_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "IX_bank_line_tenant_id_company_id_account_id_fit_id",
            schema: "finance",
            table: "bank_line",
            columns: new[] { "tenant_id", "company_id", "account_id", "fit_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_bank_line_tenant_id_company_id_entry_id",
            schema: "finance",
            table: "bank_line",
            columns: new[] { "tenant_id", "company_id", "entry_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_account_id_date",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "account_id", "date" });

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_category_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "category_id" });

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_cost_center_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "cost_center_id" });

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_installment_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "installment_id" });

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_operation_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "operation_id" });

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_reversal_of",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "reversal_of" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_category_tenant_id_company_id_code",
            schema: "finance",
            table: "category",
            columns: new[] { "tenant_id", "company_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_category_tenant_id_company_id_parent_id1",
            schema: "finance",
            table: "category",
            columns: new[] { "tenant_id", "company_id", "parent_id" });

        migrationBuilder.CreateIndex(
            name: "IX_cost_center_tenant_id_company_id_code",
            schema: "finance",
            table: "cost_center",
            columns: new[] { "tenant_id", "company_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_installment_tenant_id_company_id_due_date",
            schema: "finance",
            table: "installment",
            columns: new[] { "tenant_id", "company_id", "due_date" });

        migrationBuilder.CreateIndex(
            name: "IX_installment_tenant_id_company_id_payment_method_id",
            schema: "finance",
            table: "installment",
            columns: new[] { "tenant_id", "company_id", "payment_method_id" });

        migrationBuilder.CreateIndex(
            name: "IX_installment_tenant_id_company_id_title_id_number",
            schema: "finance",
            table: "installment",
            columns: new[] { "tenant_id", "company_id", "title_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ledger_pair_tenant_id_company_id_event_id_kind_debit_credit",
            schema: "finance",
            table: "ledger_pair",
            columns: new[] { "tenant_id", "company_id", "event_id", "kind", "debit", "credit" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ledger_pair_tenant_id_company_id_store_id",
            schema: "finance",
            table: "ledger_pair",
            columns: new[] { "tenant_id", "company_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_category_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "category_id" });

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_cost_center_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "cost_center_id" });

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_number",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_partner_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "partner_id" });

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_receipt_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "receipt_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_store_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "store_id" });

        migrationBuilder.AddForeignKey(
            name: "FK_document_category_tenant_id_company_id_financial_category_id",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "financial_category_id" },
            principalSchema: "finance",
            principalTable: "category",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_payment_method_account_tenant_id_company_id_financial_accou~",
            schema: "catalog",
            table: "payment_method",
            columns: new[] { "tenant_id", "company_id", "financial_account_id" },
            principalSchema: "finance",
            principalTable: "account",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        // Upgrade all companies before enabling the policies on the new tables.
        migrationBuilder.Sql("""
            ALTER TABLE purchasing.payable NO FORCE ROW LEVEL SECURITY;
            ALTER TABLE purchasing.document NO FORCE ROW LEVEL SECURITY;
            INSERT INTO finance.title(tenant_id,company_id,id,receipt_id,store_id,partner_id,number,kind,
                description,document_number,issue_date,competence_date,total_amount,status,cancel_reason)
            SELECT d.tenant_id,d.company_id,d.id,d.id,d.store_id,d.supplier_id,d.number,'payable',
                'Compra REC-' || to_char(d.number,'FM000000'),d.invoice_number,
                coalesce(d.invoice_date,(d.received_at AT TIME ZONE 'America/Sao_Paulo')::date,d.issue_date),
                coalesce(d.invoice_date,(d.received_at AT TIME ZONE 'America/Sao_Paulo')::date,d.issue_date),d.total,
                CASE WHEN d.status='returned' THEN 'credited' WHEN d.status='cancelled' THEN 'cancelled'
                     WHEN s.paid=d.total THEN 'paid' WHEN s.paid>0 THEN 'partial' ELSE 'open' END,d.cancel_reason
            FROM purchasing.document d JOIN
                (SELECT tenant_id,company_id,receipt_id,sum(paid) paid FROM purchasing.payable GROUP BY 1,2,3) s
                ON (s.tenant_id,s.company_id,s.receipt_id)=(d.tenant_id,d.company_id,d.id);
            INSERT INTO finance.installment(tenant_id,company_id,id,title_id,number,due_date,amount,paid,credited,cancelled)
            SELECT tenant_id,company_id,id,receipt_id,number,due_date,amount,paid,credited,cancelled FROM purchasing.payable;
            INSERT INTO finance.ledger_pair(tenant_id,company_id,id,event_id,store_id,actor_id,correlation_id,date,kind,debit,credit,amount)
            SELECT t.tenant_id,t.company_id,uuidv7(),t.id,t.store_id,d.actor_id,t.id,t.competence_date,
                'recognition','inventory','payable',t.total_amount
            FROM finance.title t JOIN purchasing.document d USING (tenant_id,company_id,id);
            INSERT INTO finance.ledger_pair(tenant_id,company_id,id,event_id,store_id,actor_id,correlation_id,date,kind,debit,credit,amount)
            SELECT t.tenant_id,t.company_id,uuidv7(),t.id,t.store_id,d.actor_id,t.id,
                coalesce((d.cancelled_at AT TIME ZONE 'America/Sao_Paulo')::date,t.competence_date),
                'cancel','payable','inventory',t.total_amount
            FROM finance.title t JOIN purchasing.document d USING (tenant_id,company_id,id)
            WHERE t.status IN ('cancelled','credited');
            ALTER TABLE purchasing.payable FORCE ROW LEVEL SECURITY;
            ALTER TABLE purchasing.document FORCE ROW LEVEL SECURITY;
            CREATE TRIGGER cash_append_only BEFORE UPDATE OR DELETE ON finance.cash_entry
                FOR EACH ROW EXECUTE FUNCTION inventory.immutable_movement();
            CREATE TRIGGER pairs_append_only BEFORE UPDATE OR DELETE ON finance.ledger_pair
                FOR EACH ROW EXECUTE FUNCTION inventory.immutable_movement();
            """);
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "account", "category", "cost_center", "title", "installment", "cash_entry", "bank_line", "ledger_pair" })
            migrationBuilder.Sql($"""
                ALTER TABLE finance.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE finance.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON finance.{table} USING ({scope}) WITH CHECK ({scope});
                """);
    }

    /// <inheritdoc />
    /// <remarks>Removes financial relationships and the associated posting history.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_document_category_tenant_id_company_id_financial_category_id",
            schema: "purchasing",
            table: "document");

        migrationBuilder.DropForeignKey(
            name: "FK_payment_method_account_tenant_id_company_id_financial_accou~",
            schema: "catalog",
            table: "payment_method");

        migrationBuilder.DropTable(
            name: "bank_line",
            schema: "finance");

        migrationBuilder.DropTable(
            name: "ledger_pair",
            schema: "finance");

        migrationBuilder.DropTable(
            name: "cash_entry",
            schema: "finance");

        migrationBuilder.DropTable(
            name: "account",
            schema: "finance");

        migrationBuilder.DropTable(
            name: "installment",
            schema: "finance");

        migrationBuilder.DropTable(
            name: "title",
            schema: "finance");

        migrationBuilder.DropTable(
            name: "category",
            schema: "finance");

        migrationBuilder.DropTable(
            name: "cost_center",
            schema: "finance");

        migrationBuilder.DropIndex(
            name: "IX_payment_method_tenant_id_company_id_financial_account_id",
            schema: "catalog",
            table: "payment_method");

        migrationBuilder.DropIndex(
            name: "IX_document_tenant_id_company_id_financial_category_id",
            schema: "purchasing",
            table: "document");

        migrationBuilder.DropColumn(
            name: "financial_category_id",
            schema: "purchasing",
            table: "document");
    }
}
