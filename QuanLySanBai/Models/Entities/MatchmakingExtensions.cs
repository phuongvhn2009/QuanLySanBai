namespace QuanLySanBai.Models.Entities;

public partial class PhongGhepTran
{
    public byte[] RowVersion { get; set; } = [];
}

public partial class DongGopPhong
{
    public long? GiaoDichViId { get; set; }
    public long? GiaoDichViNhanId { get; set; }
    public long? NguoiDoiChieuId { get; set; }
    public DateTime? NgayDoiChieu { get; set; }

    public virtual GiaoDichVi? GiaoDichVi { get; set; }
    public virtual GiaoDichVi? GiaoDichViNhan { get; set; }
    public virtual NguoiDung? NguoiDoiChieu { get; set; }
}

public partial class KetQuaTranDau
{
    public string? LyDoTranhChap { get; set; }
    public long? NguoiTranhChapId { get; set; }
    public DateTime? NgayTranhChap { get; set; }
    public long? NguoiXuLyTranhChapId { get; set; }
    public DateTime? NgayXuLyTranhChap { get; set; }
    public string? GhiChuXuLy { get; set; }

    public virtual NguoiDung? NguoiTranhChap { get; set; }
    public virtual NguoiDung? NguoiXuLyTranhChap { get; set; }
}
