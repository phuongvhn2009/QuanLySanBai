namespace QuanLySanBai.Models.Entities;

public partial class DonDatSan
{
    public decimal TongTienCocDo { get; set; }
    public decimal TienCocDoDaThu { get; set; }
    public decimal TienCocDoDaHoan { get; set; }
    public string TrangThaiCocDo { get; set; } = "KHONG_CO";
}

