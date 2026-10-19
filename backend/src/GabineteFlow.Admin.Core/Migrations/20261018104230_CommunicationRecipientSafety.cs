using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class CommunicationRecipientSafety : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase().Annotation("Npgsql:PostgresExtension:btree_gist", ",,");

            migrationBuilder.CreateTable(
                name: "communication_reservations",
                schema: "admin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(
                        type: "character varying(5)",
                        maxLength: 5,
                        nullable: false
                    ),
                    RecipientKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    ClientKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: true
                    ),
                    EventKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    ReservedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    BlockedUntil = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_communication_reservations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_communication_reservations_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalSchema: "admin",
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_communication_reservations_OrganizationId_Channel_ClientKey~",
                schema: "admin",
                table: "communication_reservations",
                columns: new[] { "OrganizationId", "Channel", "ClientKey", "EventKey" },
                unique: true
            );
            // SQL constraints cover writers in every process, not just this service.
            migrationBuilder.Sql(
                """
                ALTER TABLE admin.communication_reservations
                  ADD CONSTRAINT communication_reservation_valid CHECK
                    ("Channel" IN ('sms', 'email') AND "BlockedUntil" >= "ReservedAt" + interval '60 seconds'),
                  ADD CONSTRAINT communication_recipient_cooldown EXCLUDE USING gist
                    ("OrganizationId" WITH =, "Channel" WITH =, "RecipientKey" WITH =,
                     tstzrange("ReservedAt", "BlockedUntil", '[)') WITH &&),
                  ADD CONSTRAINT communication_client_cooldown EXCLUDE USING gist
                    ("OrganizationId" WITH =, "Channel" WITH =, "ClientKey" WITH =,
                     tstzrange("ReservedAt", "BlockedUntil", '[)') WITH &&);
                """
            );

            migrationBuilder.CreateIndex(
                name: "IX_communication_reservations_OrganizationId_Channel_Recipient~",
                schema: "admin",
                table: "communication_reservations",
                columns: new[] { "OrganizationId", "Channel", "RecipientKey", "EventKey" },
                unique: true
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "communication_reservations", schema: "admin");

            // btree_gist is also used by operational scheduling; never remove it here.
        }
    }
}
