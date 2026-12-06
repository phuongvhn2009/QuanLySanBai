namespace QuanLySanBai.Models.Entities;

public partial class DanhGiaCoSo
{
    public long? NguoiDungId { get; set; }
    public long? CoSoId { get; set; }
    public long? SanId { get; set; }
    public byte? DiemMatSan { get; set; }
    public byte? DiemDichVu { get; set; }
    public byte? DiemTienIch { get; set; }
    public bool DaAn { get; set; }
    public long? NguoiPhanHoiId { get; set; }

    public virtual NguoiDung? NguoiDung { get; set; }
    public virtual CoSo? CoSo { get; set; }
    public virtual San? San { get; set; }
    public virtual NguoiDung? NguoiPhanHoi { get; set; }
}

