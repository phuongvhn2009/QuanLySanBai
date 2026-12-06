namespace QuanLySanBai.Models.Entities;

public partial class ChiTietDichVuDon
{
    public string? TenDichVuSnapshot { get; set; }
    public string? LoaiDichVuSnapshot { get; set; }
    public string? DonViTinhSnapshot { get; set; }
    public string HinhThucTinh { get; set; } = "THEO_LUOT";
    public decimal DonGiaGoc { get; set; }
    public decimal SoGioApDung { get; set; } = 1.00m;
    public decimal TienCocDoDonVi { get; set; }
    public decimal TongCocDo { get; set; }
    public string NguonThem { get; set; } = "ONLINE";
    public string TrangThaiThuHoi { get; set; } = "CHUA_BAN_GIAO";
    public long? NguoiThemId { get; set; }
    public DateTime NgayTao { get; set; }
    public DateTime NgayCapNhat { get; set; }

    public virtual NguoiDung? NguoiThem { get; set; }
}

