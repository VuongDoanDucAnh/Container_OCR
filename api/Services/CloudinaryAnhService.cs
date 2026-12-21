using System.Net;
using System.Runtime.InteropServices;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;

namespace DoAnOlympics.Api.Services;

public interface IAnhLuuTruService
{
    Task<string?> TaiLenAsync(byte[] anh, string thuMuc);
    Task<byte[]?> DocAnhAsync(string maAnh, string thuMuc, CancellationToken huy);
}

public class CloudinaryAnhService : IAnhLuuTruService
{
    private static readonly HttpClient HttpAnh = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    });

    private readonly Cloudinary? _cloudinary;
    private readonly ILogger<CloudinaryAnhService> _logger;

    public CloudinaryAnhService(IConfiguration config, ILogger<CloudinaryAnhService> logger)
    {
        _logger = logger;
        var cloudName = config["Cloudinary:CloudName"];
        var apiKey = config["Cloudinary:ApiKey"];
        var apiSecret = config["Cloudinary:ApiSecret"];

        if (!string.IsNullOrWhiteSpace(cloudName)
            && !string.IsNullOrWhiteSpace(apiKey)
            && !string.IsNullOrWhiteSpace(apiSecret))
        {
            _cloudinary = new Cloudinary(new Account(cloudName, apiKey, apiSecret));
            _cloudinary.Api.Secure = true;
        }
        else
        {
            _logger.LogWarning("Chưa cấu hình Cloudinary, ảnh sẽ không được lưu trữ.");
        }
    }

    public async Task<string?> TaiLenAsync(byte[] anh, string thuMuc)
    {
        if (_cloudinary is null || thuMuc is not ("odo" or "container")
            || anh.Length is 0 or > AnhAnToan.GioiHanByte)
            return null;

        try
        {
            using var luong = new MemoryStream(anh);
            var tenTep = $"a_{Guid.NewGuid():N}";
            var maAnh = $"{thuMuc}/{tenTep}";
            var thamSo = new ImageUploadParams
            {
                File = new FileDescription(tenTep, luong),
                PublicId = maAnh,
                AssetFolder = thuMuc,
                Type = "authenticated",
                Overwrite = false
            };

            var ketQua = await _cloudinary.UploadAsync(thamSo);
            if (ketQua.StatusCode == HttpStatusCode.OK
                && ketQua.PublicId == maAnh && ketQua.Type == "authenticated")
                return maAnh;

            _logger.LogWarning("Không lưu được ảnh Cloudinary. HTTP={HttpStatus}", (int)ketQua.StatusCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Không lưu được ảnh Cloudinary. LoaiLoi={LoaiLoi}", ex.GetType().Name);
        }

        return null;
    }

    public async Task<byte[]?> DocAnhAsync(string maAnh, string thuMuc, CancellationToken huy)
    {
        if (_cloudinary is null || !MaAnhHopLe(maAnh, thuMuc)) return null;

        using var han = CancellationTokenSource.CreateLinkedTokenSource(huy);
        han.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var url = _cloudinary.Api.UrlImgUp;
            if (maAnh.StartsWith(thuMuc + "/a_", StringComparison.Ordinal))
                url = url.Action("authenticated").Signed(true);

            using var phanHoi = await HttpAnh.GetAsync(url.BuildUrl(maAnh),
                HttpCompletionOption.ResponseHeadersRead, han.Token);
            if (!phanHoi.IsSuccessStatusCode || phanHoi.Content.Headers.ContentLength > AnhAnToan.GioiHanByte)
                return null;

            await using var nguon = await phanHoi.Content.ReadAsStreamAsync(han.Token);
            using var dich = new MemoryStream();
            var dem = new byte[64 * 1024];
            int soByte;
            while ((soByte = await nguon.ReadAsync(dem, han.Token)) > 0)
            {
                if (dich.Length + soByte > AnhAnToan.GioiHanByte) return null;
                dich.Write(dem, 0, soByte);
            }

            return dich.ToArray();
        }
        catch (OperationCanceledException) when (huy.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Không đọc được ảnh Cloudinary. LoaiLoi={LoaiLoi}", ex.GetType().Name);
            return null;
        }
    }

    internal static bool MaAnhHopLe(string? maAnh, string thuMuc)
    {
        if (thuMuc is not ("odo" or "container") || maAnh is null) return false;
        if (maAnh.Length == 32 && Guid.TryParseExact(maAnh, "N", out _)) return true;
        if (!maAnh.StartsWith(thuMuc + "/", StringComparison.Ordinal)) return false;

        var ten = maAnh.AsSpan(thuMuc.Length + 1);
        if (ten.StartsWith("a_", StringComparison.Ordinal)) ten = ten[2..];
        return ten.Length == 32 && Guid.TryParseExact(ten, "N", out _);
    }
}

