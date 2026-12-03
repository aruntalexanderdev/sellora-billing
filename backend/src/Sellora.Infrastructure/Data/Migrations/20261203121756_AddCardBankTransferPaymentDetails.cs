using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCardBankTransferPaymentDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CardLast4",
                table: "SalesPayments",
                type: "character(4)",
                fixedLength: true,
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CardNetwork",
                table: "SalesPayments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReceivedOn",
                table: "SalesPayments",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reference",
                table: "PurchasePayments",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_BankTransferUtr",
                table: "SalesPayments",
                sql: "\"PaymentMethod\" <> 'BankTransfer' OR \"Kind\" <> 'Payment' OR \"Reference\" IS NULL OR \"Reference\" ~ '^[A-Z0-9]{6,22}$'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_CardDetails",
                table: "SalesPayments",
                sql: "(\"CardLast4\" IS NULL AND \"CardNetwork\" IS NULL) OR (\"PaymentMethod\" = 'Card' AND \"Kind\" = 'Payment')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_CardLast4",
                table: "SalesPayments",
                sql: "\"CardLast4\" IS NULL OR \"CardLast4\" ~ '^[0-9]{4}$'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_CardNetwork",
                table: "SalesPayments",
                sql: "\"CardNetwork\" IS NULL OR \"CardNetwork\" IN ('Visa','Mastercard','RuPay','Amex','Diners','Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_CardReference",
                table: "SalesPayments",
                sql: "\"PaymentMethod\" <> 'Card' OR \"Kind\" <> 'Payment' OR \"Reference\" IS NULL OR \"Reference\" ~ '^[A-Z0-9]{4,12}$'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_ReceivedOn",
                table: "SalesPayments",
                sql: "\"ReceivedOn\" IS NULL OR (\"PaymentMethod\" = 'BankTransfer' AND \"Kind\" = 'Payment')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchasePayments_Reference",
                table: "PurchasePayments",
                sql: "\"Reference\" IS NULL OR (\"Kind\" = 'Payment' AND \"PaymentMethod\" IN ('Card','BankTransfer'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_BankTransferUtr",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_CardDetails",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_CardLast4",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_CardNetwork",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_CardReference",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_ReceivedOn",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchasePayments_Reference",
                table: "PurchasePayments");

            migrationBuilder.DropColumn(
                name: "CardLast4",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "CardNetwork",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "ReceivedOn",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "Reference",
                table: "PurchasePayments");
        }
    }
}
