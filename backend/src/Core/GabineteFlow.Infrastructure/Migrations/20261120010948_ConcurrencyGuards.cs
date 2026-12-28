using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ConcurrencyGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "XdContactStates",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "Clinics",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "CashMovements",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "XdSyncLeases",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    AcquiredAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ExpiresAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_XdSyncLeases", x => new { x.OrganizationId, x.ConnectionId });
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_ClinicId_IdempotencyKey",
                table: "CashMovements",
                columns: new[] { "ClinicId", "IdempotencyKey" },
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_XdSyncLeases_ExpiresAt",
                table: "XdSyncLeases",
                column: "ExpiresAt"
            );

            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION gf_prevent_erased_xd_customer_link()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM "ErasedXdCustomers" e
                        WHERE e."OrganizationId" = NEW."OrganizationId"
                          AND e."ConnectionId" = NEW."ConnectionId"
                          AND e."CustomerId" = NEW."CustomerId"
                    ) THEN
                        RAISE EXCEPTION 'Erased XD customer cannot be re-linked.'
                            USING ERRCODE = '23514', CONSTRAINT = 'customer_reference_not_erased';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER trg_customer_references_prevent_erased
                BEFORE INSERT OR UPDATE ON "CustomerReferences"
                FOR EACH ROW
                EXECUTE FUNCTION gf_prevent_erased_xd_customer_link();
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS trg_customer_references_prevent_erased ON "CustomerReferences";
                DROP FUNCTION IF EXISTS gf_prevent_erased_xd_customer_link();
                """
            );

            migrationBuilder.DropTable(name: "XdSyncLeases");

            migrationBuilder.DropIndex(
                name: "IX_CashMovements_ClinicId_IdempotencyKey",
                table: "CashMovements"
            );

            migrationBuilder.DropColumn(name: "Version", table: "XdContactStates");

            migrationBuilder.DropColumn(name: "Version", table: "Clinics");

            migrationBuilder.DropColumn(name: "IdempotencyKey", table: "CashMovements");
        }
    }
}
