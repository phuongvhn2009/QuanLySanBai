namespace QuanLySanBai.ViewModels;

public class ThongBaoItemVM
{
    public long Id { get; set; }
    public string TieuDe { get; set; } = "";
    public string NoiDung { get; set; } = "";
    public string LoaiThongBao { get; set; } = "";
    public string NhanLoai { get; set; } = "";
    public string? DuongDanDieuHuong { get; set; }
    public bool DaDoc { get; set; }
    public DateTime NgayTao { get; set; }
    public string ThoiGianHienThi => NgayTao.ToString("dd/MM/yyyy HH:mm");
}

public class DanhSachThongBaoVM
{
    public List<ThongBaoItemVM> Items { get; set; } = [];
    public int UnreadCount { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 15;
    public int TotalCount { get; set; }
    public int TotalPages => TotalCount <= 0 ? 1 : (int)Math.Ceiling((double)TotalCount / PageSize);
}

public class NotificationPushDto
{
    public long Id { get; set; }
    public string TieuDe { get; set; } = "";
    public string NoiDung { get; set; } = "";
    public string LoaiThongBao { get; set; } = "";
    public string NhanLoai { get; set; } = "";
    public string? DuongDanDieuHuong { get; set; }
    public bool DaDoc { get; set; }
    public string ThoiGianHienThi { get; set; } = "";
    public int UnreadCount { get; set; }
}

