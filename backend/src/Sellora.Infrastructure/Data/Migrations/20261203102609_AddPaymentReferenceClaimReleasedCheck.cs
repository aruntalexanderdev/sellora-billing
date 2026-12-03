using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentReferenceClaimReleasedCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentReferenceClaims_Released",
                table: "PaymentReferenceClaims",
                sql: "(\"ReleasedAt\" IS NULL) = (\"ReleasedBySalesPaymentId\" IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentReferenceClaims_Released",
                table: "PaymentReferenceClaims");
        }
    }
}
