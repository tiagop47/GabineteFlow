using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OnlineBookingPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OnlineBookingPhotos",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    PractitionerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Png = table.Column<byte[]>(type: "bytea", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OnlineBookingPhotos", x => new { x.ClinicId, x.PractitionerId });
                    table.CheckConstraint(
                        "online_booking_photo_published",
                        "NOT \"Published\" OR \"Png\" IS NOT NULL"
                    );
                    table.CheckConstraint(
                        "online_booking_photo_size",
                        "\"Png\" IS NULL OR octet_length(\"Png\") BETWEEN 1 AND 163840"
                    );
                    table.ForeignKey(
                        name: "FK_OnlineBookingPhotos_Practitioners_ClinicId_PractitionerId",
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
            migrationBuilder.DropTable(name: "OnlineBookingPhotos");
        }
    }
}
