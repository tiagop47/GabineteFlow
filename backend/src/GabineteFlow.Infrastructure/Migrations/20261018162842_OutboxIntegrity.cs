using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OutboxIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Also handles databases where the later RLS migration was already applied
            // before this draft outbox existed. Fresh installations get these policies in RLS.
            migrationBuilder.Sql(
                """
                DO $$ BEGIN
                    IF to_regprocedure('gf_tenant_bypass()') IS NOT NULL
                        AND to_regprocedure('gf_tenant_organization()') IS NOT NULL THEN
                        ALTER TABLE outbox_messages ENABLE ROW LEVEL SECURITY;
                        IF NOT EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = 'outbox_messages'::regclass
                            AND polname = 'tenant_isolation') THEN
                            CREATE POLICY tenant_isolation ON outbox_messages
                            USING (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization())
                            WITH CHECK (gf_tenant_bypass() OR "OrganizationId" = gf_tenant_organization());
                        END IF;
                    END IF;
                END $$;
                """
            );
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_OrganizationId_Channel_EventKey",
                table: "outbox_messages"
            );

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_OrganizationId_Channel_EventKey",
                table: "outbox_messages",
                columns: new[] { "OrganizationId", "Channel", "EventKey" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_OrganizationId_ClinicId",
                table: "outbox_messages",
                columns: new[] { "OrganizationId", "ClinicId" }
            );

            migrationBuilder.AddForeignKey(
                name: "FK_outbox_messages_ClinicOrganizations_OrganizationId_ClinicId",
                table: "outbox_messages",
                columns: new[] { "OrganizationId", "ClinicId" },
                principalTable: "ClinicOrganizations",
                principalColumns: new[] { "OrganizationId", "ClinicId" },
                onDelete: ReferentialAction.Restrict
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_outbox_messages_ClinicOrganizations_OrganizationId_ClinicId",
                table: "outbox_messages"
            );

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_OrganizationId_Channel_EventKey",
                table: "outbox_messages"
            );

            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_OrganizationId_ClinicId",
                table: "outbox_messages"
            );

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_OrganizationId_Channel_EventKey",
                table: "outbox_messages",
                columns: new[] { "OrganizationId", "Channel", "EventKey" }
            );
        }
    }
}
