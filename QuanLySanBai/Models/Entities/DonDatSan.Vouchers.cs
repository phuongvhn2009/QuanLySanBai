namespace QuanLySanBai.Models.Entities;

public partial class DonDatSan
{
    public long? VoucherIdSnapshot { get; set; }
    public string? MaVoucherSnapshot { get; set; }
    public string? LoaiGiamSnapshot { get; set; }
    public decimal? GiaTriGiamSnapshot { get; set; }
    public string? BenChiuGiamSnapshot { get; set; }

    public virtual Voucher? VoucherSnapshot { get; set; }
}

