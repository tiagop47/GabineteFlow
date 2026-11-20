using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ClinicalRecordIdempotency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ClinicalRecordSubmissions",
                columns: table => new
                {
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    KeyHash = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    RequestHash = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    ClinicalRecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false,
                        defaultValueSql: "now()"
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_ClinicalRecordSubmissions",
                        x => new
                        {
                            x.ClinicId,
                            x.ActorId,
                            x.KeyHash,
                        }
                    );
                    table.ForeignKey(
                        name: "FK_ClinicalRecordSubmissions_ClinicalRecords_ClinicId_Clinical~",
                        columns: x => new { x.ClinicId, x.ClinicalRecordId },
                        principalTable: "ClinicalRecords",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ClinicalRecordSubmissions_ClinicId_ClinicalRecordId",
                table: "ClinicalRecordSubmissions",
                columns: new[] { "ClinicId", "ClinicalRecordId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_ClinicalRecordSubmissions_CreatedAt",
                table: "ClinicalRecordSubmissions",
                column: "CreatedAt"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ClinicalRecordSubmissions");
        }
    }
}
