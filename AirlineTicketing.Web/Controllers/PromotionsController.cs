using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AirlineTicketing.Web.Controllers;

[Authorize(Policy = "ManagePromotions")]
[Route("quan-ly/khuyen-mai")]
public sealed class PromotionsController(AppDbContext db, BookingPromotion promotions) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(string? sua, CancellationToken ct)
    {
        await promotions.EnsureDefaultOfferInDbAsync(ct);
        if (!string.IsNullOrWhiteSpace(sua))
        {
            var code = sua.Trim().ToUpperInvariant();
            var existing = await db.KhuyenMais.AsNoTracking().SingleOrDefaultAsync(x => x.Ma == code, ct);
            if (existing is not null)
            {
                return await PageAsync(new PromotionForm
                {
                    IsEditing = true,
                    Ma = existing.Ma,
                    Ten = existing.Ten,
                    LoaiGiam = existing.PhanTramGiam.HasValue ? "percent" : "fixed",
                    PhanTramGiam = existing.PhanTramGiam ?? 10,
                    ChiDungMotLanMoiTaiKhoan = existing.ChiDungMotLanMoiTaiKhoan,
                    NguongChiTieuNam = existing.NguongChiTieuNam.HasValue ? (long)existing.NguongChiTieuNam.Value : null,
                    DonToiThieu = (long)existing.DonToiThieu,
                    GiamToiDa = (long)existing.GiamToiDa,
                    TuNgay = existing.TuNgay,
                    DenNgay = existing.DenNgay
                }, ct);
            }
        }

        return await PageAsync(new PromotionForm
        {
            TuNgay = promotions.Today,
            DonToiThieu = 0,
            LoaiGiam = "percent",
            PhanTramGiam = 10
        }, ct);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(PromotionForm form, CancellationToken ct)
    {
        form.IsEditing = false;
        ValidateDiscount(form);
        if (form.DenNgay < form.TuNgay || form.DenNgay < promotions.Today)
            ModelState.AddModelError(nameof(form.DenNgay), "Ngày kết thúc phải từ hôm nay và từ ngày bắt đầu trở đi.");
        if (!ModelState.IsValid) return await PageAsync(form, ct);

        var code = string.IsNullOrWhiteSpace(form.Ma)
            ? BookingPromotion.GenerateRandomCode(6)
            : form.Ma.Trim().ToUpperInvariant();
        var offer = new KhuyenMai
        {
            Ma = code,
            Ten = form.Ten.Trim(),
            DonToiThieu = form.DonToiThieu!.Value,
            GiamToiDa = form.GiamToiDa!.Value,
            PhanTramGiam = form.LoaiGiam == "percent" ? form.PhanTramGiam : null,
            ChiDungMotLanMoiTaiKhoan = form.ChiDungMotLanMoiTaiKhoan,
            NguongChiTieuNam = form.NguongChiTieuNam is > 0 ? form.NguongChiTieuNam.Value : null,
            TuNgay = form.TuNgay!.Value,
            DenNgay = form.DenNgay!.Value
        };
        if (code != BookingPromotion.Code)
        {
            db.KhuyenMais.Add(offer);
            try
            {
                await db.SaveChangesAsync(ct);
                if (offer.NguongChiTieuNam is > 0)
                {
                    var issued = await promotions.IssueAnnualSpendRewardsAsync(offer.Ma, null, ct);
                    if (issued.Count > 0)
                    {
                        TempData["OfferIssuedCount"] = issued.Count;
                    }
                }
                TempData["OfferCreated"] = code;
                return RedirectToAction(nameof(Index));
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.Entry(offer).State = EntityState.Detached;
            }
        }
        ModelState.AddModelError(nameof(form.Ma), "Mã ưu đãi đã được sử dụng.");
        return await PageAsync(form, ct);
    }

    [HttpPost("cap-nhat"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(PromotionForm form, CancellationToken ct)
    {
        form.IsEditing = true;
        ValidateDiscount(form);
        if (form.DenNgay < form.TuNgay)
            ModelState.AddModelError(nameof(form.DenNgay), "Ngày kết thúc phải từ ngày bắt đầu trở đi.");
        if (!ModelState.IsValid) return await PageAsync(form, ct);

        var code = form.Ma.Trim().ToUpperInvariant();
        var offer = await db.KhuyenMais.SingleOrDefaultAsync(x => x.Ma == code, ct);
        if (offer is null)
        {
            ModelState.AddModelError(nameof(form.Ma), "Không tìm thấy mã ưu đãi cần chỉnh sửa.");
            return await PageAsync(form, ct);
        }

        offer.Ten = form.Ten.Trim();
        offer.DonToiThieu = form.DonToiThieu!.Value;
        offer.GiamToiDa = form.GiamToiDa!.Value;
        offer.PhanTramGiam = form.LoaiGiam == "percent" ? form.PhanTramGiam : null;
        offer.ChiDungMotLanMoiTaiKhoan = form.ChiDungMotLanMoiTaiKhoan;
        offer.NguongChiTieuNam = form.NguongChiTieuNam is > 0 ? form.NguongChiTieuNam.Value : null;
        offer.TuNgay = form.TuNgay!.Value;
        offer.DenNgay = form.DenNgay!.Value;

        await db.SaveChangesAsync(ct);
        TempData["OfferUpdated"] = offer.Ma;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("cap-ma-chi-tieu"), ValidateAntiForgeryToken]
    public async Task<IActionResult> IssueAnnualRewards(string ma, string? q, CancellationToken ct)
    {
        var code = (ma ?? string.Empty).Trim().ToUpperInvariant();
        var issued = await promotions.IssueAnnualSpendRewardsAsync(code, null, ct);
        TempData["OfferIssuedMsg"] = issued.Count > 0
            ? UiLanguage.T(
                $"Đã tạo tự động {issued.Count} mã khuyến mãi ngẫu nhiên 6 chữ ({string.Join(", ", issued.Take(5).Select(x => x.Ma))}) cho các tài khoản đạt mốc chi tiêu năm.",
                $"Auto-issued {issued.Count} random 6-letter reward codes ({string.Join(", ", issued.Take(5).Select(x => x.Ma))}) for eligible customers.")
            : UiLanguage.T(
                "Chưa có thêm tài khoản mới nào đạt mốc chi tiêu năm này để cấp mã thưởng.",
                "No additional accounts have reached this annual spending milestone yet.");
        return RedirectToAction(nameof(Index), new { q });
    }

    [HttpPost("khoa"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleLock(string ma, string? q, CancellationToken ct)
    {
        var code = (ma ?? string.Empty).Trim().ToUpperInvariant();
        var offer = await db.KhuyenMais.SingleOrDefaultAsync(x => x.Ma == code, ct);
        if (offer is not null)
        {
            offer.DaKhoa = !offer.DaKhoa;
            await db.SaveChangesAsync(ct);
            TempData["OfferStatus"] = offer.DaKhoa
                ? UiLanguage.T($"Đã khóa mã {offer.Ma}. Mã sẽ không hiển thị trên trang Ưu đãi.", $"Locked code {offer.Ma}. It is now hidden from the Offers page.")
                : UiLanguage.T($"Đã mở khóa mã {offer.Ma}.", $"Unlocked code {offer.Ma}.");
        }
        return RedirectToAction(nameof(Index), string.IsNullOrWhiteSpace(q) ? null : new { q });
    }

    private void ValidateDiscount(PromotionForm form)
    {
        form.LoaiGiam = string.Equals(form.LoaiGiam, "fixed", StringComparison.OrdinalIgnoreCase) ? "fixed" : "percent";
        if (form.LoaiGiam == "percent" && form.PhanTramGiam is null or < 1 or > 100)
        {
            ModelState.AddModelError(nameof(form.PhanTramGiam), "Vui lòng chọn hoặc nhập phần trăm giảm giá từ 1% đến 100%.");
        }
    }

    private async Task<IActionResult> PageAsync(PromotionForm form, CancellationToken ct)
    {
        var today = promotions.Today;
        var offers = await db.KhuyenMais.AsNoTracking()
            .OrderByDescending(x => x.TuNgay).ThenBy(x => x.Ma)
            .ToListAsync(ct);
        form.Offers = offers;

        var usages = await db.DatVes.AsNoTracking()
            .Where(b => b.MaKhuyenMai != null && b.MaKhuyenMai != "" && b.GiamGia > 0
                && (b.TrangThai == TrangThaiDatVe.DaXacNhan
                    || b.ThanhToans.Any(p => p.TrangThai == TrangThaiThanhToan.ThanhCong)))
            .GroupBy(b => b.MaKhuyenMai!)
            .Select(g => new
            {
                Code = g.Key,
                Uses = g.Count(),
                Discount = g.Sum(x => x.GiamGia),
                Revenue = g.Sum(x => x.TongTien)
            })
            .ToListAsync(ct);
        var usageByCode = usages.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);

        var rows = new List<PromotionReportRow>();
        foreach (var offer in offers)
        {
            usageByCode.TryGetValue(offer.Ma, out var stat);
            var (statusText, statusTone) = offer.DaKhoa
                ? (UiLanguage.T("Đã khóa", "Locked"), "danger")
                : offer.DenNgay < today
                    ? (UiLanguage.T("Đã hết hạn", "Expired"), "neutral")
                    : offer.TuNgay > today
                        ? (UiLanguage.T("Sắp diễn ra", "Scheduled"), "info")
                        : (UiLanguage.T("Đang áp dụng", "Active"), "success");
            var rule = offer.PhanTramGiam is > 0
                ? UiLanguage.T($"Giảm {offer.PhanTramGiam}% (tối đa {Money.Vnd(offer.GiamToiDa)})", $"{offer.PhanTramGiam}% off (up to {Money.Vnd(offer.GiamToiDa)})")
                : UiLanguage.T($"Tối đa {Money.Vnd(offer.GiamToiDa)}", $"Up to {Money.Vnd(offer.GiamToiDa)}");
            rows.Add(new PromotionReportRow(
                offer.Ma,
                offer.Ten,
                rule,
                statusText,
                statusTone,
                stat?.Uses ?? 0,
                stat?.Discount ?? 0m,
                stat?.Revenue ?? 0m));
        }

        // Include default system code only if somehow missing from DB, plus historical codes that have usage
        var knownCodes = new HashSet<string>(offers.Select(o => o.Ma), StringComparer.OrdinalIgnoreCase);
        if (!knownCodes.Contains(BookingPromotion.Code) && (promotions.IsActive || usageByCode.ContainsKey(BookingPromotion.Code)))
        {
            usageByCode.TryGetValue(BookingPromotion.Code, out var defStat);
            rows.Add(new PromotionReportRow(
                BookingPromotion.Code,
                UiLanguage.T("Ưu đãi mặc định hệ thống", "Default system offer"),
                UiLanguage.T($"Tối đa {Money.Vnd(BookingPromotion.MaximumDiscount)}", $"Up to {Money.Vnd(BookingPromotion.MaximumDiscount)}"),
                promotions.IsActive ? UiLanguage.T("Đang áp dụng", "Active") : UiLanguage.T("Đã hết hạn", "Expired"),
                promotions.IsActive ? "success" : "neutral",
                defStat?.Uses ?? 0,
                defStat?.Discount ?? 0m,
                defStat?.Revenue ?? 0m));
            knownCodes.Add(BookingPromotion.Code);
        }

        foreach (var extra in usages.Where(u => !knownCodes.Contains(u.Code)))
        {
            rows.Add(new PromotionReportRow(
                extra.Code,
                UiLanguage.T("Mã đã lưu trước đó", "Historical code"),
                "—",
                UiLanguage.T("Đã ngừng", "Inactive"),
                "neutral",
                extra.Uses,
                extra.Discount,
                extra.Revenue));
        }

        form.ReportRows = rows
            .OrderByDescending(r => r.TotalDiscount)
            .ThenByDescending(r => r.Uses)
            .ThenBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        form.ActiveOfferCount = offers.Count(o => !o.DaKhoa && o.TuNgay <= today && o.DenNgay >= today);
        form.TotalUses = form.ReportRows.Sum(r => r.Uses);
        form.TotalDiscount = form.ReportRows.Sum(r => r.TotalDiscount);
        form.TotalRevenue = form.ReportRows.Sum(r => r.TotalRevenue);

        return View("Index", form);
    }
}
