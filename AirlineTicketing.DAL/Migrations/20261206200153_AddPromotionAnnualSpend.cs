using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AirlineTicketing.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddPromotionAnnualSpend : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "KhachHangId",
                table: "KhuyenMais",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MaNguon",
                table: "KhuyenMais",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "NguongChiTieuNam",
                table: "KhuyenMais",
                type: "numeric",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "KhachHangId",
                table: "KhuyenMais");

            migrationBuilder.DropColumn(
                name: "MaNguon",
                table: "KhuyenMais");

            migrationBuilder.DropColumn(
                name: "NguongChiTieuNam",
                table: "KhuyenMais");
        }
    }
}
