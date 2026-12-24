using System.Globalization;

namespace DoAnOlympics.Api.Services;

public static class GioVietNam
{
    private static readonly TimeZoneInfo MuiGio = TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows() ? "SE Asia Standard Time" : "Asia/Ho_Chi_Minh");

    public static DateTime BayGio()
    {
        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, MuiGio);
    }

    public static DateTime HomNay()
    {
        return BayGio().Date;
    }

    public static DateTime SangGioVn(DateTime thoiGianUtc)
    {
        return TimeZoneInfo.ConvertTimeFromUtc(ChuanHoaUtc(thoiGianUtc), MuiGio);
    }

    public static DateTime NgayCuaThoiDiem(DateTime thoiGianUtc)
    {
        return SangGioVn(thoiGianUtc).Date;
    }

    public static (DateTime TuUtc, DateTime DenUtc) KhoangNgayUtc(DateTime ngay)
    {
        var dauNgay = DateTime.SpecifyKind(ngay.Date, DateTimeKind.Unspecified);
        return (
            TimeZoneInfo.ConvertTimeToUtc(dauNgay, MuiGio),
            TimeZoneInfo.ConvertTimeToUtc(dauNgay.AddDays(1), MuiGio));
    }

    public static string HienThi(DateTime? thoiGianUtc, string dinhDang)
    {
        if (thoiGianUtc is null) return string.Empty;
        return SangGioVn(thoiGianUtc.Value).ToString(dinhDang, CultureInfo.InvariantCulture);
    }

    private static DateTime ChuanHoaUtc(DateTime thoiGian)
    {
        return thoiGian.Kind == DateTimeKind.Local
            ? thoiGian.ToUniversalTime()
            : DateTime.SpecifyKind(thoiGian, DateTimeKind.Utc);
    }
}