using AirlineTicketing.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AirlineTicketing.Web.Controllers;

[Authorize(Policy = "StaffOnly")]
public sealed class StaffNavigationController : Controller
{
    [HttpGet("/Dashboard")]
    public IActionResult Dashboard() => LocalRedirect(User.IsInRole(AppRoles.Admin) ? "/admin" : "/quan-ly");

    [HttpGet("/BaoCao")]
    public IActionResult Reports() => LocalRedirect("/quan-ly/bao-cao");

    [HttpGet("/ThanhToan/LichSu")]
    public IActionResult Reconciliation() => LocalRedirect("/quan-ly/doi-soat-thanh-toan");

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/QuanLyTaiKhoan")]
    public IActionResult Accounts() => LocalRedirect("/admin/tai-khoan");
}
