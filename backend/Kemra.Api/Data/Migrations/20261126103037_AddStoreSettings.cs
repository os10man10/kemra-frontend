using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kemra.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStoreSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "StoreSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    DefaultCurrencyCode = table.Column<string>(type: "nchar(3)", fixedLength: true, maxLength: 3, nullable: false, defaultValue: "EGP"),
                    LowStockThreshold = table.Column<int>(type: "int", nullable: false, defaultValue: 4),
                    SupportEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    FooterDescription = table.Column<string>(type: "nvarchar(220)", maxLength: 220, nullable: true),
                    InstagramUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    FacebookUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    WhatsAppUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    TikTokUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreSettings", x => x.Id);
                    table.CheckConstraint("CK_StoreSettings_LowStockThreshold", "[LowStockThreshold] BETWEEN 1 AND 999");
                    table.CheckConstraint("CK_StoreSettings_Singleton", "[Id] = 1");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StoreSettings");
        }
    }
}
