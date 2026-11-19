using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PatientPortalEmailLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PatientPortalLinks",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContactHash = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    TokenHash = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: true
                    ),
                    ProtectedEmail = table.Column<string>(type: "text", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ResendAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatientPortalLinks", x => new { x.ClinicId, x.ContactHash });
                    table.ForeignKey(
                        name: "FK_PatientPortalLinks_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientPortalLinks_ClinicId_TokenHash",
                table: "PatientPortalLinks",
                columns: new[] { "ClinicId", "TokenHash" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientPortalLinks_ExpiresAt",
                table: "PatientPortalLinks",
                column: "ExpiresAt"
            );

            migrationBuilder.Sql(
                """
                INSERT INTO "AspNetRoles" ("Id", "Name", "NormalizedName")
                VALUES ('patient-portal-role-v1', 'Patient', 'PATIENT')
                ON CONFLICT ("NormalizedName") DO NOTHING;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PatientPortalLinks");

            migrationBuilder.Sql(
                """
                DELETE FROM "AspNetRoles"
                WHERE "Id" = 'patient-portal-role-v1'
                  AND NOT EXISTS (
                    SELECT 1 FROM "AspNetUserRoles" WHERE "RoleId" = 'patient-portal-role-v1'
                  );
                """
            );
        }
    }
}
