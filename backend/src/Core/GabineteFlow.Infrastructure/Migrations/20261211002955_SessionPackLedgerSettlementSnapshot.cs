using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SessionPackLedgerSettlementSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ConsumedAfter",
                table: "SessionPackLedgerEntries",
                type: "integer",
                nullable: true
            );

            migrationBuilder.AddColumn<int>(
                name: "GrantedAfter",
                table: "SessionPackLedgerEntries",
                type: "integer",
                nullable: true
            );

            migrationBuilder.AddColumn<bool>(
                name: "SettlementExplicitPack",
                table: "SessionPackLedgerEntries",
                type: "boolean",
                nullable: true
            );

            migrationBuilder.Sql(
                """
                WITH parsed AS (
                    SELECT
                        "Id",
                        CASE WHEN "Reason" IS JSON OBJECT THEN "Reason"::jsonb END AS snapshot
                    FROM "SessionPackLedgerEntries"
                    WHERE "Kind" = 'Consume' AND "Reason" IS NOT NULL
                ),
                validated AS (
                    SELECT
                        "Id",
                        CASE
                            WHEN jsonb_typeof(snapshot -> 'ExplicitPack') = 'boolean'
                                AND jsonb_typeof(snapshot -> 'GrantedSessions') = 'number'
                                AND jsonb_typeof(snapshot -> 'ConsumedSessions') = 'number'
                                AND (snapshot ->> 'GrantedSessions') ~ '^[1-9][0-9]{0,8}$'
                                AND (snapshot ->> 'ConsumedSessions') ~ '^[0-9]{1,9}$'
                            THEN snapshot
                        END AS snapshot
                    FROM parsed
                )
                UPDATE "SessionPackLedgerEntries" AS entry
                SET
                    "SettlementExplicitPack" = (validated.snapshot ->> 'ExplicitPack')::boolean,
                    "GrantedAfter" = (validated.snapshot ->> 'GrantedSessions')::integer,
                    "ConsumedAfter" = (validated.snapshot ->> 'ConsumedSessions')::integer,
                    "Reason" = NULL
                FROM validated
                WHERE entry."Id" = validated."Id";
                """
            );

            migrationBuilder.AddCheckConstraint(
                name: "session_pack_ledger_settlement_snapshot",
                table: "SessionPackLedgerEntries",
                sql: "(\"SettlementExplicitPack\" IS NULL AND \"GrantedAfter\" IS NULL AND \"ConsumedAfter\" IS NULL) OR (\"SettlementExplicitPack\" IS NOT NULL AND \"GrantedAfter\" >= 1 AND \"ConsumedAfter\" >= 0)"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE "SessionPackLedgerEntries"
                SET "Reason" = jsonb_build_object(
                    'ExplicitPack', "SettlementExplicitPack",
                    'GrantedSessions', "GrantedAfter",
                    'ConsumedSessions', "ConsumedAfter"
                )::text
                WHERE "Kind" = 'Consume'
                    AND "SettlementExplicitPack" IS NOT NULL
                    AND "GrantedAfter" IS NOT NULL
                    AND "ConsumedAfter" IS NOT NULL;
                """
            );

            migrationBuilder.DropCheckConstraint(
                name: "session_pack_ledger_settlement_snapshot",
                table: "SessionPackLedgerEntries"
            );

            migrationBuilder.DropColumn(name: "ConsumedAfter", table: "SessionPackLedgerEntries");

            migrationBuilder.DropColumn(name: "GrantedAfter", table: "SessionPackLedgerEntries");

            migrationBuilder.DropColumn(name: "SettlementExplicitPack", table: "SessionPackLedgerEntries");
        }
    }
}
