using QuanLySanBai.Services;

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
    public string ThoiGianTuongDoi => FormatRelative(NgayTao, VietnamTime.Now);

    public static string FormatRelative(DateTime created, DateTime now)
    {
        var diff = now - created;
        if (diff.TotalMinutes < 1) return "Vừa xong";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} phút trước";
        if (created.Date == now.Date) return $"{(int)diff.TotalHours} giờ trước";
        if (created.Date == now.Date.AddDays(-1)) return $"Hôm qua {created:HH:mm}";
        return created.Year == now.Year ? created.ToString("dd/MM HH:mm") : created.ToString("dd/MM/yyyy HH:mm");
    }
}

public class DanhSachThongBaoVM
{
    public List<ThongBaoItemVM> Items { get; set; } = [];
    public int UnreadCount { get; set; }
    public int TotalAllCount { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 15;
    public int TotalCount { get; set; }
    public string Filter { get; set; } = "all";
    public string? Loai { get; set; }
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
    public string ThoiGianTuongDoi { get; set; } = "Vừa xong";
    public int UnreadCount { get; set; }
}
