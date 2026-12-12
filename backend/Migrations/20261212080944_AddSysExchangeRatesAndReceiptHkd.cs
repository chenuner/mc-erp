using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MC.Erp.Migrations
{
    /// <inheritdoc />
    public partial class AddSysExchangeRatesAndReceiptHkd : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ExchangeRate",
                table: "accounting_receipts",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExchangeRateDate",
                table: "accounting_receipts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "HkdAmount",
                table: "accounting_receipts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sys_exchange_rates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CurrencyCode = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    RateDate = table.Column<DateOnly>(type: "date", nullable: false),
                    RateToHkd = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FetchedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sys_exchange_rates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sys_exchange_rates_CurrencyCode_RateDate",
                table: "sys_exchange_rates",
                columns: new[] { "CurrencyCode", "RateDate" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sys_exchange_rates");

            migrationBuilder.DropColumn(
                name: "ExchangeRate",
                table: "accounting_receipts");

            migrationBuilder.DropColumn(
                name: "ExchangeRateDate",
                table: "accounting_receipts");

            migrationBuilder.DropColumn(
                name: "HkdAmount",
                table: "accounting_receipts");
        }
    }
}
