<#
.SYNOPSIS
    Chạy AirlineTicketing.Web ở máy local bằng SQL Server (không cần Docker)
    mà không thay đổi cấu hình Docker/PostgreSQL dùng chung của nhóm.

.EXAMPLE
    # 1) Dùng SQL Server LocalDB (mặc định, nhẹ nhất trên Windows):
    pwsh ./scripts/run-sqlserver.ps1

.EXAMPLE
    # 2) Dùng SQL Server Express (Windows Authentication):
    pwsh ./scripts/run-sqlserver.ps1 -Server ".\SQLEXPRESS"

.EXAMPLE
    # 3) Dùng SQL Server với tài khoản sa / SQL Auth:
    pwsh ./scripts/run-sqlserver.ps1 -Server "localhost" -SqlUser "sa" -SqlPassword "YourStrongPassword123!"

.EXAMPLE
    # 4) Truyền thẳng chuỗi kết nối tùy chỉnh:
    pwsh ./scripts/run-sqlserver.ps1 -ConnectionString "Server=localhost,1433;Database=AirlineTicketing;User Id=sa;Password=YourStrongPassword123!;TrustServerCertificate=True;MultipleActiveResultSets=True"
#>
param(
    [string]$Server = "(localdb)\mssqllocaldb",
    [string]$Database = "AirlineTicketing",
    [string]$SqlUser = "",
    [string]$SqlPassword = "",
    [string]$ConnectionString = "",
    [int]$Port = 5264,
    [ValidateSet("all", "customer", "manager", "admin")]
    [string]$Area = "all",
    [switch]$MigrateOnly
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($ConnectionString)) {
    if (-not [string]::IsNullOrWhiteSpace($SqlUser)) {
        if ([string]::IsNullOrWhiteSpace($SqlPassword)) {
            throw "Vui lòng truyền thêm -SqlPassword khi sử dụng -SqlUser."
        }
        $ConnectionString = "Server=$Server;Database=$Database;User Id=$SqlUser;Password=$SqlPassword;TrustServerCertificate=True;MultipleActiveResultSets=True"
    }
    else {
        $ConnectionString = "Server=$Server;Database=$Database;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True"
    }
}

# Chỉ đặt biến môi trường trong tiến trình PowerShell hiện tại, không đụng vào .env hay compose.yaml
$env:Database__Provider = "SqlServer"
$env:ConnectionStrings__DefaultConnection = $ConnectionString
$env:Database__ApplyMigrationsOnStartup = "true"
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ASPNETCORE_URLS = "http://localhost:$Port"
$env:App__DefaultArea = $Area
$env:App__InstanceLabel = "Local SQL Server · localhost:$Port"

$repoRoot = Split-Path -Parent $PSScriptRoot
$webProject = Join-Path $repoRoot "AirlineTicketing.Web\AirlineTicketing.Web.csproj"

Write-Host "==========================================" -ForegroundColor Cyan
Write-Host " AirlineTicketing - Local SQL Server Mode " -ForegroundColor Cyan
Write-Host "==========================================" -ForegroundColor Cyan
Write-Host "Provider : SqlServer (khong dung Docker)"
Write-Host "Server   : $Server"
Write-Host "Database : $Database"
Write-Host "URL      : http://localhost:$Port"
Write-Host "Health   : http://localhost:$Port/health/database"
Write-Host "Area     : $Area"
Write-Host "------------------------------------------"

if ($MigrateOnly) {
    Write-Host "Đang tạo schema và seed dữ liệu mẫu vào SQL Server..." -ForegroundColor Yellow
    dotnet run --project $webProject --no-launch-profile -- --migrate
}
else {
    Write-Host "Lần chạy đầu sẽ tự tạo 17 bảng + seed ~4.000 chuyến bay và tài khoản mẫu (admin/manager/minhanh, MK: 123456)." -ForegroundColor Yellow
    dotnet run --project $webProject --no-launch-profile
}
