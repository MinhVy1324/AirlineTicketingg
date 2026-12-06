namespace AirlineTicketing.Domain;

public class MayBay
{
    public int Id { get; set; }
    public string MaMayBay { get; set; } = string.Empty;
    public string TenMayBay { get; set; } = string.Empty;
    public string HangSanXuat { get; set; } = string.Empty;
    public int SoGhe { get; set; }
    public int? NamKhaiThac { get; set; }
    public bool DangHoatDong { get; set; } = true;

    /// <summary>
    /// Danh sách mã ghế hạng thương gia (Business), phân tách bằng dấu phẩy (ví dụ: "1A,1B,1C,...").
    /// Giá trị null nghĩa là tàu bay cũ chưa cấu hình riêng — mặc định 5 hàng đầu là hạng thương gia.
    /// Chuỗi rỗng ("") nghĩa là tàu bay không bố trí ghế thương gia.
    /// </summary>
    public string? GheThuongGia { get; set; }

    public ICollection<ChuyenBay> ChuyenBays { get; set; } = new List<ChuyenBay>();
}
