using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using QuanLySanBai.Models.Entities;
namespace QuanLySanBai.ViewModels;
/// <summary>Parses dot-decimal inputs from HTML5 number fields reliably regardless of OS locale.</summary>
public sealed class InvariantDecimalModelBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        ArgumentNullException.ThrowIfNull(bindingContext);
        var valueResult = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (valueResult == ValueProviderResult.None)
            return Task.CompletedTask;

        bindingContext.ModelState.SetModelValue(bindingContext.ModelName, valueResult);
        var raw = valueResult.FirstValue?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, "Số tiền không hợp lệ.");
            return Task.CompletedTask;
        }

        if (!raw.Contains(',') && decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
        {
            bindingContext.Result = ModelBindingResult.Success(parsed);
            return Task.CompletedTask;
        }

        if (raw.Contains(',') && !raw.Contains('.') && Regex.IsMatch(raw, @"^-?\d+,\d{1,2}$")
            && decimal.TryParse(raw.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out parsed))
        {
            bindingContext.Result = ModelBindingResult.Success(parsed);
            return Task.CompletedTask;
        }

        if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.CurrentCulture, out parsed))
        {
            bindingContext.Result = ModelBindingResult.Success(parsed);
            return Task.CompletedTask;
        }

        bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, "Số tiền không hợp lệ.");
        return Task.CompletedTask;
    }
}
public class CollectForm
{
    public long Id { get; set; }
    public string Version { get; set; }="";
    [Required] public string Key { get; set; }=Guid.NewGuid().ToString("N");
    [ModelBinder(BinderType = typeof(InvariantDecimalModelBinder))]
    public decimal Amount { get; set; }
    public string Method { get; set; }="TIEN_MAT";
    public string Purpose { get; set; }="COC";
    [StringLength(100)] public string? Reference { get; set; }
}
public class OrderActionForm
{
    public long Id { get; set; }
    public string Version { get; set; }="";
    [StringLength(1000)] public string? Reason { get; set; }
    [StringLength(255)] public string? Code { get; set; }
}
public class CounterForm
{
    public long FacilityId { get; set; }
    public long CourtId { get; set; }
    public int SlotId { get; set; }
    public DateOnly Date { get; set; }=Services.VietnamTime.Today;
    [Required(ErrorMessage = "Vui lòng nhập tên khách hàng."), StringLength(100, ErrorMessage = "Tên khách hàng tối đa 100 ký tự.")] public string Name { get; set; }="";
    [Required(ErrorMessage = "Vui lòng nhập số điện thoại."), RegularExpression(@"^0[0-9]{9}$", ErrorMessage = "Số điện thoại gồm 10 chữ số, bắt đầu bằng 0.")] public string Phone { get; set; }="";
}
public class OperationDetails
{
    public DonDatSan Order { get; set; }=null!;
    public decimal Paid { get; set; }
    public bool Collect { get; set; }
    public bool CheckIn { get; set; }
    public bool Cancel { get; set; }
    public string Version => Convert.ToBase64String(Order.RowVersion);
}
public record OperationList(List<DonDatSan> Orders,long FacilityId,int Page,int TotalPages,DateOnly? Date,string? Status,string? Phone);
public class OperationOptions { public int CheckInEarlyMinutes { get; set; }=15; }

public class ScheduleCellBookingVM
{
    public long SanId { get; set; }
    public int KhungGioId { get; set; }
    public long DonDatSanId { get; set; }
    public string MaDatSan { get; set; } = "";
    public string TenKhachHang { get; set; } = "";
    public string SdtKhachHang { get; set; } = "";
    public string TrangThaiDon { get; set; } = "";
    public string TrangThaiSlot { get; set; } = "";
}

public class FacilityScheduleGridVM
{
    public DateOnly Date { get; set; }
    public bool IsClosedDay { get; set; }
    public List<San> Courts { get; set; } = [];
    public List<KhungGioMacDinh> Slots { get; set; } = [];
    public List<ScheduleCellBookingVM> Bookings { get; set; } = [];
    public List<LichKhoaSan> Locks { get; set; } = [];
}
