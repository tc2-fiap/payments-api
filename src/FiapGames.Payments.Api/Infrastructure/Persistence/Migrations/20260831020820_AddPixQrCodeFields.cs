using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FiapGames.Payments.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPixQrCodeFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PixCopyPasteCode",
                schema: "payments",
                table: "payments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PixQrCodeBase64",
                schema: "payments",
                table: "payments",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PixCopyPasteCode",
                schema: "payments",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "PixQrCodeBase64",
                schema: "payments",
                table: "payments");
        }
    }
}
