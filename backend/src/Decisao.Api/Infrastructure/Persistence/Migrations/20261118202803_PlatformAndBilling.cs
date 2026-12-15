using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlatformAndBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "blocked_at",
                table: "custom_user",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "blocked_reason",
                table: "custom_user",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "blocked_at",
                table: "company",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "blocked_reason",
                table: "company",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "payment_event",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    external_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    topic = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    resource_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payment_event", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "plan",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    price = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    max_users = table.Column<int>(type: "integer", nullable: true),
                    max_stores = table.Column<int>(type: "integer", nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    @public = table.Column<bool>(name: "public", type: "boolean", nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plan", x => x.id);
                    table.CheckConstraint("ck_plan_default", "(NOT is_default) OR (active AND public)");
                    table.CheckConstraint("ck_plan_max_stores", "(max_stores IS NULL) OR (max_stores >= 1)");
                    table.CheckConstraint("ck_plan_max_users", "(max_users IS NULL) OR (max_users >= 1)");
                    table.CheckConstraint("ck_plan_price", "price >= (0)::numeric");
                });

            migrationBuilder.CreateTable(
                name: "platform_account",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    password_hash = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    totp_secret = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    totp_enabled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    totp_last_step = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    failed_login_count = table.Column<int>(type: "integer", nullable: false),
                    locked_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_login_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_platform_account", x => x.id);
                    table.CheckConstraint("ck_platform_account_role", "(role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text])");
                    table.CheckConstraint("ck_platform_account_status", "(status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text])");
                });

            migrationBuilder.CreateTable(
                name: "invoice",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    company_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    period_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    discount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    credit_applied = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    refunded = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    paid_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    due_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    paid_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    payment_method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    mp_payment_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    pending_payment_id = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    due_soon_sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    overdue_sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    read_only_sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice", x => x.id);
                    table.CheckConstraint("ck_invoice_amounts", "(amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric)");
                    table.CheckConstraint("ck_invoice_status", "(status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text])");
                    table.ForeignKey(
                        name: "fk_invoice_plan_id",
                        column: x => x.plan_id,
                        principalTable: "plan",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "subscription",
                columns: table => new
                {
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    trial_ends_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    period_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    period_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    next_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_paid_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    discount_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    discount_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription", x => x.company_id);
                    table.CheckConstraint("ck_subscription_discount", "(discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric))");
                    table.CheckConstraint("ck_subscription_status", "(status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text])");
                    table.ForeignKey(
                        name: "fk_subscription_company_id",
                        column: x => x.company_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_subscription_next_plan_id",
                        column: x => x.next_plan_id,
                        principalTable: "plan",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_subscription_plan_id",
                        column: x => x.plan_id,
                        principalTable: "plan",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "platform_audit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    target_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    target_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_platform_audit", x => x.id);
                    table.ForeignKey(
                        name: "fk_platform_audit_account_id",
                        column: x => x.account_id,
                        principalTable: "platform_account",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "platform_session",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    family_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    user_agent = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_platform_session", x => x.id);
                    table.ForeignKey(
                        name: "fk_platform_session_account_id",
                        column: x => x.account_id,
                        principalTable: "platform_account",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "company_credit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_company_credit", x => x.id);
                    table.CheckConstraint("ck_company_credit_amount", "amount <> (0)::numeric");
                    table.ForeignKey(
                        name: "fk_company_credit_account_id",
                        column: x => x.account_id,
                        principalTable: "platform_account",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_company_credit_company_id",
                        column: x => x.company_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_company_credit_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoice",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "invoice_refund",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    mp_refund_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_refund", x => x.id);
                    table.CheckConstraint("ck_invoice_refund_amount", "amount > (0)::numeric");
                    table.ForeignKey(
                        name: "fk_invoice_refund_account_id",
                        column: x => x.account_id,
                        principalTable: "platform_account",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_invoice_refund_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoice",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_company_credit_account_id",
                table: "company_credit",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_company_credit_company_id",
                table: "company_credit",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_company_credit_invoice_id",
                table: "company_credit",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_company_id",
                table: "invoice",
                columns: new[] { "company_id", "period_start" });

            migrationBuilder.CreateIndex(
                name: "ix_invoice_mp_payment_id",
                table: "invoice",
                column: "mp_payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_plan_id",
                table: "invoice",
                column: "plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_status",
                table: "invoice",
                columns: new[] { "status", "due_at" });

            migrationBuilder.CreateIndex(
                name: "uq_invoice_number",
                table: "invoice",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_invoice_period",
                table: "invoice",
                columns: new[] { "company_id", "period_start" },
                unique: true,
                filter: "(status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text])");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_refund_account_id",
                table: "invoice_refund",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_refund_invoice_id",
                table: "invoice_refund",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "uq_payment_event_external_id",
                table: "payment_event",
                columns: new[] { "provider", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_plan_code",
                table: "plan",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_plan_default",
                table: "plan",
                column: "is_default",
                unique: true,
                filter: "is_default");

            migrationBuilder.CreateIndex(
                name: "uq_platform_account_email",
                table: "platform_account",
                column: "email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_platform_audit_account_id",
                table: "platform_audit",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_platform_audit_created_at",
                table: "platform_audit",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_platform_audit_target",
                table: "platform_audit",
                columns: new[] { "target_type", "target_id" });

            migrationBuilder.CreateIndex(
                name: "ix_platform_session_account_id",
                table: "platform_session",
                column: "account_id",
                filter: "revoked_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_platform_session_family_id",
                table: "platform_session",
                column: "family_id");

            migrationBuilder.CreateIndex(
                name: "uq_platform_session_token_hash",
                table: "platform_session",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscription_next_plan_id",
                table: "subscription",
                column: "next_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_plan_id",
                table: "subscription",
                column: "plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_status",
                table: "subscription",
                column: "status");

            // The starting plans of the Go API (20261117010727_plans.sql), with its ids; prices and
            // limits are edited in the admin. Essencial is the one of the signup.
            migrationBuilder.Sql("""
                insert into plan (id, code, name, description, price, max_users, max_stores, active, public, is_default, sort_order, created_at) values
                  ('01a1f000-0000-7000-8000-000000000001', 'essencial', 'Essencial', 'Para começar: uma loja e poucos usuários', 79.90, 3, 1, true, true, true, 1, now()),
                  ('01a1f000-0000-7000-8000-000000000002', 'profissional', 'Profissional', 'Para a loja que cresce, com filiais', 149.90, 10, 3, true, true, false, 2, now()),
                  ('01a1f000-0000-7000-8000-000000000003', 'empresarial', 'Empresarial', 'Sem limite de usuários nem de lojas', 299.90, null, null, true, true, false, 3, now());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "company_credit");

            migrationBuilder.DropTable(
                name: "invoice_refund");

            migrationBuilder.DropTable(
                name: "payment_event");

            migrationBuilder.DropTable(
                name: "platform_audit");

            migrationBuilder.DropTable(
                name: "platform_session");

            migrationBuilder.DropTable(
                name: "subscription");

            migrationBuilder.DropTable(
                name: "invoice");

            migrationBuilder.DropTable(
                name: "platform_account");

            migrationBuilder.DropTable(
                name: "plan");

            migrationBuilder.DropColumn(
                name: "blocked_at",
                table: "custom_user");

            migrationBuilder.DropColumn(
                name: "blocked_reason",
                table: "custom_user");

            migrationBuilder.DropColumn(
                name: "blocked_at",
                table: "company");

            migrationBuilder.DropColumn(
                name: "blocked_reason",
                table: "company");
        }
    }
}
