using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PractitionerAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PractitionerAvailability",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    PractitionerId = table.Column<Guid>(type: "uuid", nullable: false),
                    TimeZone = table.Column<string>(
                        type: "character varying(80)",
                        maxLength: 80,
                        nullable: false
                    ),
                    Enforced = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    WindowsJson = table.Column<string>(type: "jsonb", nullable: false),
                    ClosedDatesJson = table.Column<string>(type: "jsonb", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_PractitionerAvailability",
                        x => new { x.ClinicId, x.PractitionerId }
                    );
                    table.ForeignKey(
                        name: "FK_PractitionerAvailability_Practitioners_ClinicId_Practitione~",
                        columns: x => new { x.ClinicId, x.PractitionerId },
                        principalTable: "Practitioners",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PractitionerAvailability");
        }
    }
}
