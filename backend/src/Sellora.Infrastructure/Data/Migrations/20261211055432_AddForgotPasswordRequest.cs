using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddForgotPasswordRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Notifications_Category",
                table: "Notifications");

            migrationBuilder.AddColumn<bool>(
                name: "MustChangePassword",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Notifications_Category",
                table: "Notifications",
                sql: "\"Category\" IN ('Stock', 'Purchase', 'Masters', 'Announcements', 'Administration')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Notifications_Category",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "MustChangePassword",
                table: "Users");

            // The narrower check cannot be re-added while forgot-password requests exist (audience rows cascade with the notification).
            migrationBuilder.Sql("DELETE FROM \"Notifications\" WHERE \"Category\" = 'Administration';");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Notifications_Category",
                table: "Notifications",
                sql: "\"Category\" IN ('Stock', 'Purchase', 'Masters', 'Announcements')");
        }
    }
}
