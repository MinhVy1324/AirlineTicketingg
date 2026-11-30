using System.Text.RegularExpressions;
using AirlineTicketing.Domain;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.DAL;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    private static readonly Regex DoubleQuotedIdentifierRegex =
        new("\"([A-Za-z_][A-Za-z0-9_]*)\"", RegexOptions.Compiled);

    public DbSet<SanBay> SanBays => Set<SanBay>();
    public DbSet<HangHangKhong> HangHangKhongS => Set<HangHangKhong>();
    public DbSet<MayBay> MayBays => Set<MayBay>();
    public DbSet<TuyenBay> TuyenBays => Set<TuyenBay>();
    public DbSet<ChuyenBay> ChuyenBays => Set<ChuyenBay>();
    public DbSet<HangVe> HangVes => Set<HangVe>();
    public DbSet<KhachHang> KhachHangs => Set<KhachHang>();
    public DbSet<HanhKhach> HanhKhachs => Set<HanhKhach>();
    public DbSet<DatVe> DatVes => Set<DatVe>();
    public DbSet<Ve> Ves => Set<Ve>();
    public DbSet<ThanhToan> ThanhToans => Set<ThanhToan>();
    public DbSet<HoanTien> HoanTiens => Set<HoanTien>();
    public DbSet<LichSuDatVe> LichSuDatVes => Set<LichSuDatVe>();
    public DbSet<TaiKhoan> TaiKhoans => Set<TaiKhoan>();
    public DbSet<YeuCauDoiHoan> YeuCauDoiHoans => Set<YeuCauDoiHoan>();
    public DbSet<NhatKyHoatDong> NhatKyHoatDongs => Set<NhatKyHoatDong>();
    public DbSet<CauHinhHeThong> CauHinhHeThongs => Set<CauHinhHeThong>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // Giữ nguyên 100% cấu hình PostgreSQL & Migrations cho Docker của nhóm;
        // chỉ chuyển đổi các cú pháp đặc thù PostgreSQL (jsonb, regex '~', CURRENT_TIMESTAMP)
        // sang T-SQL khi chạy bằng SQL Server ở máy local.
        if (Database.IsSqlServer())
        {
            ApplySqlServerModelAdaptations(modelBuilder);
        }

        base.OnModelCreating(modelBuilder);
    }

    private static void ApplySqlServerModelAdaptations(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (string.Equals(property.GetColumnType(), "jsonb", StringComparison.OrdinalIgnoreCase))
                {
                    property.SetColumnType("nvarchar(max)");
                }

                if (string.Equals(property.GetDefaultValueSql(), "CURRENT_TIMESTAMP", StringComparison.OrdinalIgnoreCase)
                    && (property.ClrType == typeof(DateTimeOffset) || property.ClrType == typeof(DateTimeOffset?)))
                {
                    property.SetDefaultValueSql("SYSDATETIMEOFFSET()");
                }
            }

            foreach (var index in entityType.GetIndexes())
            {
                var filter = index.GetFilter();
                if (!string.IsNullOrWhiteSpace(filter))
                {
                    index.SetFilter(ConvertIdentifiersToSqlServer(filter));
                }
            }

            var constraints = entityType.GetCheckConstraints().ToList();
            foreach (var constraint in constraints)
            {
                var name = constraint.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var adaptedSql = AdaptCheckConstraintForSqlServer(constraint.Sql);
                if (!string.Equals(adaptedSql, constraint.Sql, StringComparison.Ordinal))
                {
                    entityType.RemoveCheckConstraint(name);
                    entityType.AddCheckConstraint(name, adaptedSql);
                }
            }
        }
    }

    private static string AdaptCheckConstraintForSqlServer(string sql)
    {
        var converted = ConvertIdentifiersToSqlServer(sql);

        // PostgreSQL regex "~ '^[A-Z]{3}$'" -> T-SQL LIKE '[A-Z][A-Z][A-Z]'
        if (converted.Contains("~ '^[A-Z]{3}$'", StringComparison.Ordinal))
        {
            converted = converted.Replace(
                "[DonViTienTe] ~ '^[A-Z]{3}$'",
                "[DonViTienTe] LIKE '[A-Z][A-Z][A-Z]' AND LEN([DonViTienTe]) = 3",
                StringComparison.Ordinal);
        }

        return converted;
    }

    private static string ConvertIdentifiersToSqlServer(string sql) =>
        DoubleQuotedIdentifierRegex.Replace(sql, "[$1]");
}
