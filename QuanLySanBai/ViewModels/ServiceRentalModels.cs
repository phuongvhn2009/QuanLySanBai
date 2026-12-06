using System.ComponentModel.DataAnnotations;

namespace QuanLySanBai.ViewModels;

public class OrderServiceSelection
{
    public long ServiceId { get; set; }
    public int Quantity { get; set; }
}

public class FacilityServiceForm
{
    public long Id { get; set; }
    public long FacilityId { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập tên dịch vụ / đồ thuê.")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Tên dịch vụ phải từ 2 đến 100 ký tự.")]
    public string TenDichVu { get; set; } = "";

    [Required]
    public string LoaiDichVu { get; set; } = "DO_THUE"; // DO_THUE | DICH_VU

    [Required]
    public string HinhThucTinh { get; set; } = "THEO_LUOT"; // THEO_LUOT | THEO_GIO

    [Range(0, 100000000, ErrorMessage = "Đơn giá không hợp lệ.")]
    public decimal DonGia { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập đơn vị tính.")]
    [StringLength(30)]
    public string DonViTinh { get; set; } = "Cái";

    [Range(0, 100000, ErrorMessage = "Số lượng tồn kho phải >= 0.")]
    public int? SoLuongTonKho { get; set; }

    [Range(0, 100000000, ErrorMessage = "Tiền cọc đồ phải >= 0.")]
    public decimal TienCocDo { get; set; }

    [StringLength(500)]
    public string? MoTa { get; set; }

    public bool ConHang { get; set; } = true;
    public bool DangKinhDoanh { get; set; } = true;
}

public class ServiceCatalogItemVM
{
    public long Id { get; set; }
    public long CoSoId { get; set; }
    public string TenDichVu { get; set; } = "";
    public string LoaiDichVu { get; set; } = "DO_THUE";
    public string HinhThucTinh { get; set; } = "THEO_LUOT";
    public decimal DonGia { get; set; }
    public string DonViTinh { get; set; } = "";
    public int? SoLuongTonKho { get; set; }
    public decimal TienCocDo { get; set; }
    public string? MoTa { get; set; }
    public bool ConHang { get; set; }
    public bool DangKinhDoanh { get; set; }
}

public class AvailableServiceItemVM
{
    public long ServiceId { get; set; }
    public string TenDichVu { get; set; } = "";
    public string LoaiDichVu { get; set; } = "DO_THUE";
    public string HinhThucTinh { get; set; } = "THEO_LUOT";
    public decimal DonGiaGoc { get; set; }
    public decimal HoursApplied { get; set; } = 1.00m;
    public decimal UnitPriceApplied { get; set; }
    public string DonViTinh { get; set; } = "";
    public int? MaxStock { get; set; }
    public int? AvailableStock { get; set; }
    public decimal TienCocDo { get; set; }
    public string? MoTa { get; set; }
}

