using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;

namespace QuanLySanBai.Services;

public class BusinessException(string message) : Exception(message);
public class InsufficientWalletBalanceException(decimal available, decimal required)
    : BusinessException($"Số dư ví khả dụng ({available:N0} đ) không đủ để thanh toán {required:N0} đ.")
{
    public decimal Available { get; } = available;
    public decimal Required { get; } = required;
}
public class FacilityAccessException : Exception;

public static class VietnamTime
{
    public static DateTime Now => DateTime.UtcNow.AddHours(7);
    public static DateOnly Today => DateOnly.FromDateTime(Now);
    public static int Weekday(DateOnly date) => ((int)date.DayOfWeek + 6) % 7 + 1;
    public static DateTime Start(DateOnly date, TimeOnly time) => date.ToDateTime(time);
    public static DateTime End(DateOnly date, TimeOnly time) => time == TimeOnly.MinValue ? date.AddDays(1).ToDateTime(time) : date.ToDateTime(time);
    public static bool ValidHours(TimeOnly start, TimeOnly end) => start < end || end == TimeOnly.MinValue && start > TimeOnly.MinValue;
    public static string FormatSlot(TimeOnly start, TimeOnly end) => $"{start:HH:mm}–{(end == TimeOnly.MinValue ? "24:00" : end.ToString("HH:mm"))}";
}

public static class OrderFinance
{
    public static async Task<decimal> NetPaidAsync(QuanLySanBaiContext db, long orderId)
    {
        var grossPaid = await db.ThanhToanDons
            .Where(p => p.DonDatSanId == orderId && p.TrangThai == "THANH_CONG")
            .SumAsync(p => (decimal?)p.SoTien) ?? 0m;
        var refunded = await db.HoanTiens
            .Where(h => h.ThanhToanDon.DonDatSanId == orderId &&
                        h.ThanhToanDon.TrangThai == "THANH_CONG" &&
                        h.TrangThai == "THANH_CONG")
            .SumAsync(h => (decimal?)h.SoTien) ?? 0m;
        return Math.Max(0m, grossPaid - refunded);
    }

    public static decimal ComputeNetPaid(IEnumerable<ThanhToanDon> payments) =>
        Math.Max(0m,
            payments.Where(p => p.TrangThai == "THANH_CONG").Sum(p => p.SoTien) -
            payments.Where(p => p.TrangThai == "THANH_CONG").SelectMany(p => p.HoanTiens).Where(h => h.TrangThai == "THANH_CONG").Sum(h => h.SoTien));

    /// <summary>Net paid minus all active refunds (including pending manual refunds) to match CancelWithRefund.</summary>
    public static decimal ComputeRefundablePaid(IEnumerable<ThanhToanDon> payments) =>
        Math.Max(0m,
            payments.Where(p => p.TrangThai == "THANH_CONG").Sum(p => p.SoTien) -
            payments.Where(p => p.TrangThai == "THANH_CONG").SelectMany(p => p.HoanTiens).Where(h => h.TrangThai is not ("DA_HUY" or "THAT_BAI")).Sum(h => h.SoTien));

    public static decimal GrandTotalDue(DonDatSan order) =>
        Math.Max(0m, order.TongTienSan + order.TongTienDichVu + order.TongPhiPhat - order.TienGiamGia + order.TongTienCocDo);

    public static decimal RequiredDeposit(DonDatSan order) =>
        Math.Max(0m, order.TienCocYeuCau + order.TongTienCocDo);

    public static void SyncRentalDepositCaptured(DonDatSan order, decimal totalNetPaid)
    {
        if (order.TongTienCocDo <= 0m)
        {
            if (order.TrangThaiCocDo is not ("DA_HOAN_VI" or "DA_HOAN_TIEN_MAT" or "DA_GIU_BOI_THUONG"))
            {
                order.TienCocDoDaThu = 0m;
                order.TrangThaiCocDo = "KHONG_CO";
            }
            return;
        }

        var captured = Math.Min(order.TongTienCocDo, Math.Max(0m, totalNetPaid - order.TienCocYeuCau));
        order.TienCocDoDaThu = Math.Max(order.TienCocDoDaThu, captured);
        if (order.TrangThaiCocDo is not ("DA_HOAN_VI" or "DA_HOAN_TIEN_MAT" or "DA_GIU_BOI_THUONG"))
            order.TrangThaiCocDo = order.TienCocDoDaThu >= order.TongTienCocDo ? "DA_THU" : "CHO_THU";
    }

    public static MucPhiHuyDoi? MatchFeeTier(ChinhSachHuyDoi policy, decimal hours) =>
        policy.MucPhiHuyDois.OrderBy(m => m.SoGioTuTruocTran)
            .FirstOrDefault(m => hours >= m.SoGioTuTruocTran && (m.SoGioDenTruocTran is null || hours < m.SoGioDenTruocTran))
        ?? policy.MucPhiHuyDois.OrderBy(m => m.SoGioTuTruocTran).FirstOrDefault();

