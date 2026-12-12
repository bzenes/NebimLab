using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NebimLab.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueProductBarcode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Products] WHERE DATALENGTH([Barcode]) > 100)
                    THROW 51000, 'A product barcode exceeds the capacity of nvarchar(50).', 1;

                IF EXISTS (
                    SELECT [Barcode] COLLATE DATABASE_DEFAULT
                    FROM [Products]
                    GROUP BY [Barcode] COLLATE DATABASE_DEFAULT
                    HAVING COUNT_BIG(*) > 1
                )
                    THROW 51001, 'Duplicate product barcodes must be resolved before adding the unique index.', 1;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "Barcode",
                table: "Products",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.CreateIndex(
                name: "IX_Products_Barcode",
                table: "Products",
                column: "Barcode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_Barcode",
                table: "Products");

            migrationBuilder.AlterColumn<string>(
                name: "Barcode",
                table: "Products",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(50)",
                oldMaxLength: 50);
        }
    }
}
