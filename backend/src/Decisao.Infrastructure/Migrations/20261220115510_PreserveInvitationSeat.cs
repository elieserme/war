using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220115510_PreserveInvitationSeat : Migration
{
    /// <inheritdoc />
    /// <remarks>Preserves valid reservations when purchased capacity expires.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // EF may update the invitation before inserting the membership. Keep the
        // reservation through both statements so a transfer never needs a free seat.
        migrationBuilder.Sql("""
            DROP TRIGGER seat_invite ON identity.invitation;
            CREATE TRIGGER seat_invite AFTER INSERT OR UPDATE OF expires_at,accepted_at,revoked_at ON identity.invitation
                FOR EACH ROW WHEN (NEW.accepted_at IS NULL) EXECUTE FUNCTION saas.sync_seat();
            CREATE CONSTRAINT TRIGGER seat_invite_accepted
                AFTER INSERT OR UPDATE OF expires_at,accepted_at,revoked_at ON identity.invitation
                DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW WHEN (NEW.accepted_at IS NOT NULL) EXECUTE FUNCTION saas.sync_seat();
            """);
    }

    /// <inheritdoc />
    /// <remarks>Restores the previous treatment of pending invitations.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER seat_invite_accepted ON identity.invitation;
            DROP TRIGGER seat_invite ON identity.invitation;
            CREATE TRIGGER seat_invite AFTER INSERT OR UPDATE OF expires_at,accepted_at,revoked_at ON identity.invitation
                FOR EACH ROW EXECUTE FUNCTION saas.sync_seat();
            """);
    }
}
