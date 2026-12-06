namespace QuanLySanBai.Models.Entities;

public partial class LichDatCoDinh
{
    public string? MaNhom { get; set; }
    public long? NguoiTaoId { get; set; }
    public string? GhiChu { get; set; }
    public string? KhoaChongLap { get; set; }
}

public partial class ChiTietDatSan
{
    public string? KhoaChongLap { get; set; }
    public string? MaNhomCoDinh { get; set; }
}

