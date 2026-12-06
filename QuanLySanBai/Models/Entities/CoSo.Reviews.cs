namespace QuanLySanBai.Models.Entities;

public partial class CoSo
{
    public decimal DiemDanhGiaTrungBinh { get; set; }
    public int SoLuotDanhGia { get; set; }

    public virtual ICollection<DanhGiaCoSo> DanhGiaCoSos { get; set; } = new List<DanhGiaCoSo>();
}

