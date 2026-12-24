using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace App_OCR;

internal static class OdoHelper
{
    internal const string MocBatDau = "bat-dau";
    internal const string MocKetThuc = "ket-thuc";

    private const string ApiBaseUrl = ApiCauHinh.DiaChiApi;
    private const int GioiHanAnh = 10 * 1024 * 1024;
    private static readonly TimeSpan ThoiGianCho = TimeSpan.FromSeconds(45);
    private static readonly HttpClient Http = new();
    private static readonly ConcurrentDictionary<ViTriOdo, byte> DangXuLy = new();

    internal static async Task<KetQuaGuiOdo> ChupVaGuiAsync(Page trang, AppShell.PhienTaiXe phien, int phanCongId,
        string moc, Func<Task<DuLieuKyNhanOdo?>>? taoKyNhan = null)
    {
        ViTriOdo viTri;
        try
        {
            viTri = TaoViTri(phien, phanCongId, moc);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or IOException)
        {
            return new(Loi: "Không mở được bản nháp cho tài khoản hiện tại.");
        }
        if (!DangXuLy.TryAdd(viTri, 0)) return new();
        try
        {
            var banNhap = await DocBanNhapAsync(viTri, phien.Huy);
            if (banNhap?.Odo is not null)
                return await GuiBanNhapAsync(phien, viTri, banNhap);

            var kyNhan = banNhap?.KyNhan;
            if (kyNhan is null && taoKyNhan is not null)
            {
                kyNhan = await taoKyNhan();
                if (kyNhan is null) return new();
            }

            if (banNhap is null)
            {
                banNhap = await ChupAnhAsync(kyNhan, phien.Huy);
                if (banNhap is null) return new();
                await LuuBanNhapAsync(viTri, banNhap);
            }

            if (Connectivity.Current.NetworkAccess == NetworkAccess.None)
                return new(Loi: "Ảnh ODO đã được giữ trên thiết bị. Mở lại mốc này khi có mạng để tiếp tục.");

            var ketQua = await XinPhieuAsync(phien, viTri, banNhap);
            if (ketQua is { HetPhien: true }) return new(HetPhien: true);
            if (!CoPhieu(ketQua))
            {
                if (ketQua?.MaLoi is "CHI_CO_TRIP" or "KHONG_PHAI_DONG_HO" or "ANH_KHONG_HOP_LE" or "KHONG_DOC_DUOC")
                {
                    var thayAnh = await trang.DisplayAlertAsync("Ảnh ODO chưa dùng được",
                        ThongBaoLoi(ketQua, "Không đọc được ảnh đồng hồ."), "Chụp ảnh khác", "Giữ ảnh");
                    phien.Huy.ThrowIfCancellationRequested();
                    if (thayAnh)
                    {
                        var anhMoi = await ChupAnhAsync(kyNhan, phien.Huy);
                        if (anhMoi is not null)
                        {
                            await LuuBanNhapAsync(viTri, anhMoi);
                            return new(Loi: "Ảnh mới đã được giữ. Mở lại mốc này để đọc và xác nhận ODO.");
                        }
                    }
                }
                return new(Loi: ThongBaoLoi(ketQua, "Chưa nhận được phiếu ảnh ODO. Ảnh đã được giữ để gửi lại."));
            }

            banNhap = banNhap with { Phieu = ketQua!.AnhPublicId };
            await LuuBanNhapAsync(viTri, banNhap);
            var thongDiep = ketQua.ThanhCong
                ? ketQua.CanhBao ?? "Kiểm tra số ODO tổng theo km trên đồng hồ rồi xác nhận."
                : "Nhập ODO tổng (km) trên đồng hồ, không nhập TRIP.";
            var tieuDe = moc == MocBatDau ? "ODO lúc bắt đầu chuyến" : "ODO lúc kết thúc chuyến";
            while (true)
            {
                phien.Huy.ThrowIfCancellationRequested();
                var nhap = await trang.DisplayPromptAsync(tieuDe, thongDiep, "Xác nhận", "Để sau", "Nhập ODO (km)", 7,
                    Keyboard.Numeric, ketQua.Odo?.ToString(CultureInfo.InvariantCulture) ?? "");
                phien.Huy.ThrowIfCancellationRequested();
                if (nhap is null) return new();
                if (int.TryParse(nhap.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var odo)
                    && odo is >= 0 and <= 9_999_999)
                {
                    banNhap = banNhap with { Odo = odo };
                    await LuuBanNhapAsync(viTri, banNhap);
                    return await GuiBanNhapAsync(phien, viTri, banNhap);
                }

                thongDiep = "Nhập ODO tổng, tối đa 7 chữ số.";
            }
        }
        catch (OperationCanceledException) when (phien.Huy.IsCancellationRequested)
        {
            return new();
        }
        catch (OperationCanceledException)
        {
            return new(Loi: "Máy chủ phản hồi quá lâu. Mở lại mốc ODO để gửi lại bản nháp.");
        }
        catch (Exception ex) when (ex is HttpRequestException or WebException)
        {
            return new(Loi: "Chưa kết nối được máy chủ. Mở lại mốc ODO để gửi lại bản nháp.");
        }
        catch (InvalidDataException)
        {
            return new(Loi: "Ảnh ODO phải có dữ liệu và không được vượt 10 MiB.");
        }
        catch (NotSupportedException)
        {
            return new(Loi: "Thiết bị không hỗ trợ chụp ảnh ODO.");
        }
        catch (Exception)
        {
            return new(Loi: "Chưa xử lý được ảnh hoặc bản nháp ODO. Thử lại sau.");
        }
        finally
        {
            DangXuLy.TryRemove(viTri, out _);
        }
    }

