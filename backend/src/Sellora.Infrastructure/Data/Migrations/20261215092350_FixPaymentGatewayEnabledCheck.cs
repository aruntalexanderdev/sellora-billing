using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixPaymentGatewayEnabledCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentGatewayConnections_Enabled",
                table: "PaymentGatewayConnections");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentGatewayConnections_Enabled",
                table: "PaymentGatewayConnections",
                sql: "\"Status\" <> 'Enabled' OR (\"Mode\" = 'Live' AND COALESCE(\"LastTestResult\", '') = 'Success' AND \"SettlementAccountId\" IS NOT NULL AND \"KeyIdProtected\" IS NOT NULL AND \"KeySecretProtected\" IS NOT NULL AND \"WebhookSecretProtected\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentGatewayConnections_Enabled",
                table: "PaymentGatewayConnections");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentGatewayConnections_Enabled",
                table: "PaymentGatewayConnections",
                sql: "\"Status\" <> 'Enabled' OR (\"Mode\" = 'Live' AND \"LastTestResult\" = 'Success' AND \"SettlementAccountId\" IS NOT NULL AND \"KeyIdProtected\" IS NOT NULL AND \"KeySecretProtected\" IS NOT NULL AND \"WebhookSecretProtected\" IS NOT NULL)");
        }
    }
}
