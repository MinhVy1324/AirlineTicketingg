using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AirlineTicketing.DAL.Migrations
{
    /// <inheritdoc />
    public partial class RelaxBookingDiscountConstraint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DatVe_GiamGia",
                table: "DatVes");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DatVe_GiamGia",
                table: "DatVes",
                sql: "\"GiamGia\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_DatVe_GiamGia",
                table: "DatVes");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DatVe_GiamGia",
                table: "DatVes",
                sql: "\"GiamGia\" BETWEEN 0 AND \"PhiDichVu\"");
        }
    }
}