    internal static async Task<KetQuaGuiOdo> DongBoBanNhapAsync(AppShell.PhienTaiXe phien)
    {
        if (Connectivity.Current.NetworkAccess == NetworkAccess.None) return new();
        var daLuu = false;
        try
        {
            var thuMuc = TaoViTri(phien, 0, MocBatDau).ThuMuc;
            if (!Directory.Exists(thuMuc)) return new();

            foreach (var tep in Directory.EnumerateFiles(thuMuc, "*.json"))
            {
                phien.Huy.ThrowIfCancellationRequested();
                var ten = Path.GetFileNameWithoutExtension(tep);
                var tach = ten.IndexOf('-');
                if (tach < 1 || !int.TryParse(ten.AsSpan(0, tach), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var phanCongId)) continue;
                var moc = ten[(tach + 1)..];
                if (moc is not (MocBatDau or MocKetThuc)) continue;

                var viTri = new ViTriOdo(thuMuc, phanCongId, moc);
                if (!DangXuLy.TryAdd(viTri, 0)) continue;
                try
                {
                    var banNhap = await DocBanNhapAsync(viTri, phien.Huy);
                    if (banNhap?.Odo is null) continue;
                    var ketQua = await GuiBanNhapAsync(phien, viTri, banNhap);
                    if (ketQua.HetPhien) return ketQua;
                    daLuu |= ketQua.ThanhCong;
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    continue;
                }
                finally
                {
                    DangXuLy.TryRemove(viTri, out _);
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
            or UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            return new(ThanhCong: daLuu);
        }
        return new(ThanhCong: daLuu);
    }

    private static async Task<KetQuaGuiOdo> GuiBanNhapAsync(AppShell.PhienTaiXe phien, ViTriOdo viTri, BanNhapOdo banNhap)
    {
        if (banNhap.Odo is not int odo || string.IsNullOrWhiteSpace(banNhap.Phieu)) return new();
        if (Connectivity.Current.NetworkAccess == NetworkAccess.None)
            return new(Loi: "Ảnh và số ODO đã xác nhận được giữ trên thiết bị. Hãy kết nối mạng để gửi lại.");

        var phanHoi = await XacNhanAsync(phien, viTri, banNhap, odo);
        if (phanHoi?.MaLoi == "PHIEU_ODO_HET_HAN")
        {
            var phieuMoi = await XinPhieuAsync(phien, viTri, banNhap);
            if (phieuMoi is { HetPhien: true }) return new(HetPhien: true);
            if (!CoPhieu(phieuMoi))
                return new(Loi: ThongBaoLoi(phieuMoi, "Chưa gia hạn được phiếu. Ảnh và số ODO đã xác nhận vẫn được giữ."));

            banNhap = banNhap with { Phieu = phieuMoi!.AnhPublicId };
            await LuuBanNhapAsync(viTri, banNhap);
            phanHoi = await XacNhanAsync(phien, viTri, banNhap, odo);
        }

        if (phanHoi is { HetPhien: true }) return new(HetPhien: true);
        if (viTri.Moc == MocKetThuc && phanHoi is { ThanhCong: false, MaLoi: "ODO_KET_THUC_NHO_HON_BAT_DAU" })
        {
            await LuuBanNhapAsync(viTri, banNhap with { Odo = null });
            return new(Loi: "ODO cuối nhỏ hơn ODO đầu. Ảnh và ký nhận đã được giữ. Mở lại mốc kết thúc để sửa số ODO.");
        }
        if (phanHoi is not { ThanhCong: true })
            return new(Loi: ThongBaoLoi(phanHoi, "Máy chủ chưa xác nhận đã lưu. Bản nháp vẫn được giữ."));

        phien.Huy.ThrowIfCancellationRequested();
        File.Delete(viTri.DuongDan);
        return new(ThanhCong: true);
    }

    private static async Task<PhanHoiOdo?> XinPhieuAsync(AppShell.PhienTaiXe phien, ViTriOdo viTri, BanNhapOdo banNhap)
    {
        using var form = new MultipartFormDataContent();
        var anh = new ByteArrayContent(banNhap.Anh);
        anh.Headers.ContentType = MediaTypeHeaderValue.TryParse(banNhap.KieuAnh, out var mime) ? mime : new("image/jpeg");
        form.Add(anh, "anh", "odo");
        form.Add(new StringContent(viTri.PhanCongId.ToString(CultureInfo.InvariantCulture)), "phanCongId");
        form.Add(new StringContent(viTri.Moc), "moc");

        using var huy = CancellationTokenSource.CreateLinkedTokenSource(phien.Huy);
        huy.CancelAfter(ThoiGianCho);
        return await GuiAsync(phien, "/api/trangchu/doc-odo", form, huy.Token);
    }

    private static async Task<PhanHoiOdo?> XacNhanAsync(AppShell.PhienTaiXe phien, ViTriOdo viTri, BanNhapOdo banNhap, int odo)
    {
        using var noiDung = viTri.Moc == MocBatDau
            ? JsonContent.Create(new XacNhanOdoDau(odo, banNhap.Phieu!), JsonOdo.Default.XacNhanOdoDau)
            : JsonContent.Create(new XacNhanOdoCuoi(odo, banNhap.Phieu!, banNhap.KyNhan?.NguoiKyTen,
                banNhap.KyNhan?.AnhChuKy, banNhap.KyNhan?.AnhGiaoHang), JsonOdo.Default.XacNhanOdoCuoi);
        var action = viTri.Moc == MocBatDau ? "bat-dau" : "hoan-thanh";
        return await GuiAsync(phien, $"/api/trangchu/chuyen/{viTri.PhanCongId}/{action}", noiDung, phien.Huy);
    }

    private static async Task<PhanHoiOdo?> GuiAsync(AppShell.PhienTaiXe phien, string duongDan, HttpContent noiDung,
        CancellationToken huy)
    {
        using var yeuCau = new HttpRequestMessage(HttpMethod.Post, ApiBaseUrl + duongDan) { Content = noiDung };
        yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", phien.Jwt);
        using var phanHoi = await Http.SendAsync(yeuCau, huy);
        if (phanHoi.StatusCode == HttpStatusCode.Unauthorized) return new() { HetPhien = true };
        try
        {
            var ketQua = await phanHoi.Content.ReadFromJsonAsync(JsonOdo.Default.PhanHoiOdo, huy);
            huy.ThrowIfCancellationRequested();
            return ketQua is not null && !phanHoi.IsSuccessStatusCode ? ketQua with { ThanhCong = false } : ketQua;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool CoPhieu(PhanHoiOdo? phanHoi) =>
        !string.IsNullOrWhiteSpace(phanHoi?.AnhPublicId) &&
        (phanHoi.ThanhCong || phanHoi.MaLoi == "LOI_DICH_VU_AI");

    private static string ThongBaoLoi(PhanHoiOdo? phanHoi, string macDinh) =>
        string.IsNullOrWhiteSpace(phanHoi?.Loi) ? macDinh :
        string.IsNullOrWhiteSpace(phanHoi.HuongGiaiQuyet) ? phanHoi.Loi : $"{phanHoi.Loi}. {phanHoi.HuongGiaiQuyet}";

    private static async Task<BanNhapOdo?> ChupAnhAsync(DuLieuKyNhanOdo? kyNhan, CancellationToken huy)
    {
        if (!MediaPicker.Default.IsCaptureSupported) throw new NotSupportedException();
        var tep = await MediaPicker.Default.CapturePhotoAsync();
        huy.ThrowIfCancellationRequested();
        if (tep is null) return null;

        using var luong = await tep.OpenReadAsync();
        using var anh = new MemoryStream();
        var dem = new byte[64 * 1024];
        int daDoc;
        while ((daDoc = await luong.ReadAsync(dem, huy)) > 0)
        {
            if (anh.Length + daDoc > GioiHanAnh) throw new InvalidDataException();
            anh.Write(dem, 0, daDoc);
        }
        if (anh.Length == 0) throw new InvalidDataException();

        return new BanNhapOdo(anh.ToArray(), tep.ContentType, KyNhan: kyNhan);
    }

    private static ViTriOdo TaoViTri(AppShell.PhienTaiXe phien, int phanCongId, string moc)
    {
        var phan = phien.Jwt.Split('.');
        if (phan.Length != 3) throw new FormatException();
        var noiDung = phan[1].Replace('-', '+').Replace('_', '/');
        using var json = JsonDocument.Parse(Convert.FromBase64String(noiDung.PadRight((noiDung.Length + 3) / 4 * 4, '=')));
        if (!json.RootElement.TryGetProperty("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier", out var claim)
            || claim.ValueKind != JsonValueKind.String
            || !int.TryParse(claim.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var driverId)
            || driverId <= 0)
            throw new FormatException();

        var khoa = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{ApiBaseUrl}|{driverId}")));
#if ANDROID
        var goc = Android.App.Application.Context.NoBackupFilesDir?.AbsolutePath ?? throw new IOException();
#else
        var goc = FileSystem.AppDataDirectory;
#endif
        return new ViTriOdo(Path.Combine(goc, "odo", khoa), phanCongId, moc);
    }

    private static async Task<BanNhapOdo?> DocBanNhapAsync(ViTriOdo viTri, CancellationToken huy)
    {
        if (!File.Exists(viTri.DuongDan)) return null;
        using var tep = File.OpenRead(viTri.DuongDan);
        return await JsonSerializer.DeserializeAsync(tep, JsonOdo.Default.BanNhapOdo, huy)
            ?? throw new InvalidDataException();
    }

    private static async Task LuuBanNhapAsync(ViTriOdo viTri, BanNhapOdo banNhap)
    {
        Directory.CreateDirectory(viTri.ThuMuc);
        var tam = viTri.DuongDan + ".tmp";
        await using (var tep = new FileStream(tam, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(tep, banNhap, JsonOdo.Default.BanNhapOdo);
            tep.Flush(flushToDisk: true);
        }
        File.Move(tam, viTri.DuongDan, overwrite: true);
    }

    private sealed record ViTriOdo(string ThuMuc, int PhanCongId, string Moc)
    {
        internal string DuongDan => Path.Combine(ThuMuc, $"{PhanCongId}-{Moc}.json");
    }
}

internal sealed record KetQuaGuiOdo(bool ThanhCong = false, bool HetPhien = false, string? Loi = null);

internal sealed record BanNhapOdo(byte[] Anh, string? KieuAnh, string? Phieu = null, int? Odo = null,
    DuLieuKyNhanOdo? KyNhan = null);

internal sealed record DuLieuKyNhanOdo(string NguoiKyTen, byte[]? AnhChuKy, byte[]? AnhGiaoHang);

internal sealed record XacNhanOdoDau(int OdoBatDau, string AnhOdoPublicId);

internal sealed record XacNhanOdoCuoi(int OdoKetThuc, string AnhOdoPublicId, string? NguoiKyTen,
    byte[]? AnhChuKyBase64, byte[]? AnhGiaoHangBase64);

internal sealed record PhanHoiOdo
{
    public bool ThanhCong { get; init; }
    public int? Odo { get; init; }
    public string? AnhPublicId { get; init; }
    public string? CanhBao { get; init; }
    public string? Loi { get; init; }
    public string? HuongGiaiQuyet { get; init; }
    public string? MaLoi { get; init; }
    [JsonIgnore]
    public bool HetPhien { get; init; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(BanNhapOdo))]
[JsonSerializable(typeof(XacNhanOdoDau))]
[JsonSerializable(typeof(XacNhanOdoCuoi))]
[JsonSerializable(typeof(PhanHoiOdo))]
internal partial class JsonOdo : JsonSerializerContext;
