using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSaleCancellationVarianceSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CostVariances_SourceType_Valid",
                table: "CostVariances");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CostVariances_SourceType_Valid",
                table: "CostVariances",
                sql: "\"SourceType\" IN ('LandedCost', 'LandedCostReversal', 'PurchaseReturn', 'SalesReturn', 'SaleCancellation')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CostVariances_SourceType_Valid",
                table: "CostVariances");

            migrationBuilder.AddCheckConstraint(
                name: "CK_CostVariances_SourceType_Valid",
                table: "CostVariances",
                sql: "\"SourceType\" IN ('LandedCost', 'LandedCostReversal', 'PurchaseReturn', 'SalesReturn')");
        }
    }
}
