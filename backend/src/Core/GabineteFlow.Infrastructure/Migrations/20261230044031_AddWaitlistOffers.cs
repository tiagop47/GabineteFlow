using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWaitlistOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_WaitlistEntries_ClinicId_Id",
                table: "WaitlistEntries",
                columns: new[] { "ClinicId", "Id" }
            );

            migrationBuilder.CreateTable(
                name: "WaitlistOffers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    WaitlistEntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    VacancyId = table.Column<Guid>(type: "uuid", nullable: true),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    PractitionerId = table.Column<Guid>(type: "uuid", nullable: false),
                    EquipmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    StartsAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(
                        type: "character varying(12)",
                        maxLength: 12,
                        nullable: false
                    ),
                    CreatedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ClaimedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    DeclinedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmailDeliveryStatus = table.Column<string>(
                        type: "character varying(16)",
                        maxLength: 16,
                        nullable: false
                    ),
                    EmailSentAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WaitlistOffers", x => x.Id);
                    table.UniqueConstraint("AK_WaitlistOffers_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint(
                        "waitlist_offer_email",
                        "\"EmailDeliveryStatus\" IN ('NotAttempted','Sent','Failed','NoEmail')\nAND (\"EmailDeliveryStatus\" = 'Sent') = (\"EmailSentAtUtc\" IS NOT NULL)"
                    );
                    table.CheckConstraint(
                        "waitlist_offer_state",
                        "\"Status\" IN ('Pending','Claimed','Declined','Expired','Cancelled')\nAND (\"Status\" = 'Claimed') = (\"AppointmentId\" IS NOT NULL)\nAND (\"Status\" = 'Claimed') = (\"ClaimedAtUtc\" IS NOT NULL)\nAND (\"Status\" = 'Declined') = (\"DeclinedAtUtc\" IS NOT NULL)"
                    );
                    table.CheckConstraint(
                        "waitlist_offer_window",
                        " \"EndsAt\" > \"StartsAt\" AND \"ExpiresAtUtc\" > \"CreatedAtUtc\" AND \"ExpiresAtUtc\" <= \"StartsAt\" "
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistOffers_Appointments_ClinicId_AppointmentId",
                        columns: x => new { x.ClinicId, x.AppointmentId },
                        principalTable: "Appointments",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistOffers_Appointments_ClinicId_VacancyId",
                        columns: x => new { x.ClinicId, x.VacancyId },
                        principalTable: "Appointments",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistOffers_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistOffers_Equipment_ClinicId_EquipmentId",
                        columns: x => new { x.ClinicId, x.EquipmentId },
                        principalTable: "Equipment",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistOffers_Practitioners_ClinicId_PractitionerId",
                        columns: x => new { x.ClinicId, x.PractitionerId },
                        principalTable: "Practitioners",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistOffers_Services_ClinicId_ServiceId",
                        columns: x => new { x.ClinicId, x.ServiceId },
                        principalTable: "Services",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_WaitlistOffers_WaitlistEntries_ClinicId_WaitlistEntryId",
                        columns: x => new { x.ClinicId, x.WaitlistEntryId },
                        principalTable: "WaitlistEntries",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_AppointmentId",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "AppointmentId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_EquipmentId",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "EquipmentId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_PractitionerId",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "PractitionerId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_ServiceId",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "ServiceId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_Status_ExpiresAtUtc",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "Status", "ExpiresAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_VacancyId",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "VacancyId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_WaitlistEntryId_CreatedAtUtc",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "WaitlistEntryId", "CreatedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistOffers_ClinicId_WaitlistEntryId_PractitionerId_Star~",
                table: "WaitlistOffers",
                columns: new[] { "ClinicId", "WaitlistEntryId", "PractitionerId", "StartsAt" },
                unique: true,
                filter: "\"Status\" = 'Pending'"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "WaitlistOffers");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_WaitlistEntries_ClinicId_Id",
                table: "WaitlistEntries"
            );
        }
    }
}
