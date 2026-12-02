using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "NotificationRetentionDays",
                table: "BusinessSettings",
                type: "integer",
                nullable: false,
                defaultValue: 90);

            migrationBuilder.CreateTable(
                name: "MaintenanceJobRuns",
                columns: table => new
                {
                    JobName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    LastStartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastCompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastDeletedCount = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MaintenanceJobRuns", x => x.JobName);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_BusinessSettings_NotificationRetentionDays",
                table: "BusinessSettings",
                sql: "\"NotificationRetentionDays\" BETWEEN 7 AND 365");

            // NT-D32: seed the cleanup job record (idempotent).
            migrationBuilder.Sql("INSERT INTO \"MaintenanceJobRuns\" (\"JobName\", \"LastDeletedCount\") VALUES ('notifications-cleanup', 0) ON CONFLICT (\"JobName\") DO NOTHING;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MaintenanceJobRuns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BusinessSettings_NotificationRetentionDays",
                table: "BusinessSettings");

            migrationBuilder.DropColumn(
                name: "NotificationRetentionDays",
                table: "BusinessSettings");
        }
    }
}