internal static class AnhAnToan
{
    internal const int GioiHanByte = 10 * 1024 * 1024;
    private const long GioiHanDiemAnh = 25_000_000;
    private const int GioiHanEpodDaLuuByte = 22 * 1024 * 1024;
    private const long GioiHanEpodDaLuuDiemAnh = 50_000_000;
    private static readonly Guid BoDocJpeg = new("9456a480-e88b-43ea-9e73-0b2d9b71b1ca");
    private static readonly Guid BoDocPng = new("389ea17b-5078-4cde-b6ef-25c15175c751");
    private static readonly Guid GiaoDienBoDoc = new("9edde9e7-8dee-47ea-99df-e6faf2ed44bf");

    internal static string? XacDinhKieu(byte[]? anh, bool epodDaLuu = false)
    {
        int gioiHanByte = epodDaLuu ? GioiHanEpodDaLuuByte : GioiHanByte;
        long gioiHanDiem = epodDaLuu ? GioiHanEpodDaLuuDiemAnh : GioiHanDiemAnh;
        if (!OperatingSystem.IsWindows() || anh is null || anh.Length < 12 || anh.Length > gioiHanByte)
            return null;

        ReadOnlySpan<byte> noiDung = anh;
        if (noiDung.StartsWith(new byte[] { 255, 216, 255 }) && noiDung.EndsWith(new byte[] { 255, 217 }))
            return DocDuoc(anh, BoDocJpeg, gioiHanDiem) ? "image/jpeg" : null;

        if (noiDung.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            && noiDung.EndsWith(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 }))
            return DocDuoc(anh, BoDocPng, gioiHanDiem) ? "image/png" : null;

        return null;
    }

    private static bool DocDuoc(byte[] anh, Guid lopBoDoc, long gioiHanDiem)
    {
        int khoiTao = CoInitializeEx(0, 0);
        if (khoiTao < 0 && khoiTao != unchecked((int)0x80010106)) return false;

        nint luong = 0, boDoc = 0, khung = 0, boDem = 0;
        try
        {
            luong = SHCreateMemStream(anh, (uint)anh.Length);
            if (luong == 0
                || CoCreateInstance(lopBoDoc, 0, 1, GiaoDienBoDoc, out boDoc) < 0
                || PhuongThuc<KhoiTaoBoDoc>(boDoc, 4)(boDoc, luong, 0) < 0
                || PhuongThuc<LayKhung>(boDoc, 13)(boDoc, 0, out khung) < 0
                || PhuongThuc<LayKichThuoc>(khung, 3)(khung, out uint rong, out uint cao) < 0
                || rong is 0 or > 16384 || cao is 0 or > 16384 || (long)rong * cao > gioiHanDiem)
                return false;

            const int soDong = 32;
            uint buoc = rong * 8;
            boDem = Marshal.AllocHGlobal((int)buoc * soDong);
            var docDiemAnh = PhuongThuc<DocDiemAnh>(khung, 7);
            for (int y = 0; y < cao; y += soDong)
            {
                var vung = new VungDiemAnh { Y = y, Rong = (int)rong, Cao = Math.Min(soDong, (int)cao - y) };
                if (docDiemAnh(khung, in vung, buoc, buoc * (uint)vung.Cao, boDem) < 0)
                    return false;
            }

            return true;
        }
        finally
        {
            if (boDem != 0) Marshal.FreeHGlobal(boDem);
            if (khung != 0) Marshal.Release(khung);
            if (boDoc != 0) Marshal.Release(boDoc);
            if (luong != 0) Marshal.Release(luong);
            if (khoiTao >= 0) CoUninitialize();
        }
    }

    private static T PhuongThuc<T>(nint doiTuong, int viTri) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(doiTuong), viTri * IntPtr.Size));

    [StructLayout(LayoutKind.Sequential)]
    private struct VungDiemAnh { public int X, Y, Rong, Cao; }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int KhoiTaoBoDoc(nint doiTuong, nint luong, uint tuyChon);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int LayKhung(nint doiTuong, uint viTri, out nint khung);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int LayKichThuoc(nint doiTuong, out uint rong, out uint cao);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DocDiemAnh(nint doiTuong, in VungDiemAnh vung, uint buoc, uint kichThuoc, nint boDem);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint duPhong, uint cheDo);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid lop, nint ngoai, uint phamVi, in Guid giaoDien, out nint doiTuong);

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern nint SHCreateMemStream(byte[] duLieu, uint kichThuoc);
}
