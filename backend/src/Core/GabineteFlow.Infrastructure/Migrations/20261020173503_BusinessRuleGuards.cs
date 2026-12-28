using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BusinessRuleGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ClinicalAccessAuthorized",
                table: "Appointments",
                type: "boolean",
                nullable: false,
                defaultValue: false
            );

            migrationBuilder.AddCheckConstraint(
                name: "cash_movement_method",
                table: "CashMovements",
                sql: "\"Method\" IN ('Cash','Card','MbWay','BankTransfer','Other')"
            );

            migrationBuilder.AddCheckConstraint(
                name: "cash_movement_type",
                table: "CashMovements",
                sql: "\"Type\" IN ('Income','Expense','Float','Withdrawal')"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(name: "cash_movement_method", table: "CashMovements");

            migrationBuilder.DropCheckConstraint(name: "cash_movement_type", table: "CashMovements");

            migrationBuilder.DropColumn(name: "ClinicalAccessAuthorized", table: "Appointments");
        }
    }
}
