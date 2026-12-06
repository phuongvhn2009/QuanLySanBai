using System.ComponentModel.DataAnnotations.Schema;

namespace QuanLySanBai.Models.Entities;

public partial class LichSuDungVoucher
{
    [NotMapped]
    public bool IsHolding => TrangThai == "GIU_CHO";

    [NotMapped]
    public bool IsApplied => TrangThai == "DA_AP_DUNG";

    [NotMapped]
    public bool IsReleased => TrangThai == "DA_GIAI_TOA";
}

