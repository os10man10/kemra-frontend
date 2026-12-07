using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kemra.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCategoryCollectionMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AltText",
                table: "MediaAssets",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Collections",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ImageMediaAssetId",
                table: "Collections",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ImageMediaAssetId",
                table: "Categories",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowOnHome",
                table: "Categories",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateIndex(
                name: "IX_Collections_ImageMediaAssetId",
                table: "Collections",
                column: "ImageMediaAssetId");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_ImageMediaAssetId",
                table: "Categories",
                column: "ImageMediaAssetId");

            migrationBuilder.AddForeignKey(
                name: "FK_Categories_MediaAssets_ImageMediaAssetId",
                table: "Categories",
                column: "ImageMediaAssetId",
                principalTable: "MediaAssets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Collections_MediaAssets_ImageMediaAssetId",
                table: "Collections",
                column: "ImageMediaAssetId",
                principalTable: "MediaAssets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Categories_MediaAssets_ImageMediaAssetId",
                table: "Categories");

            migrationBuilder.DropForeignKey(
                name: "FK_Collections_MediaAssets_ImageMediaAssetId",
                table: "Collections");

            migrationBuilder.DropIndex(
                name: "IX_Collections_ImageMediaAssetId",
                table: "Collections");

            migrationBuilder.DropIndex(
                name: "IX_Categories_ImageMediaAssetId",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "AltText",
                table: "MediaAssets");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Collections");

            migrationBuilder.DropColumn(
                name: "ImageMediaAssetId",
                table: "Collections");

            migrationBuilder.DropColumn(
                name: "ImageMediaAssetId",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "ShowOnHome",
                table: "Categories");
        }
    }
}
