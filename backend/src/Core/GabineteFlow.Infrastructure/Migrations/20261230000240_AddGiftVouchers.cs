using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGiftVouchers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GiftVoucherId",
                table: "CashMovements",
                type: "uuid",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "GiftVouchers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(
                        type: "character varying(24)",
                        maxLength: 24,
                        nullable: false
                    ),
                    InitialAmount = table.Column<decimal>(
                        type: "numeric(10,2)",
                        precision: 10,
                        scale: 2,
                        nullable: false
                    ),
                    RemainingAmount = table.Column<decimal>(
                        type: "numeric(10,2)",
                        precision: 10,
                        scale: 2,
                        nullable: false
                    ),
                    PaymentMethod = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    RecipientName = table.Column<string>(
                        type: "character varying(120)",
                        maxLength: 120,
                        nullable: true
                    ),
                    BuyerName = table.Column<string>(
                        type: "character varying(120)",
                        maxLength: 120,
                        nullable: true
                    ),
                    Notes = table.Column<string>(
                        type: "character varying(500)",
                        maxLength: 500,
                        nullable: true
                    ),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: true),
                    IssuedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: false
                    ),
                    IssuedAtUtc = table.Column<DateTimeOffset>(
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
                    VoidedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: true
                    ),
                    VoidReason = table.Column<string>(
                        type: "character varying(300)",
                        maxLength: 300,
                        nullable: true
                    ),
                    IdempotencyKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GiftVouchers", x => x.Id);
                    table.UniqueConstraint("AK_GiftVouchers_ClinicId_Id", x => new { x.ClinicId, x.Id });
                    table.CheckConstraint(
                        "gift_voucher_amount",
                        "\"InitialAmount\" > 0 AND \"InitialAmount\" <= 10000.00"
                    );
                    table.CheckConstraint(
                        "gift_voucher_payment_method",
                        "\"PaymentMethod\" IN ('Cash','Card','MbWay','BankTransfer','Other')"
                    );
                    table.CheckConstraint("gift_voucher_remaining", "\"RemainingAmount\" >= 0");
                    table.CheckConstraint(
                        "gift_voucher_remaining_within_initial",
                        "\"RemainingAmount\" <= \"InitialAmount\""
                    );
                    table.ForeignKey(
                        name: "FK_GiftVouchers_ClinicOrganizations_OrganizationId_ClinicId",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_GiftVouchers_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_GiftVouchers_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "GiftVoucherLedgerEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VoucherId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    Delta = table.Column<decimal>(
                        type: "numeric(10,2)",
                        precision: 10,
                        scale: 2,
                        nullable: false
                    ),
                    BalanceAfter = table.Column<decimal>(
                        type: "numeric(10,2)",
                        precision: 10,
                        scale: 2,
                        nullable: false
                    ),
                    IdempotencyKey = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: true
                    ),
                    Reference = table.Column<string>(
                        type: "character varying(120)",
                        maxLength: 120,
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
                    table.PrimaryKey("PK_GiftVoucherLedgerEntries", x => x.Id);
                    table.UniqueConstraint(
                        "AK_GiftVoucherLedgerEntries_ClinicId_Id",
                        x => new { x.ClinicId, x.Id }
                    );
                    table.CheckConstraint("gift_voucher_ledger_balance", "\"BalanceAfter\" >= 0");
                    table.CheckConstraint("gift_voucher_ledger_delta", "\"Delta\" <> 0");
                    table.CheckConstraint(
                        "gift_voucher_ledger_kind",
                        "\"Kind\" IN ('Issue','Redeem','Void')"
                    );
                    table.ForeignKey(
                        name: "FK_GiftVoucherLedgerEntries_ClinicOrganizations_OrganizationId~",
                        columns: x => new { x.OrganizationId, x.ClinicId },
                        principalTable: "ClinicOrganizations",
                        principalColumns: new[] { "OrganizationId", "ClinicId" },
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_GiftVoucherLedgerEntries_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "FK_GiftVoucherLedgerEntries_GiftVouchers_ClinicId_VoucherId",
                        columns: x => new { x.ClinicId, x.VoucherId },
                        principalTable: "GiftVouchers",
                        principalColumns: new[] { "ClinicId", "Id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_ClinicId_GiftVoucherId",
                table: "CashMovements",
                columns: new[] { "ClinicId", "GiftVoucherId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVoucherLedgerEntries_ClinicId_IdempotencyKey",
                table: "GiftVoucherLedgerEntries",
                columns: new[] { "ClinicId", "IdempotencyKey" },
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL"
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVoucherLedgerEntries_ClinicId_VoucherId",
                table: "GiftVoucherLedgerEntries",
                columns: new[] { "ClinicId", "VoucherId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVoucherLedgerEntries_OrganizationId_ClinicId",
                table: "GiftVoucherLedgerEntries",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVoucherLedgerEntries_VoidVoucher",
                table: "GiftVoucherLedgerEntries",
                columns: new[] { "ClinicId", "VoucherId" },
                unique: true,
                filter: "\"Kind\" = 'Void'"
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVouchers_ClinicId_Code",
                table: "GiftVouchers",
                columns: new[] { "ClinicId", "Code" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVouchers_ClinicId_IdempotencyKey",
                table: "GiftVouchers",
                columns: new[] { "ClinicId", "IdempotencyKey" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVouchers_ClinicId_PatientId",
                table: "GiftVouchers",
                columns: new[] { "ClinicId", "PatientId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVouchers_OrganizationId_ClinicId",
                table: "GiftVouchers",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.CreateIndex(
                name: "IX_GiftVouchers_OrganizationId_PatientId",
                table: "GiftVouchers",
                columns: new[] { "OrganizationId", "PatientId" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_CashMovements_GiftVouchers_ClinicId_GiftVoucherId",
                table: "CashMovements",
                columns: new[] { "ClinicId", "GiftVoucherId" },
                principalTable: "GiftVouchers",
                principalColumns: new[] { "ClinicId", "Id" },
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CashMovements_GiftVouchers_ClinicId_GiftVoucherId",
                table: "CashMovements"
            );

            migrationBuilder.DropTable(name: "GiftVoucherLedgerEntries");

            migrationBuilder.DropTable(name: "GiftVouchers");

            migrationBuilder.DropIndex(
                name: "IX_CashMovements_ClinicId_GiftVoucherId",
                table: "CashMovements"
            );

            migrationBuilder.DropColumn(name: "GiftVoucherId", table: "CashMovements");
        }
    }
}
