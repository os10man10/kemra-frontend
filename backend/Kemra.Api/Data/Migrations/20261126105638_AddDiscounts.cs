using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kemra.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDiscounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DiscountCodeSnapshot",
                table: "Orders",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Discounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    DiscountType = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Value = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    MinimumSubtotal = table.Column<decimal>(type: "decimal(18,2)", nullable: false, defaultValue: 0m),
                    StartsAt = table.Column<DateOnly>(type: "date", nullable: true),
                    EndsAt = table.Column<DateOnly>(type: "date", nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Discounts", x => x.Id);
                    table.CheckConstraint("CK_Discounts_Code_Length", "LEN([Code]) BETWEEN 3 AND 20");
                    table.CheckConstraint("CK_Discounts_Date_Order", "[EndsAt] IS NULL OR [StartsAt] IS NULL OR [EndsAt] >= [StartsAt]");
                    table.CheckConstraint("CK_Discounts_MinimumSubtotal_NonNegative", "[MinimumSubtotal] >= 0");
                    table.CheckConstraint("CK_Discounts_Percentage_Max", "[DiscountType] <> 'percentage' OR [Value] <= 100");
                    table.CheckConstraint("CK_Discounts_Type", "[DiscountType] IN ('percentage', 'fixed')");
                    table.CheckConstraint("CK_Discounts_Value_Positive", "[Value] > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Discounts_Code",
                table: "Discounts",
                column: "Code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DiscountCodeSnapshot",
                table: "Orders");

            migrationBuilder.DropTable(
                name: "Discounts");
        }
    }
}
