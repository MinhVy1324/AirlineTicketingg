using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AirlineTicketing.DAL.Migrations
{
    /// <inheritdoc />
    public partial class StaffPermissionsAndOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_TaiKhoan_VaiTro",
                table: "TaiKhoans");

            migrationBuilder.AddColumn<int>(
                name: "QuyenQuanLy",
                table: "TaiKhoans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("""UPDATE "TaiKhoans" SET "QuyenQuanLy" = 1 WHERE "VaiTro" = 'Manager'""");

            migrationBuilder.CreateTable(
                name: "KhuyenMais",
                columns: table => new
                {
                    Ma = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Ten = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    DonToiThieu = table.Column<decimal>(type: "numeric", nullable: false),
                    GiamToiDa = table.Column<decimal>(type: "numeric", nullable: false),
                    TuNgay = table.Column<DateOnly>(type: "date", nullable: false),
                    DenNgay = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KhuyenMais", x => x.Ma);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_TaiKhoan_VaiTro",
                table: "TaiKhoans",
                sql: "\"VaiTro\" IN ('Admin', 'Manager', 'KhachHang', 'Staff')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KhuyenMais");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TaiKhoan_VaiTro",
                table: "TaiKhoans");

            migrationBuilder.Sql("""UPDATE "TaiKhoans" SET "VaiTro" = 'KhachHang', "TrangThai" = 'BiKhoa' WHERE "VaiTro" = 'Staff'""");

            migrationBuilder.DropColumn(
                name: "QuyenQuanLy",
                table: "TaiKhoans");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TaiKhoan_VaiTro",
                table: "TaiKhoans",
                sql: "\"VaiTro\" IN ('Admin', 'Manager', 'KhachHang')");
        }
    }
}
