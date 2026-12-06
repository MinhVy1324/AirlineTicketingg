using System.ComponentModel.DataAnnotations;

namespace AirlineTicketing.Domain;

public sealed class KhuyenMai
{
    [Key, MaxLength(30)]
    public string Ma { get; set; } = "";
    [MaxLength(120)]
    public string Ten { get; set; } = "";
    public decimal DonToiThieu { get; set; }
    public decimal GiamToiDa { get; set; }
    public int? PhanTramGiam { get; set; }
    public bool DaKhoa { get; set; }
    public bool ChiDungMotLanMoiTaiKhoan { get; set; }
    public decimal? NguongChiTieuNam { get; set; }
    public int? KhachHangId { get; set; }
    [MaxLength(30)]
    public string? MaNguon { get; set; }
    public DateOnly TuNgay { get; set; }
    public DateOnly DenNgay { get; set; }
}