    public static async Task<bool> FinalizeNoShowSettlementAndUnlockAsync(
        QuanLySanBaiContext db,
        DonDatSan order,
        decimal totalNetPaid,
        DateTime now)
    {
        if (!db.Entry(order).Collection(o => o.ChiTietDatSans).IsLoaded)
            await db.Entry(order).Collection(o => o.ChiTietDatSans).LoadAsync();

        var activeSlots = order.ChiTietDatSans
            .Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
            .ToList();

        if (order.TrangThai == "DA_XAC_NHAN"
            && activeSlots.Count > 0
            && activeSlots.All(c => c.TrangThaiSlot is "VANG_MAT" or "HOAN_THANH")
            && activeSlots.Any(c => c.TrangThaiSlot == "VANG_MAT")
            && totalNetPaid >= GrandTotalDue(order))
        {
            order.TrangThai = "HOAN_THANH";
            order.NgayCapNhat = now;
        }

        if (!order.NguoiDungId.HasValue)
            return false;

        var user = await db.NguoiDungs.SingleOrDefaultAsync(u => u.Id == order.NguoiDungId.Value);
        if (user is null || !user.BiKhoaDatSan)
            return false;

        await db.SaveChangesAsync();

        var noShowOrderIds = await db.DonDatSans.AsNoTracking()
            .Where(d => d.NguoiDungId == user.Id
                && d.TrangThai != "DA_HUY"
                && d.TrangThai != "HET_HAN"
                && d.ChiTietDatSans.Any(c => c.TrangThaiSlot == "VANG_MAT"))
            .Select(d => new
            {
                d.Id,
                d.TongTienSan,
                d.TongTienDichVu,
                d.TongPhiPhat,
                d.TienGiamGia,
                d.TongTienCocDo
            })
            .ToListAsync();

        foreach (var candidate in noShowOrderIds)
        {
            var due = Math.Max(0m, candidate.TongTienSan + candidate.TongTienDichVu + candidate.TongPhiPhat - candidate.TienGiamGia + candidate.TongTienCocDo);
            var paid = candidate.Id == order.Id
                ? totalNetPaid
                : await NetPaidAsync(db, candidate.Id);
            if (paid < due)
                return false;
        }

        user.BiKhoaDatSan = false;
        user.NgayCapNhat = now;
        return true;
    }

    public static async Task<(long OrderId, string OrderCode, decimal DebtAmount)?> GetUnpaidNoShowOrderAsync(
        QuanLySanBaiContext db,
        long userId)
    {
        var orders = await db.DonDatSans.AsNoTracking()
            .Where(d => d.NguoiDungId == userId
                && d.TrangThai != "DA_HUY"
                && d.TrangThai != "HET_HAN"
                && d.ChiTietDatSans.Any(c => c.TrangThaiSlot == "VANG_MAT"))
            .OrderByDescending(d => d.Id)
            .ToListAsync();

        foreach (var order in orders)
        {
            var due = GrandTotalDue(order);
            var paid = await NetPaidAsync(db, order.Id);
            if (due > paid)
                return (order.Id, order.MaDatSan, due - paid);
        }

        return null;
    }

    public static List<ChiTietDatSan> ActiveSlotsOrdered(IEnumerable<ChiTietDatSan> slots) =>
        slots.Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
            .OrderBy(c => c.NgaySuDung)
            .ThenBy(c => c.GioBatDau)
            .ToList();

    public static (ChiTietDatSan First, ChiTietDatSan Last, TimeOnly Start, TimeOnly End, int Count)? ActiveSlotSpan(IEnumerable<ChiTietDatSan> slots)
    {
        var list = ActiveSlotsOrdered(slots);
        if (list.Count == 0)
        {
            list = slots.Where(c => c.TrangThaiSlot != "DA_DOI")
                .OrderBy(c => c.NgaySuDung)
                .ThenBy(c => c.GioBatDau)
                .ToList();
        }
        if (list.Count == 0)
            list = slots.OrderBy(c => c.NgaySuDung).ThenBy(c => c.GioBatDau).ToList();
        if (list.Count == 0)
            return null;
        return (list[0], list[^1], list[0].GioBatDau, list[^1].GioKetThuc, list.Count);
    }

    public static string FormatSlotSpan(TimeOnly start, TimeOnly end, int count) =>
        count > 1 ? $"{VietnamTime.FormatSlot(start, end)} ({count} khung)" : VietnamTime.FormatSlot(start, end);
}

public static class QrCodeHelper
{
    public static string ToSvgDataUri(string text)
    {
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M);
        var svg = new QRCoder.SvgQRCode(data).GetGraphic(6);
        return "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));
    }
}

public class BusinessErrorFilter(ILogger<BusinessErrorFilter> logger) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        var exception = context.Exception;
        if (exception is FacilityAccessException) { context.Result = new ForbidResult(); context.ExceptionHandled = true; return; }
        var sql = exception as SqlException ?? (exception as DbUpdateException)?.InnerException as SqlException;
        if (exception is not BusinessException && sql is null) return;
        logger.LogWarning(exception, "Business operation rejected; request {RequestId}", context.HttpContext.TraceIdentifier);
        string message = exception is BusinessException ? exception.Message : sql!.Number switch
        {
            >= 51000 and < 51500 => sql.Message,
            2601 or 2627 => "Dữ liệu bị trùng. Kiểm tra tên, mã hoặc khoảng hiệu lực.",
            547 => "Dữ liệu không phù hợp ràng buộc hoặc đang được sử dụng.",
            1205 or -2 => "Dữ liệu đang được thao tác. Hãy tải lại và thử lại.",
            _ => "Không thể kết nối hoặc lưu dữ liệu. Vui lòng thử lại sau."
        };
        context.Result = new ViewResult { ViewName = "~/Views/Shared/BusinessError.cshtml", ViewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary(new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(), context.ModelState) { Model = message }, StatusCode = 400 };
        context.ExceptionHandled = true;
    }
}
