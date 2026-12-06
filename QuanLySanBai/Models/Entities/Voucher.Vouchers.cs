namespace QuanLySanBai.Models.Entities;

public partial class Voucher
{
    public string? MoTa { get; set; }
    public TimeOnly? GioThapDiemTu { get; set; }
    public TimeOnly? GioThapDiemDen { get; set; }
    public long? NguoiTaoId { get; set; }

    public virtual NguoiDung? NguoiTao { get; set; }
}

