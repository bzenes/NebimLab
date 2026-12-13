using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NebimLab.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddReservedOrderExpiryScanIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Orders_Reserved_Id",
                table: "Orders",
                column: "Id",
                filter: "[Status] = 0")
                .Annotation("SqlServer:Include", new[] { "ExpiresAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_Reserved_Id",
                table: "Orders");
        }
    }
}
