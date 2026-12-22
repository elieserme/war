using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261218093036_NfceDispatch : Migration
{
    /// <inheritdoc />
    /// <remarks>Extends the dispatch queue to retail documents.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_dispatch",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.AddCheckConstraint(
            name: "ck_dispatch",
            schema: "fiscal",
            table: "dispatch",
            sql: "status IN ('pending','lookup','authorized','rejected','review') AND attempts BETWEEN 0 AND 8 AND ((access_key ~ '^[0-9]{20}55[0-9]{12}1[0-9]{9}$' AND ((authorizer = 'SVRS' AND left(access_key,2) IN ('11','12','14','15','16','17','22','23','24','25','27','28','32','33','42','53')) OR (authorizer = 'AM' AND left(access_key,2) IN ('13')) OR (authorizer = 'SVAN' AND left(access_key,2) IN ('21')) OR (authorizer = 'PE' AND left(access_key,2) IN ('26')) OR (authorizer = 'BA' AND left(access_key,2) IN ('29')) OR (authorizer = 'MG' AND left(access_key,2) IN ('31')) OR (authorizer = 'SP' AND left(access_key,2) IN ('35')) OR (authorizer = 'PR' AND left(access_key,2) IN ('41')) OR (authorizer = 'RS' AND left(access_key,2) IN ('43')) OR (authorizer = 'MS' AND left(access_key,2) IN ('50')) OR (authorizer = 'MT' AND left(access_key,2) IN ('51')) OR (authorizer = 'GO' AND left(access_key,2) IN ('52')))) OR (authorizer = 'SP65' AND NOT is_return AND access_key ~ '^35[0-9]{18}65[0-9]{12}[19][0-9]{9}$')) AND (status <> 'authorized' OR (protocol IS NOT NULL AND protocol_xml IS NOT NULL))");
    }

    /// <inheritdoc />
    /// <remarks>Restores the constraints that predate retail dispatch.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_dispatch",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.AddCheckConstraint(
            name: "ck_dispatch",
            schema: "fiscal",
            table: "dispatch",
            sql: "status IN ('pending','lookup','authorized','rejected','review') AND attempts BETWEEN 0 AND 8 AND access_key ~ '^[0-9]{20}55[0-9]{12}1[0-9]{9}$' AND ((authorizer = 'SVRS' AND left(access_key,2) IN ('11','12','14','15','16','17','22','23','24','25','27','28','32','33','42','53')) OR (authorizer = 'AM' AND left(access_key,2) IN ('13')) OR (authorizer = 'SVAN' AND left(access_key,2) IN ('21')) OR (authorizer = 'PE' AND left(access_key,2) IN ('26')) OR (authorizer = 'BA' AND left(access_key,2) IN ('29')) OR (authorizer = 'MG' AND left(access_key,2) IN ('31')) OR (authorizer = 'SP' AND left(access_key,2) IN ('35')) OR (authorizer = 'PR' AND left(access_key,2) IN ('41')) OR (authorizer = 'RS' AND left(access_key,2) IN ('43')) OR (authorizer = 'MS' AND left(access_key,2) IN ('50')) OR (authorizer = 'MT' AND left(access_key,2) IN ('51')) OR (authorizer = 'GO' AND left(access_key,2) IN ('52'))) AND (status <> 'authorized' OR (protocol IS NOT NULL AND protocol_xml IS NOT NULL))");
    }
}
