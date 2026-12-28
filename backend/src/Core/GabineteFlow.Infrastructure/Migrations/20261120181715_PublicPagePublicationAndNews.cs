using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GabineteFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PublicPagePublicationAndNews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PagePublished",
                table: "PublicProfiles",
                type: "boolean",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "PublicNews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(
                        type: "character varying(120)",
                        maxLength: 120,
                        nullable: false
                    ),
                    Body = table.Column<string>(
                        type: "character varying(2000)",
                        maxLength: 2000,
                        nullable: false
                    ),
                    Status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    PublishedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    CreatedAt = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ClinicId = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PublicNews", x => x.Id);
                    table.CheckConstraint(
                        "public_news_body",
                        "btrim(\"Body\") <> '' AND char_length(\"Body\") <= 2000"
                    );
                    table.CheckConstraint(
                        "public_news_published_at",
                        "\"Status\" <> 'Published' OR \"PublishedAt\" IS NOT NULL"
                    );
                    table.CheckConstraint(
                        "public_news_status",
                        "\"Status\" IN ('Draft','Published','Withdrawn')"
                    );
                    table.CheckConstraint(
                        "public_news_title",
                        "btrim(\"Title\") <> '' AND char_length(\"Title\") <= 120"
                    );
                    table.ForeignKey(
                        name: "FK_PublicNews_Clinics_ClinicId",
                        column: x => x.ClinicId,
                        principalTable: "Clinics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PublicNews_ClinicId_CreatedAt_Id",
                table: "PublicNews",
                columns: new[] { "ClinicId", "CreatedAt", "Id" },
                descending: new[] { false, true, true }
            );

            migrationBuilder.CreateIndex(
                name: "IX_PublicNews_ClinicId_PublishedAt_Id",
                table: "PublicNews",
                columns: new[] { "ClinicId", "PublishedAt", "Id" },
                descending: new[] { false, true, true },
                filter: "\"Status\" = 'Published'"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "PublicNews");

            migrationBuilder.DropColumn(name: "PagePublished", table: "PublicProfiles");
        }
    }
}
