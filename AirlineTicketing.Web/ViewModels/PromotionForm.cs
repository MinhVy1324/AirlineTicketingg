using System.ComponentModel.DataAnnotations;
using AirlineTicketing.Domain;

namespace AirlineTicketing.Web.ViewModels;

public sealed class PromotionForm
{
    public bool IsEditing { get; set; }

    [Required, RegularExpression(@"[a-zA-Z0-9_-]{1,30}", ErrorMessage = "Mã gồm 1–30 chữ cái Latin, chữ số, dấu gạch ngang hoặc gạch dưới.")]
    public string Ma { get; set; } = "";

    [Required, StringLength(120)]
    public string Ten { get; set; } = "";

    public string LoaiGiam { get; set; } = "percent";
    public bool ChiDungMotLanMoiTaiKhoan { get; set; }

    [Range(0, 99999999999L, ErrorMessage = "Mốc chi tiêu trong năm không hợp lệ.")]
    public long? NguongChiTieuNam { get; set; }

    [Range(1, 100, ErrorMessage = "Phần trăm giảm giá phải từ 1% đến 100%.")]
    public int? PhanTramGiam { get; set; } = 10;

    [Required, Range(0, 9999999999L)]
    public long? DonToiThieu { get; set; }

    [Required, Range(1, 9999999999L)]
    public long? GiamToiDa { get; set; }

    [Required, DataType(DataType.Date)]
    public DateOnly? TuNgay { get; set; }

    [Required, DataType(DataType.Date)]
    public DateOnly? DenNgay { get; set; }

    public IReadOnlyList<KhuyenMai> Offers { get; set; } = [];
    public IReadOnlyList<PromotionReportRow> ReportRows { get; set; } = [];
    public int ActiveOfferCount { get; set; }
    public int TotalUses { get; set; }
    public decimal TotalDiscount { get; set; }
    public decimal TotalRevenue { get; set; }
}
