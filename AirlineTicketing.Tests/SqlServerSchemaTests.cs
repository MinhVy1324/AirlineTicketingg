using AirlineTicketing.DAL;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Tests;

public sealed class SqlServerSchemaTests
{
    [Fact]
    public void SqlServerModel_GeneratesValidTSqlWithoutPostgresSyntax()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=AirlineTicketing_SchemaTest;Trusted_Connection=True;")
            .Options;

        using var db = new AppDbContext(options);
        var script = db.Database.GenerateCreateScript();

        Assert.DoesNotContain("jsonb", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("~ '^[A-Z]{3}$'", script, StringComparison.Ordinal);

        Assert.Contains("CREATE TABLE [SanBays]", script);
        Assert.Contains("CREATE TABLE [ChuyenBays]", script);
        Assert.Contains("CREATE TABLE [DatVes]", script);
        Assert.Contains("CREATE TABLE [Ves]", script);
        Assert.Contains("CREATE TABLE [LichSuDatVes]", script);
        Assert.Contains("CREATE TABLE [YeuCauDoiHoans]", script);
        Assert.Contains("CREATE TABLE [NhatKyHoatDongs]", script);
        Assert.Contains("CREATE TABLE [CauHinhHeThongs]", script);

        Assert.Contains("SYSDATETIMEOFFSET()", script);
        Assert.Contains("[DonViTienTe] LIKE '[A-Z][A-Z][A-Z]' AND LEN([DonViTienTe]) = 3", script);
        Assert.Contains("WHERE [TrangThai] IN ('TamGiu', 'DaPhatHanh')", script);
        Assert.Contains("WHERE [SoHoChieu] IS NOT NULL", script);
        Assert.Contains("WHERE [MaGiaoDich] IS NOT NULL", script);
    }

    [Fact]
    public void PostgresModel_RemainsUntouchedForDockerWorkflow()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Port=5432;Database=airline_ticketing;Username=airline_app;Password=test")
            .Options;

        using var db = new AppDbContext(options);
        var script = db.Database.GenerateCreateScript();

        Assert.Contains("jsonb", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("~ '^[A-Z]{3}$'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SYSDATETIMEOFFSET()", script, StringComparison.OrdinalIgnoreCase);
    }
}
