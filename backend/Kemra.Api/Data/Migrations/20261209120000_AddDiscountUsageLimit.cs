using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kemra.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDiscountUsageLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxUsageCount",
                table: "Discounts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "UsageCount",
                table: "Discounts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DiscountId",
                table: "Orders",
                type: "int",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Discounts_MaxUsageCount_Positive",
                table: "Discounts",
                sql: "[MaxUsageCount] IS NULL OR [MaxUsageCount] >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Discounts_UsageCount_NonNegative",
                table: "Discounts",
                sql: "[UsageCount] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_DiscountId",
                table: "Orders",
                column: "DiscountId");

            migrationBuilder.AddForeignKey(
                name: "FK_Orders_Discounts_DiscountId",
                table: "Orders",
                column: "DiscountId",
                principalTable: "Discounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Orders_Discounts_DiscountId",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_Orders_DiscountId",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Discounts_MaxUsageCount_Positive",
                table: "Discounts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Discounts_UsageCount_NonNegative",
                table: "Discounts");

            migrationBuilder.DropColumn(
                name: "DiscountId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "UsageCount",
                table: "Discounts");

            migrationBuilder.DropColumn(
                name: "MaxUsageCount",
                table: "Discounts");
        }
    }
}
