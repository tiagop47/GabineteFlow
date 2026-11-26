using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentSignatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentTemplateVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateKey = table.Column<string>(
                        type: "character varying(80)",
                        maxLength: 80,
                        nullable: false
                    ),
                    Kind = table.Column<string>(
                        type: "character varying(40)",
                        maxLength: 40,
                        nullable: false
                    ),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(
                        type: "character varying(160)",
                        maxLength: 160,
                        nullable: false
                    ),
                    BodyText = table.Column<string>(type: "text", nullable: false),
                    OptionsJson = table.Column<string>(type: "jsonb", nullable: false),
                    RendererVersion = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    PublishedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    PublishedByUserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    RetiredAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentTemplateVersions", x => x.Id);
                    table.UniqueConstraint(
                        "AK_DocumentTemplateVersions_OrganizationId_Id",
                        x => new { x.OrganizationId, x.Id }
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "StaffPinCredentials",
                columns: table => new
                {
                    StaffMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    PinHash = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    FailedCount = table.Column<int>(type: "integer", nullable: false),
                    LockedUntilUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    UpdatedByUserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaffPinCredentials", x => x.StaffMemberId);
                    table.ForeignKey(
                        name: "FK_StaffPinCredentials_StaffMembers_OrganizationId_StaffMember~",
                        columns: x => new { x.OrganizationId, x.StaffMemberId },
                        principalTable: "StaffMembers",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "SigningRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(40)",
                        maxLength: 40,
                        nullable: false
                    ),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    StatusReason = table.Column<string>(
                        type: "character varying(40)",
                        maxLength: 40,
                        nullable: true
                    ),
                    CreatedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    CreatedByUserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    CreatedByStaffMemberId = table.Column<Guid>(type: "uuid", nullable: true),
                    WitnessStaffMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    WitnessUserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    AccessSecretHash = table.Column<string>(
                        type: "character(64)",
                        fixedLength: true,
                        maxLength: 64,
                        nullable: false
                    ),
                    SecretRedeemedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    SessionEndedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    SignedDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    ClosedByUserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: true
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SigningRequests", x => x.Id);
                    table.UniqueConstraint("AK_SigningRequests_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.ForeignKey(
                        name: "FK_SigningRequests_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SigningRequests_DocumentTemplateVersions_OrganizationId_Tem~",
                        columns: x => new { x.OrganizationId, x.TemplateVersionId },
                        principalTable: "DocumentTemplateVersions",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SigningRequests_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SigningRequests_StaffMembers_OrganizationId_WitnessStaffMem~",
                        columns: x => new { x.OrganizationId, x.WitnessStaffMemberId },
                        principalTable: "StaffMembers",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "SignedDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SigningRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateKey = table.Column<string>(
                        type: "character varying(80)",
                        maxLength: 80,
                        nullable: false
                    ),
                    TemplateRevision = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(40)",
                        maxLength: 40,
                        nullable: false
                    ),
                    DocumentTitle = table.Column<string>(
                        type: "character varying(160)",
                        maxLength: 160,
                        nullable: false
                    ),
                    RendererVersion = table.Column<int>(type: "integer", nullable: false),
                    DocumentText = table.Column<string>(type: "text", nullable: false),
                    DocumentSha256 = table.Column<string>(
                        type: "character(64)",
                        fixedLength: true,
                        maxLength: 64,
                        nullable: false
                    ),
                    OptionsJson = table.Column<string>(type: "jsonb", nullable: false),
                    SignerName = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    StrokeFormatVersion = table.Column<int>(type: "integer", nullable: false),
                    StrokesJson = table.Column<string>(type: "jsonb", nullable: false),
                    StrokeCount = table.Column<int>(type: "integer", nullable: false),
                    PointCount = table.Column<int>(type: "integer", nullable: false),
                    SubmissionSha256 = table.Column<string>(
                        type: "character(64)",
                        fixedLength: true,
                        maxLength: 64,
                        nullable: false
                    ),
                    SignedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    WitnessStaffMemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    WitnessUserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SignedDocuments", x => x.Id);
                    table.UniqueConstraint("AK_SignedDocuments_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.ForeignKey(
                        name: "FK_SignedDocuments_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SignedDocuments_DocumentTemplateVersions_OrganizationId_Tem~",
                        columns: x => new { x.OrganizationId, x.TemplateVersionId },
                        principalTable: "DocumentTemplateVersions",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SignedDocuments_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_SignedDocuments_SigningRequests_ClinicId_SigningRequestId",
                        columns: x => new { x.ClinicId, x.SigningRequestId },
                        principalTable: "SigningRequests",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "DocumentRevocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SignedDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    Scope = table.Column<string>(
                        type: "character varying(40)",
                        maxLength: 40,
                        nullable: false
                    ),
                    RevokedByUserId = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    RevokedAtUtc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentRevocations", x => x.Id);
                    table.UniqueConstraint(
                        "AK_DocumentRevocations_ClinicId_Id",
                        x => new { x.ClinicId, x.Id }
                    );
                    table.ForeignKey(
                        name: "FK_DocumentRevocations_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_DocumentRevocations_SignedDocuments_ClinicId_SignedDocument~",
                        columns: x => new { x.ClinicId, x.SignedDocumentId },
                        principalTable: "SignedDocuments",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_DocumentRevocations_ClinicId_SignedDocumentId",
                table: "DocumentRevocations",
                columns: new[] { "ClinicId", "SignedDocumentId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_DocumentRevocations_OrganizationId_PatientId_RevokedAtUtc",
                table: "DocumentRevocations",
                columns: new[] { "OrganizationId", "PatientId", "RevokedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_DocumentRevocations_SignedDocumentId_Scope",
                table: "DocumentRevocations",
                columns: new[] { "SignedDocumentId", "Scope" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTemplateVersions_OrganizationId_TemplateKey_Revision",
                table: "DocumentTemplateVersions",
                columns: new[] { "OrganizationId", "TemplateKey", "Revision" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTemplateVersions_Published",
                table: "DocumentTemplateVersions",
                columns: new[] { "OrganizationId", "TemplateKey" },
                unique: true,
                filter: "\"Status\" = 'Published'"
            );

            migrationBuilder.CreateIndex(
                name: "IX_SignedDocuments_ClinicId_SigningRequestId",
                table: "SignedDocuments",
                columns: new[] { "ClinicId", "SigningRequestId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SignedDocuments_OrganizationId_PatientId_SignedAtUtc",
                table: "SignedDocuments",
                columns: new[] { "OrganizationId", "PatientId", "SignedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SignedDocuments_OrganizationId_TemplateVersionId",
                table: "SignedDocuments",
                columns: new[] { "OrganizationId", "TemplateVersionId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SignedDocuments_SigningRequestId",
                table: "SignedDocuments",
                column: "SigningRequestId",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_SigningRequests_AccessSecretHash",
                table: "SigningRequests",
                column: "AccessSecretHash",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_SigningRequests_ClinicId_PatientId_CreatedAtUtc",
                table: "SigningRequests",
                columns: new[] { "ClinicId", "PatientId", "CreatedAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SigningRequests_ClinicId_Status_ExpiresAtUtc",
                table: "SigningRequests",
                columns: new[] { "ClinicId", "Status", "ExpiresAtUtc" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SigningRequests_OrganizationId_TemplateVersionId",
                table: "SigningRequests",
                columns: new[] { "OrganizationId", "TemplateVersionId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SigningRequests_OrganizationId_WitnessStaffMemberId",
                table: "SigningRequests",
                columns: new[] { "OrganizationId", "WitnessStaffMemberId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_SigningRequests_Pending",
                table: "SigningRequests",
                columns: new[] { "OrganizationId", "PatientId", "Kind" },
                unique: true,
                filter: "\"Status\" = 'Pending'"
            );

            migrationBuilder.CreateIndex(
                name: "IX_StaffPinCredentials_OrganizationId_StaffMemberId",
                table: "StaffPinCredentials",
                columns: new[] { "OrganizationId", "StaffMemberId" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "DocumentRevocations");

            migrationBuilder.DropTable(name: "StaffPinCredentials");

            migrationBuilder.DropTable(name: "SignedDocuments");

            migrationBuilder.DropTable(name: "SigningRequests");

            migrationBuilder.DropTable(name: "DocumentTemplateVersions");
        }
    }
}
