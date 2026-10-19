using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Admin.Core.Migrations
{
    /// <inheritdoc />
    public partial class BackupConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "backup_destinations",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    host = table.Column<string>(
                        type: "character varying(253)",
                        maxLength: 253,
                        nullable: false
                    ),
                    port = table.Column<int>(type: "integer", nullable: false),
                    username = table.Column<string>(
                        type: "character varying(32)",
                        maxLength: 32,
                        nullable: false
                    ),
                    remote_directory = table.Column<string>(
                        type: "character varying(251)",
                        maxLength: 251,
                        nullable: false
                    ),
                    host_key = table.Column<string>(
                        type: "character varying(2100)",
                        maxLength: 2100,
                        nullable: true
                    ),
                    observed_host_key = table.Column<string>(
                        type: "character varying(2100)",
                        maxLength: 2100,
                        nullable: true
                    ),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    test_requested_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    last_test_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    last_test_succeeded = table.Column<bool>(type: "boolean", nullable: true),
                    last_test_message = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                    last_upload_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    created_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_destinations", x => x.id);
                    table.CheckConstraint("backup_destination_port", "port BETWEEN 1 AND 65535");
                }
            );

            migrationBuilder.CreateTable(
                name: "backup_policy",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    daily_at = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    time_zone = table.Column<string>(
                        type: "character varying(80)",
                        maxLength: 80,
                        nullable: false
                    ),
                    local_retention_days = table.Column<int>(type: "integer", nullable: false),
                    remote_retention_days = table.Column<int>(type: "integer", nullable: false),
                    restore_test_interval_days = table.Column<int>(type: "integer", nullable: false),
                    encryption_recipients = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: false
                    ),
                    agent_public_key = table.Column<string>(
                        type: "character varying(1000)",
                        maxLength: 1000,
                        nullable: true
                    ),
                    agent_seen_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    updated_by = table.Column<string>(
                        type: "character varying(256)",
                        maxLength: 256,
                        nullable: false
                    ),
                    updated_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    version = table.Column<int>(type: "integer", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_policy", x => x.id);
                    table.CheckConstraint(
                        "backup_policy_retention",
                        "local_retention_days BETWEEN 1 AND 365 AND remote_retention_days BETWEEN 1 AND 3650 AND restore_test_interval_days BETWEEN 0 AND 90"
                    );
                    table.CheckConstraint(
                        "backup_policy_singleton",
                        "id = '6f1d2a8e-4b4c-4f0e-9d1a-0c2b6a7e5b01'"
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "backup_runs",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    trigger = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    requested_by = table.Column<string>(
                        type: "character varying(256)",
                        maxLength: 256,
                        nullable: false
                    ),
                    status = table.Column<string>(
                        type: "character varying(30)",
                        maxLength: 30,
                        nullable: false
                    ),
                    requested_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    started_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    finished_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    archive_name = table.Column<string>(
                        type: "character varying(200)",
                        maxLength: 200,
                        nullable: true
                    ),
                    size_bytes = table.Column<long>(type: "bigint", nullable: true),
                    sha256 = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: true
                    ),
                    encrypted = table.Column<bool>(type: "boolean", nullable: false),
                    restore_verified = table.Column<bool>(type: "boolean", nullable: true),
                    destination_results = table.Column<string>(
                        type: "character varying(4000)",
                        maxLength: 4000,
                        nullable: true
                    ),
                    message = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_backup_runs", x => x.id);
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_backup_runs_requested_at",
                schema: "admin",
                table: "backup_runs",
                column: "requested_at"
            );

            migrationBuilder.CreateIndex(
                name: "ix_backup_runs_single_active",
                schema: "admin",
                table: "backup_runs",
                column: "status",
                unique: true,
                filter: "status IN ('Requested', 'Running')"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "backup_destinations", schema: "admin");

            migrationBuilder.DropTable(name: "backup_policy", schema: "admin");

            migrationBuilder.DropTable(name: "backup_runs", schema: "admin");
        }
    }
}
