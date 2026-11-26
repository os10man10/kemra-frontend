using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kemra.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBanners : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Banners",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Title = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Subtitle = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CtaLabel = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    MediaAssetId = table.Column<int>(type: "int", nullable: false),
                    PosterMediaAssetId = table.Column<int>(type: "int", nullable: true),
                    CategoryId = table.Column<int>(type: "int", nullable: true),
                    CollectionId = table.Column<int>(type: "int", nullable: true),
                    Position = table.Column<int>(type: "int", nullable: false),
                    IsVisible = table.Column<bool>(type: "bit", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Banners", x => x.Id);
                    table.CheckConstraint("CK_Banners_Destination_ExactlyOne", "([CategoryId] IS NOT NULL AND [CollectionId] IS NULL) OR ([CategoryId] IS NULL AND [CollectionId] IS NOT NULL)");
                    table.CheckConstraint("CK_Banners_Position", "[Position] >= 0");
                    table.CheckConstraint("CK_Banners_Poster_NotPrimary", "[PosterMediaAssetId] IS NULL OR [PosterMediaAssetId] <> [MediaAssetId]");
                    table.ForeignKey(
                        name: "FK_Banners_Categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "Categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Banners_Collections_CollectionId",
                        column: x => x.CollectionId,
                        principalTable: "Collections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Banners_MediaAssets_MediaAssetId",
                        column: x => x.MediaAssetId,
                        principalTable: "MediaAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Banners_MediaAssets_PosterMediaAssetId",
                        column: x => x.PosterMediaAssetId,
                        principalTable: "MediaAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Banners_CategoryId",
                table: "Banners",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Banners_CollectionId",
                table: "Banners",
                column: "CollectionId");

            migrationBuilder.CreateIndex(
                name: "IX_Banners_IsVisible_Position",
                table: "Banners",
                columns: new[] { "IsVisible", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_Banners_MediaAssetId",
                table: "Banners",
                column: "MediaAssetId");

            migrationBuilder.CreateIndex(
                name: "IX_Banners_PosterMediaAssetId",
                table: "Banners",
                column: "PosterMediaAssetId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Banners");
        }
    }
}
