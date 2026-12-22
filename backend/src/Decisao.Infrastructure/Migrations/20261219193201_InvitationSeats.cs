using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219193201_InvitationSeats : Migration
{
    /// <inheritdoc />
    /// <remarks>Includes outstanding invitations in seat accounting.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "seat_claim",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                invitation = table.Column<bool>(type: "boolean", nullable: false),
                source_id = table.Column<Guid>(type: "uuid", nullable: false),
                subject_key = table.Column<string>(type: "text", nullable: false),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_seat_claim", x => new { x.tenant_id, x.company_id, x.invitation, x.source_id });
                table.ForeignKey(
                    name: "FK_seat_claim_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_seat_claim_tenant_id_subject_key_expires_at",
            schema: "saas",
            table: "seat_claim",
            columns: new[] { "tenant_id", "subject_key", "expires_at" });

        migrationBuilder.Sql("""
            -- Backfill must see all memberships or fail instead of undercounting.
            DO $$ BEGIN
                IF row_security_active('identity.company_user') OR row_security_active('identity.invitation') THEN
                    RAISE EXCEPTION 'The migration role needs visibility of all membership and invitation rows.';
                END IF;
            END $$;
            LOCK TABLE identity.company_user, identity.invitation IN SHARE ROW EXCLUSIVE MODE;
            CREATE FUNCTION saas.seat_key(t uuid, mail text) RETURNS text
                LANGUAGE sql IMMUTABLE STRICT AS $$
                    SELECT encode(sha256(convert_to(t::text || ':' || mail, 'UTF8')), 'hex')
                $$;
            INSERT INTO saas.seat_claim(tenant_id,company_id,invitation,source_id,subject_key,expires_at)
                SELECT u.tenant_id,u.company_id,false,u.user_id,saas.seat_key(u.tenant_id,a.email),NULL
                FROM identity.company_user u JOIN identity.account a ON a.id=u.user_id WHERE u.active
                UNION ALL
                SELECT tenant_id,company_id,true,id,saas.seat_key(tenant_id,email),expires_at
                FROM identity.invitation WHERE accepted_at IS NULL AND revoked_at IS NULL AND expires_at > now();

            ALTER TABLE saas.seat_claim ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.seat_claim FORCE ROW LEVEL SECURITY;
            CREATE POLICY seat_count ON saas.seat_claim FOR SELECT USING
                (tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid);
            CREATE POLICY seat_write ON saas.seat_claim FOR ALL USING
                (tenant_id = nullif(current_setting('app.tenant_id', true),'')::uuid AND
                 company_id = nullif(current_setting('app.company_id', true),'')::uuid AND pg_trigger_depth() > 0);

            CREATE FUNCTION saas.sync_seat() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                pending boolean := TG_TABLE_NAME = 'invitation';
                source uuid;
                subject text;
                expiry timestamptz;
                capacity integer;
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
                SELECT user_limit INTO capacity FROM saas.subscription WHERE tenant_id=NEW.tenant_id;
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
            END $$;
            CREATE TRIGGER seat_member AFTER INSERT OR UPDATE OF active ON identity.company_user
                FOR EACH ROW EXECUTE FUNCTION saas.sync_seat();
            CREATE TRIGGER seat_invite AFTER INSERT OR UPDATE OF expires_at,accepted_at,revoked_at ON identity.invitation
                FOR EACH ROW EXECUTE FUNCTION saas.sync_seat();
            """);
    }

    /// <inheritdoc />
    /// <remarks>Restores the capacity rules that predate invitation reservations.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER seat_member ON identity.company_user;
            DROP TRIGGER seat_invite ON identity.invitation;
            DROP FUNCTION saas.sync_seat();
            DROP FUNCTION saas.seat_key(uuid,text);
            """);
        migrationBuilder.DropTable(
            name: "seat_claim",
            schema: "saas");
    }
}
