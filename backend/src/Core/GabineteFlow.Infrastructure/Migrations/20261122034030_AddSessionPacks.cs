using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionPacks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SessionPackTemplates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    SessionCount = table.Column<int>(type: "integer", nullable: false),
                    ValidityDays = table.Column<int>(type: "integer", nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SessionPackTemplates", x => x.Id);
                    table.UniqueConstraint(
                        "AK_SessionPackTemplates_ClinicId_Id",
                        x => new { x.ClinicId, x.Id }
                    );
                    table.CheckConstraint(
                        "session_pack_template_sessions",
                        "\"SessionCount\" BETWEEN 1 AND 200"
                    );
                    table.CheckConstraint(
                        "session_pack_template_validity",
                        "\"ValidityDays\" IS NULL OR \"ValidityDays\" BETWEEN 1 AND 3650"
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackTemplates_Articles_ClinicId_ArticleId",
                        columns: x => new { x.ClinicId, x.ArticleId },
                        principalTable: "Articles",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackTemplates_ClinicOrganizations_OrganizationId_Cli~",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackTemplates_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackTemplates_Services_ClinicId_ServiceId",
                        columns: x => new { x.ClinicId, x.ServiceId },
                        principalTable: "Services",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "PatientSessionPacks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                    SaleId = table.Column<Guid>(type: "uuid", nullable: false),
                    SaleLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(
                        type: "character varying(160)",
                        maxLength: 160,
                        nullable: false
                    ),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    GrantedSessions = table.Column<int>(type: "integer", nullable: false),
                    RemainingSessions = table.Column<int>(type: "integer", nullable: false),
                    ConsumedSessions = table.Column<int>(type: "integer", nullable: false),
                    PurchasedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    VoidedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatientSessionPacks", x => x.Id);
                    table.UniqueConstraint(
                        "AK_PatientSessionPacks_ClinicId_Id",
                        x => new { x.ClinicId, x.Id }
                    );
                    table.CheckConstraint("patient_session_pack_consumed", "\"ConsumedSessions\" >= 0");
                    table.CheckConstraint("patient_session_pack_granted", "\"GrantedSessions\" >= 1");
                    table.CheckConstraint("patient_session_pack_remaining", "\"RemainingSessions\" >= 0");
                    table.ForeignKey(
                        name: "FK_PatientSessionPacks_ClinicOrganizations_OrganizationId_Clin~",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_PatientSessionPacks_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_PatientSessionPacks_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_PatientSessionPacks_Sales_ClinicId_SaleId",
                        columns: x => new { x.ClinicId, x.SaleId },
                        principalTable: "Sales",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_PatientSessionPacks_SessionPackTemplates_ClinicId_TemplateId",
                        columns: x => new { x.ClinicId, x.TemplateId },
                        principalTable: "SessionPackTemplates",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "SessionPackLedgerEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PackId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Delta = table.Column<int>(type: "integer", nullable: false),
                    BalanceAfter = table.Column<int>(type: "integer", nullable: false),
                    AppointmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    IdempotencyKey = table.Column<string>(
                        type: "character varying(128)",
                        maxLength: 128,
                        nullable: true
                    ),
                    Reason = table.Column<string>(
                        type: "character varying(300)",
                        maxLength: 300,
                        nullable: true
                    ),
                    ActorId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    OccurredAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SessionPackLedgerEntries", x => x.Id);
                    table.UniqueConstraint(
                        "AK_SessionPackLedgerEntries_ClinicId_Id",
                        x => new { x.ClinicId, x.Id }
                    );
                    table.CheckConstraint("session_pack_ledger_balance", "\"BalanceAfter\" >= 0");
                    table.CheckConstraint("session_pack_ledger_delta", "\"Delta\" <> 0");
                    table.CheckConstraint(
                        "session_pack_ledger_kind",
                        "\"Kind\" IN ('Purchase','Consume','Void','Adjust')"
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackLedgerEntries_ClinicOrganizations_OrganizationId~",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackLedgerEntries_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackLedgerEntries_PatientSessionPacks_ClinicId_PackId",
                        columns: x => new { x.ClinicId, x.PackId },
                        principalTable: "PatientSessionPacks",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SessionPackLedgerEntries_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientSessionPacks_ClinicId_PatientId",
                table: "PatientSessionPacks",
                columns: new[] { "ClinicId", "PatientId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientSessionPacks_ClinicId_SaleId",
                table: "PatientSessionPacks",
                columns: new[] { "ClinicId", "SaleId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientSessionPacks_ClinicId_SaleLineId",
                table: "PatientSessionPacks",
                columns: new[] { "ClinicId", "SaleLineId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientSessionPacks_ClinicId_TemplateId",
                table: "PatientSessionPacks",
                columns: new[] { "ClinicId", "TemplateId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientSessionPacks_OrganizationId_ClinicId",
                table: "PatientSessionPacks",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PatientSessionPacks_OrganizationId_PatientId",
                table: "PatientSessionPacks",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackLedgerEntries_ClinicId_PackId",
                table: "SessionPackLedgerEntries",
                columns: new[] { "ClinicId", "PackId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackLedgerEntries_ConsumeAppointment",
                table: "SessionPackLedgerEntries",
                columns: new[] { "ClinicId", "AppointmentId" },
                unique: true,
                filter: "\"Kind\" = 'Consume' AND \"AppointmentId\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackLedgerEntries_IdempotencyKey",
                table: "SessionPackLedgerEntries",
                columns: new[] { "ClinicId", "IdempotencyKey" },
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackLedgerEntries_OrganizationId_ClinicId",
                table: "SessionPackLedgerEntries",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackLedgerEntries_OrganizationId_PatientId",
                table: "SessionPackLedgerEntries",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackTemplates_ClinicId_ArticleId",
                table: "SessionPackTemplates",
                columns: new[] { "ClinicId", "ArticleId" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackTemplates_ClinicId_ServiceId",
                table: "SessionPackTemplates",
                columns: new[] { "ClinicId", "ServiceId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SessionPackTemplates_OrganizationId_ClinicId",
                table: "SessionPackTemplates",
                columns: new[] { "OrganizationId", "ClinicId" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "SessionPackLedgerEntries");

            migrationBuilder.DropTable(name: "PatientSessionPacks");

            migrationBuilder.DropTable(name: "SessionPackTemplates");
        }
    }
}
