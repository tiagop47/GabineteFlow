using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CashMovementCashDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "CashDate",
                table: "CashMovements",
                type: "date",
                nullable: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_ClinicId_CashDate",
                table: "CashMovements",
                columns: new[] { "ClinicId", "CashDate" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_CashMovements_ClinicId_CashDate", table: "CashMovements");

            migrationBuilder.DropColumn(name: "CashDate", table: "CashMovements");
        }
    }
}
