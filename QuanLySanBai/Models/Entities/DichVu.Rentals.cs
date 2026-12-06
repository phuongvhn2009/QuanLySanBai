namespace QuanLySanBai.Models.Entities;

public partial class DichVu
{
    public string HinhThucTinh { get; set; } = "THEO_LUOT";
    public int? SoLuongTonKho { get; set; }
    public decimal TienCocDo { get; set; }
    public string? MoTa { get; set; }
    public DateTime? NgayTao { get; set; }
    public DateTime? NgayCapNhat { get; set; }
}

