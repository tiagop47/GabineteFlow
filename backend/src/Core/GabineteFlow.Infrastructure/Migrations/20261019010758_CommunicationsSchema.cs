using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <summary>Everything of the communications module moves to schema <c>communications</c> in the same database:
    /// templates, settings and outbox keep their rows (and their row-level security policies, which follow the
    /// table); patient authorizations leave <c>Patients</c> for <c>recipient_preferences</c> with their values;
    /// the platform ledgers (SMS credits, recipient reservations) leave the admin schema with their rows, or are
    /// created when this database never had them. Safe in any order with the admin migrations.</summary>
    public partial class CommunicationsSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "communications");

            migrationBuilder.RenameTable(
                name: "outbox_messages",
                newName: "outbox_messages",
                newSchema: "communications"
            );
            migrationBuilder.RenameTable(
                name: "MessageTemplates",
                newName: "MessageTemplates",
                newSchema: "communications"
            );
            migrationBuilder.RenameTable(
                name: "CommunicationSettings",
                newName: "CommunicationSettings",
                newSchema: "communications"
            );

            migrationBuilder.CreateTable(
                name: "recipient_preferences",
                schema: "communications",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionalSmsAllowed = table.Column<bool>(type: "boolean", nullable: false),
                    TransactionalEmailAllowed = table.Column<bool>(type: "boolean", nullable: false),
                    PromotionalSmsConsent = table.Column<bool>(type: "boolean", nullable: false),
                    PromotionalEmailConsent = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    UpdatedBy = table.Column<string>(
                        type: "character varying(450)",
                        maxLength: 450,
                        nullable: true
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_recipient_preferences", x => new { x.OrganizationId, x.PatientId });
                    table.ForeignKey(
                        name: "FK_recipient_preferences_Patients_OrganizationId_PatientId",
                        columns: x => new { x.OrganizationId, x.PatientId },
                        principalTable: "Patients",
                        principalColumns: new[] { "OrganizationId", "Id" },
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            // Authorizations already recorded keep their values and their author; then the patient forgets them.
            migrationBuilder.Sql(
                """
                INSERT INTO communications.recipient_preferences
                  ("OrganizationId", "PatientId", "TransactionalSmsAllowed", "TransactionalEmailAllowed",
                   "PromotionalSmsConsent", "PromotionalEmailConsent", "UpdatedAt", "UpdatedBy", "Version")
                SELECT "OrganizationId", "Id", "TransactionalSmsAllowed", "TransactionalEmailAllowed",
                       "PromotionalSmsConsent", "PromotionalEmailConsent",
                       "CommunicationPreferencesUpdatedAt", "CommunicationPreferencesUpdatedBy", 1
                FROM "Patients"
                WHERE "TransactionalSmsAllowed" OR "TransactionalEmailAllowed" OR "PromotionalSmsConsent"
                   OR "PromotionalEmailConsent" OR "CommunicationPreferencesUpdatedAt" IS NOT NULL;

                ALTER TABLE communications.recipient_preferences ENABLE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON communications.recipient_preferences
                  USING (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization())
                  WITH CHECK (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization());
                """
            );

            migrationBuilder.DropColumn(name: "CommunicationPreferencesUpdatedAt", table: "Patients");
            migrationBuilder.DropColumn(name: "CommunicationPreferencesUpdatedBy", table: "Patients");
            migrationBuilder.DropColumn(name: "PromotionalEmailConsent", table: "Patients");
            migrationBuilder.DropColumn(name: "PromotionalSmsConsent", table: "Patients");
            migrationBuilder.DropColumn(name: "TransactionalEmailAllowed", table: "Patients");
            migrationBuilder.DropColumn(name: "TransactionalSmsAllowed", table: "Patients");

            // Platform ledgers: moved with their rows when the admin schema has them, otherwise created. The module
            // owns them now, so the link to admin.organizations is dropped (the wallet of a company stays history).
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                  IF to_regclass('admin.communication_reservations') IS NOT NULL
                     AND to_regclass('communications.communication_reservations') IS NULL THEN
                    ALTER TABLE admin.communication_reservations
                      DROP CONSTRAINT IF EXISTS "FK_communication_reservations_organizations_OrganizationId";
                    ALTER TABLE admin.communication_reservations SET SCHEMA communications;
                  END IF;
                  IF to_regclass('admin.sms_wallets') IS NOT NULL
                     AND to_regclass('communications.sms_wallets') IS NULL THEN
                    ALTER TABLE admin.sms_wallets DROP CONSTRAINT IF EXISTS "FK_sms_wallets_organizations_OrganizationId";
                    ALTER TABLE admin.sms_wallets SET SCHEMA communications;
                  END IF;
                  IF to_regclass('admin.sms_ledger') IS NOT NULL
                     AND to_regclass('communications.sms_ledger') IS NULL THEN
                    ALTER TABLE admin.sms_ledger DROP CONSTRAINT IF EXISTS "FK_sms_ledger_organizations_OrganizationId";
                    ALTER TABLE admin.sms_ledger SET SCHEMA communications;
                  END IF;
                END $$;

                CREATE TABLE IF NOT EXISTS communications.communication_reservations (
                  "Id" uuid NOT NULL,
                  "OrganizationId" uuid NOT NULL,
                  "Channel" character varying(5) NOT NULL,
                  "RecipientKey" character varying(64) NOT NULL,
                  "ClientKey" character varying(64) NULL,
                  "EventKey" character varying(64) NOT NULL,
                  "ReservedAt" timestamp with time zone NOT NULL,
                  "BlockedUntil" timestamp with time zone NOT NULL,
                  CONSTRAINT "PK_communication_reservations" PRIMARY KEY ("Id"),
                  -- SQL constraints cover writers in every process, not just the module.
                  CONSTRAINT communication_reservation_valid CHECK
                    ("Channel" IN ('sms', 'email') AND "BlockedUntil" >= "ReservedAt" + interval '60 seconds'),
                  CONSTRAINT communication_recipient_cooldown EXCLUDE USING gist
                    ("OrganizationId" WITH =, "Channel" WITH =, "RecipientKey" WITH =,
                     tstzrange("ReservedAt", "BlockedUntil", '[)') WITH &&),
                  CONSTRAINT communication_client_cooldown EXCLUDE USING gist
                    ("OrganizationId" WITH =, "Channel" WITH =, "ClientKey" WITH =,
                     tstzrange("ReservedAt", "BlockedUntil", '[)') WITH &&)
                );
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_communication_reservations_OrganizationId_Channel_ClientKey~"
                  ON communications.communication_reservations ("OrganizationId", "Channel", "ClientKey", "EventKey");
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_communication_reservations_OrganizationId_Channel_Recipient~"
                  ON communications.communication_reservations ("OrganizationId", "Channel", "RecipientKey", "EventKey");

                CREATE TABLE IF NOT EXISTS communications.sms_wallets (
                  "OrganizationId" uuid NOT NULL,
                  "Balance" integer NOT NULL,
                  "UpdatedAt" timestamp with time zone NOT NULL,
                  CONSTRAINT "PK_sms_wallets" PRIMARY KEY ("OrganizationId")
                );

                CREATE TABLE IF NOT EXISTS communications.sms_ledger (
                  "Id" uuid NOT NULL,
                  "OrganizationId" uuid NOT NULL,
                  "Amount" integer NOT NULL,
                  "Kind" character varying(10) NOT NULL,
                  "Reason" character varying(200) NOT NULL,
                  "MessageId" uuid NULL,
                  "ActorId" character varying(450) NOT NULL,
                  "BalanceAfter" integer NOT NULL,
                  "At" timestamp with time zone NOT NULL,
                  CONSTRAINT "PK_sms_ledger" PRIMARY KEY ("Id"),
                  CONSTRAINT sms_ledger_amount CHECK ("Amount" <> 0 OR "Kind" = 'Settle')
                );
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_sms_ledger_MessageId_Kind"
                  ON communications.sms_ledger ("MessageId", "Kind") WHERE "MessageId" IS NOT NULL;
                CREATE INDEX IF NOT EXISTS "IX_sms_ledger_OrganizationId_At"
                  ON communications.sms_ledger ("OrganizationId", "At");

                -- The ledger is evidence of every credit spent or given: no process may rewrite it.
                CREATE OR REPLACE FUNCTION communications.sms_ledger_immutable() RETURNS trigger LANGUAGE plpgsql AS $f$
                BEGIN
                  RAISE EXCEPTION 'O histórico de créditos é imutável.';
                END $f$;
                DROP TRIGGER IF EXISTS sms_ledger_immutable ON communications.sms_ledger;
                CREATE TRIGGER sms_ledger_immutable BEFORE UPDATE OR DELETE ON communications.sms_ledger
                  FOR EACH ROW EXECUTE FUNCTION communications.sms_ledger_immutable();
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CommunicationPreferencesUpdatedAt",
                table: "Patients",
                type: "timestamp with time zone",
                nullable: true
            );
            migrationBuilder.AddColumn<string>(
                name: "CommunicationPreferencesUpdatedBy",
                table: "Patients",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true
            );
            foreach (
                var column in new[]
                {
                    "PromotionalEmailConsent",
                    "PromotionalSmsConsent",
                    "TransactionalEmailAllowed",
                    "TransactionalSmsAllowed",
                }
            )
                migrationBuilder.AddColumn<bool>(
                    name: column,
                    table: "Patients",
                    type: "boolean",
                    nullable: false,
                    defaultValue: false
                );
            migrationBuilder.Sql(
                """
                UPDATE "Patients" p SET
                  "TransactionalSmsAllowed" = r."TransactionalSmsAllowed",
                  "TransactionalEmailAllowed" = r."TransactionalEmailAllowed",
                  "PromotionalSmsConsent" = r."PromotionalSmsConsent",
                  "PromotionalEmailConsent" = r."PromotionalEmailConsent",
                  "CommunicationPreferencesUpdatedAt" = r."UpdatedAt",
                  "CommunicationPreferencesUpdatedBy" = r."UpdatedBy"
                FROM communications.recipient_preferences r
                WHERE r."OrganizationId" = p."OrganizationId" AND r."PatientId" = p."Id";

                DO $$
                BEGIN
                  IF to_regnamespace('admin') IS NOT NULL THEN
                    ALTER TABLE communications.communication_reservations SET SCHEMA admin;
                    ALTER TABLE communications.sms_wallets SET SCHEMA admin;
                    DROP TRIGGER IF EXISTS sms_ledger_immutable ON communications.sms_ledger;
                    ALTER TABLE communications.sms_ledger SET SCHEMA admin;
                  END IF;
                END $$;
                DROP FUNCTION IF EXISTS communications.sms_ledger_immutable();
                """
            );
            migrationBuilder.DropTable(name: "recipient_preferences", schema: "communications");
            migrationBuilder.RenameTable(
                name: "outbox_messages",
                schema: "communications",
                newName: "outbox_messages"
            );
            migrationBuilder.RenameTable(
                name: "MessageTemplates",
                schema: "communications",
                newName: "MessageTemplates"
            );
            migrationBuilder.RenameTable(
                name: "CommunicationSettings",
                schema: "communications",
                newName: "CommunicationSettings"
            );
            migrationBuilder.Sql(
                """
                DROP TABLE IF EXISTS communications.communication_reservations;
                DROP TABLE IF EXISTS communications.sms_ledger;
                DROP TABLE IF EXISTS communications.sms_wallets;
                DROP SCHEMA IF EXISTS communications;
                """
            );
        }
    }
}
