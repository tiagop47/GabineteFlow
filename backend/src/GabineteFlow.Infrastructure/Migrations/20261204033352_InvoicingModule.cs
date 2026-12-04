using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InvoicingModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "invoicing");

            migrationBuilder.AddColumn<string>(
                name: "FiscalChannel",
                table: "CashMovements",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "SemDocumento"
            );

            migrationBuilder.CreateTable(
                name: "documents",
                schema: "invoicing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceType = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    RelatedDocumentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderCompanyId = table.Column<long>(type: "bigint", nullable: false),
                    DocumentSetId = table.Column<long>(type: "bigint", nullable: false),
                    DocumentType = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    FactDate = table.Column<DateOnly>(type: "date", nullable: false),
                    PaymentDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EmissionDate = table.Column<DateOnly>(type: "date", nullable: true),
                    TimeZone = table.Column<string>(type: "text", nullable: false),
                    PayloadJson = table.Column<string>(type: "jsonb", nullable: false),
                    PayloadHash = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    Total = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    State = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    VoidRequested = table.Column<bool>(type: "boolean", nullable: false),
                    CloseUncertain = table.Column<bool>(type: "boolean", nullable: false),
                    DuplicateDetected = table.Column<bool>(type: "boolean", nullable: false),
                    AuthorizedDraftId = table.Column<long>(type: "bigint", nullable: true),
                    ProviderDocumentId = table.Column<long>(type: "bigint", nullable: true),
                    Number = table.Column<string>(type: "text", nullable: true),
                    Atcud = table.Column<string>(type: "text", nullable: true),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    NextRunAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    CloseStartedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    BackoffStep = table.Column<int>(type: "integer", nullable: false),
                    ActiveAttemptNumber = table.Column<int>(type: "integer", nullable: false),
                    NextOrphanCheckAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_documents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_documents_documents_RelatedDocumentId",
                        column: x => x.RelatedDocumentId,
                        principalSchema: "invoicing",
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "settings",
                schema: "invoicing",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    AutomaticRedraft = table.Column<bool>(type: "boolean", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderCompanyId = table.Column<long>(type: "bigint", nullable: false),
                    DocumentSetId = table.Column<long>(type: "bigint", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_settings", x => x.OrganizationId);
                }
            );

            migrationBuilder.CreateTable(
                name: "document_attempts",
                schema: "invoicing",
                columns: table => new
                {
                    FiscalDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                    Reference = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    ProviderDraftId = table.Column<long>(type: "bigint", nullable: true),
                    ClaimedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    LeaseUntil = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    SendStartedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    CloseSendStartedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    AbandonedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    EmptySearchAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    OrphanDraftIds = table.Column<long[]>(type: "bigint[]", nullable: false),
                    Result = table.Column<string>(
                        type: "character varying(24)",
                        maxLength: 24,
                        nullable: true
                    ),
                    ErrorCode = table.Column<int>(type: "integer", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey(
                        "PK_document_attempts",
                        x => new { x.FiscalDocumentId, x.AttemptNumber }
                    );
                    table.ForeignKey(
                        name: "FK_document_attempts_documents_FiscalDocumentId",
                        column: x => x.FiscalDocumentId,
                        principalSchema: "invoicing",
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "document_events",
                schema: "invoicing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FiscalDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousState = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: true
                    ),
                    State = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Code = table.Column<string>(type: "text", nullable: false),
                    Actor = table.Column<string>(type: "text", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_document_events_documents_FiscalDocumentId",
                        column: x => x.FiscalDocumentId,
                        principalSchema: "invoicing",
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "document_lines",
                schema: "invoicing",
                columns: table => new
                {
                    FiscalDocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Designation = table.Column<string>(type: "text", nullable: false),
                    Quantity = table.Column<decimal>(
                        type: "numeric(12,4)",
                        precision: 12,
                        scale: 4,
                        nullable: false
                    ),
                    NetPrice = table.Column<decimal>(
                        type: "numeric(14,6)",
                        precision: 14,
                        scale: 6,
                        nullable: false
                    ),
                    TaxRate = table.Column<decimal>(
                        type: "numeric(6,3)",
                        precision: 6,
                        scale: 3,
                        nullable: true
                    ),
                    ExemptionReason = table.Column<string>(type: "text", nullable: true),
                    Total = table.Column<decimal>(
                        type: "numeric(12,2)",
                        precision: 12,
                        scale: 2,
                        nullable: false
                    ),
                    ProviderDocumentProductId = table.Column<long>(type: "bigint", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_lines", x => new { x.FiscalDocumentId, x.Position });
                    table.ForeignKey(
                        name: "FK_document_lines_documents_FiscalDocumentId",
                        column: x => x.FiscalDocumentId,
                        principalSchema: "invoicing",
                        principalTable: "documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.Sql(
                """
                UPDATE public."CashMovements"
                SET "FiscalChannel" = 'Externo'
                WHERE "Type" = 'Income' AND ("SaleId" IS NOT NULL OR "AppointmentId" IS NOT NULL);

                -- Application migrations can run before the first Admin migration on a fresh installation.
                DO $backfill$
                BEGIN
                    IF to_regclass('admin.subscription_modules') IS NOT NULL THEN
                        UPDATE public."CashMovements" m
                        SET "FiscalChannel" = 'Xd'
                        WHERE m."FiscalChannel" = 'Externo'
                          AND EXISTS (
                              SELECT 1
                              FROM admin.subscriptions s
                              JOIN admin.organizations o ON o."Id" = s."OrganizationId"
                              JOIN admin.subscription_modules sm ON sm."SubscriptionId" = s."Id"
                              WHERE s."OrganizationId" = m."OrganizationId"
                                AND o."Status" = 'Active'
                                AND s."Status" IN ('Active', 'Trial', 'PastDue')
                                AND s."StartsAt" <= CURRENT_TIMESTAMP
                                AND sm."Active" AND sm."Scope" = 'Organization' AND sm."EstablishmentId" IS NULL
                                AND lower(sm."ModuleCode") = 'xdsync'
                                AND EXISTS (
                                    SELECT 1 FROM admin.subscription_modules core
                                    WHERE core."SubscriptionId" = s."Id" AND core."Active"
                                      AND core."Scope" = 'Organization' AND core."EstablishmentId" IS NULL
                                      AND lower(core."ModuleCode") = 'core'
                                )
                          );
                    END IF;
                END;
                $backfill$;

                CREATE FUNCTION invoicing.protect_history() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Fiscal history is immutable for this operation' USING ERRCODE = '23514';
                END;
                $$;

                DO $protect$
                DECLARE
                    table_name text;
                BEGIN
                    FOREACH table_name IN ARRAY ARRAY['documents', 'document_lines', 'document_attempts', 'document_events', 'settings']
                    LOOP
                        EXECUTE format('CREATE TRIGGER protect_history BEFORE DELETE ON invoicing.%I '
                            'FOR EACH ROW EXECUTE FUNCTION invoicing.protect_history()', table_name);
                    END LOOP;
                END;
                $protect$;

                CREATE TRIGGER protect_event BEFORE UPDATE ON invoicing.document_events
                FOR EACH ROW EXECUTE FUNCTION invoicing.protect_history();
                """
            );

            migrationBuilder.AddCheckConstraint(
                name: "cash_movement_fiscal_channel",
                table: "CashMovements",
                sql: "\"FiscalChannel\" IN ('Moloni','Xd','Externo','SemDocumento')"
            );

            migrationBuilder.CreateIndex(
                name: "IX_document_attempts_Reference",
                schema: "invoicing",
                table: "document_attempts",
                column: "Reference",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_document_events_FiscalDocumentId",
                schema: "invoicing",
                table: "document_events",
                column: "FiscalDocumentId"
            );

            migrationBuilder.CreateIndex(
                name: "IX_documents_OrganizationId_NextOrphanCheckAt",
                schema: "invoicing",
                table: "documents",
                columns: new[] { "OrganizationId", "NextOrphanCheckAt" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_documents_OrganizationId_NextRunAt",
                schema: "invoicing",
                table: "documents",
                columns: new[] { "OrganizationId", "NextRunAt" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_documents_OrganizationId_SourceType_SourceId_Action_Revision",
                schema: "invoicing",
                table: "documents",
                columns: new[] { "OrganizationId", "SourceType", "SourceId", "Action", "Revision" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_documents_RelatedDocumentId",
                schema: "invoicing",
                table: "documents",
                column: "RelatedDocumentId"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "document_attempts", schema: "invoicing");

            migrationBuilder.DropTable(name: "document_events", schema: "invoicing");

            migrationBuilder.DropTable(name: "document_lines", schema: "invoicing");

            migrationBuilder.DropTable(name: "settings", schema: "invoicing");

            migrationBuilder.DropTable(name: "documents", schema: "invoicing");

            migrationBuilder.Sql("DROP FUNCTION invoicing.protect_history(); DROP SCHEMA invoicing;");

            migrationBuilder.DropCheckConstraint(
                name: "cash_movement_fiscal_channel",
                table: "CashMovements"
            );

            migrationBuilder.DropColumn(name: "FiscalChannel", table: "CashMovements");
        }
    }
}
