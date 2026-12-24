using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using DoAnOlympics.Api.DTOs;
using DoAnOlympics.Api.Validators;

namespace DoAnOlympics.Api.Services;

public sealed class OcrShadowService : BackgroundService
{
    public const string TenHttpClient = "OcrShadow";
    private const int GioiHanSoAnh = 4;
    private const int GioiHanBoNhoByte = 20 * 1024 * 1024;
    private const int DuPhongPhanHoiMs = 750;
    private const string HeaderNganSachOcr = "X-AoDA-Ocr-Budget-Ms";
    private const string HeaderSoLuotOcr = "X-AoDA-Ocr-Passes";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<OcrShadowService> _logger;
    private readonly DichVu? _odo;
    private readonly DichVu? _nhienLieu;
    private readonly HangDoi _hangContainer = new();
    private readonly HangDoi _hangPaddle = new();

    public OcrShadowService(IHttpClientFactory httpClientFactory, IConfiguration config, ILogger<OcrShadowService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;

        _odo = DocCauHinh(config, "Odo", 90_000);
        _nhienLieu = DocCauHinh(config, "NhienLieu", 45_000);
    }

    private DichVu? DocCauHinh(IConfiguration config, string loai, int timeoutMs)
    {
        var caiDat = config.GetSection($"OcrShadow:{loai}");
        if (!bool.TryParse(caiDat["Bat"], out bool bat) || !bat)
        {
            return null;
        }

        string? timeout = caiDat["TimeoutMs"];
        bool timeoutHopLe = timeout is null ||
            (int.TryParse(timeout, NumberStyles.None, CultureInfo.InvariantCulture, out timeoutMs)
                && timeoutMs is > 0 and <= 300_000);
        if (!timeoutHopLe || !Uri.TryCreate(caiDat["Url"], UriKind.Absolute, out var diaChi) ||
            !DiaChiHopLe(diaChi))
        {
            GhiBoQua(loai, Guid.Empty, "CAU_HINH_KHONG_HOP_LE");
            return null;
        }

        return new(loai, diaChi, TimeSpan.FromMilliseconds(timeoutMs));
    }

    internal CheDoContainer LayCheDoContainer() => _config["OcrContainer:CheDo"]?.Trim().ToUpperInvariant() switch
    {
        "SHADOW" => CheDoContainer.Shadow,
        "OCRFIRST" => CheDoContainer.OcrFirst,
        "OCRONLY" => CheDoContainer.OcrOnly,
        _ => CheDoContainer.Gemini
    };

    private static bool DiaChiHopLe(Uri diaChi) => diaChi.Scheme is "http" or "https" &&
        diaChi.UserInfo.Length == 0 && diaChi.Query.Length == 0 && diaChi.Fragment.Length == 0;

    private Uri? LayDiaChiContainer() =>
        Uri.TryCreate(_config["OcrContainer:Url"] ?? _config["OcrShadow:Container:Url"], UriKind.Absolute, out var diaChi)
            && DiaChiHopLe(diaChi) ? diaChi : null;

    internal TimeSpan LayTimeoutOcrFirst() =>
        int.TryParse(_config["OcrContainer:TimeoutOcrMs"], NumberStyles.None, CultureInfo.InvariantCulture, out int ms)
            && ms is > 0 and <= 16_000 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.FromSeconds(14);

    public LuotDoiChieu? ThuXepHang(byte[] anh, string? kieuNoiDung)
    {
        var diaChi = LayDiaChiContainer();
        var timeout = _config["OcrShadow:Container:TimeoutMs"];
        int timeoutMs = 30_000;
        if (diaChi is null || (timeout is not null &&
            (!int.TryParse(timeout, NumberStyles.None, CultureInfo.InvariantCulture, out timeoutMs)
                || timeoutMs is <= 0 or > 300_000)))
        {
            GhiLog(Guid.Empty, "CAU_HINH_KHONG_HOP_LE", "CHUA_GOI_GEMINI", null, TimeSpan.Zero);
            return null;
        }

        return ThuXepHang(_hangContainer, new("Container", diaChi, TimeSpan.FromMilliseconds(timeoutMs)), anh, kieuNoiDung);
    }

    internal async Task<KetQuaContainerTrucTiep> DocContainerTruocAsync(byte[] anh, string? kieuNoiDung,
        TimeSpan nganSach, long batDau, CancellationToken huy)
    {
        var diaChi = LayDiaChiContainer();
        if (diaChi is null)
        {
            return new("CAU_HINH_KHONG_HOP_LE", []);
        }

        var kieuAnh = kieuNoiDung?.Trim().ToLowerInvariant();
        if (anh.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            kieuAnh = "image/png";
        }
        if (kieuAnh is not ("image/jpeg" or "image/png"))
        {
            return new("ANH_BI_TU_CHOI", []);
        }

        try
        {
            using var http = _httpClientFactory.CreateClient(TenHttpClient);
            using var form = TaoFormAnh(anh, kieuAnh);
            using var phanHoi = await GuiAnhCoNganSachAsync(http, diaChi, form, nganSach, batDau, huy);
            if (phanHoi is null)
            {
                return new("KHONG_DU_NGAN_SACH_FASTAPI", []);
            }
            if ((int)phanHoi.StatusCode is 400 or 413 or 415 or 422)
            {
                return new("ANH_BI_TU_CHOI", []);
            }
            var ketQua = await DocFastApiAsync(phanHoi, "Container", huy, docTrucTiep: true);
            return new(ketQua.TrangThai, ketQua.UngVien ?? []);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return new("LOI_HTTP", []);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            return new("SAI_HOP_DONG_JSON", []);
        }
    }

    internal CheDoOdo LayCheDoOdo() => _config["OcrOdo:CheDo"]?.Trim().ToUpperInvariant() switch
    {
        "SHADOW" => CheDoOdo.Shadow,
        "OCRFIRST" => CheDoOdo.OcrFirst,
        "OCRONLY" => CheDoOdo.OcrOnly,
        null when _odo is not null => CheDoOdo.Shadow,
        _ => CheDoOdo.Gemini
    };

    private Uri? LayDiaChiOdo() =>
        Uri.TryCreate(_config["OcrOdo:Url"] ?? _config["OcrShadow:Odo:Url"], UriKind.Absolute, out var diaChi)
        && DiaChiHopLe(diaChi) ? diaChi : null;

    internal TimeSpan LayTimeoutOdoTrucTiep() =>
        int.TryParse(_config["OcrOdo:TimeoutOcrMs"], NumberStyles.None, CultureInfo.InvariantCulture, out int ms)
        && ms is > 0 and <= 31_000 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.FromSeconds(30);

    public LuotDoiChieu? ThuXepHangOdo(byte[] anh, string? kieuNoiDung)
    {
        if (LayCheDoOdo() != CheDoOdo.Shadow)
        {
            return null;
        }

        var diaChi = LayDiaChiOdo();
        return diaChi is null ? null : ThuXepHang(_hangPaddle,
            new("Odo", diaChi, _odo?.Timeout ?? TimeSpan.FromSeconds(90)), anh, kieuNoiDung);
    }

    internal async Task<KetQuaOdoTrucTiep> DocOdoTruocAsync(byte[] anh, string? kieuNoiDung,
        TimeSpan nganSach, long batDau, CancellationToken huy)
    {
        var diaChi = LayDiaChiOdo();
        if (diaChi is null)
        {
            return new("CAU_HINH_KHONG_HOP_LE", LoiKyThuat: true);
        }

        var kieuAnh = kieuNoiDung?.Trim().ToLowerInvariant();
        if (kieuAnh is not ("image/jpeg" or "image/png"))
        {
            return new("ANH_BI_TU_CHOI");
        }

        try
        {
            using var http = _httpClientFactory.CreateClient(TenHttpClient);
            using var form = TaoFormAnh(anh, kieuAnh);
            using var phanHoi = await GuiAnhCoNganSachAsync(http, diaChi, form, nganSach, batDau, huy, 31_000);
            if (phanHoi is null)
            {
                return new("KHONG_DU_NGAN_SACH_FASTAPI", LoiKyThuat: true, SoLuot: 0);
            }
            if ((int)phanHoi.StatusCode is 400 or 413 or 415 or 422)
            {
                return new("ANH_BI_TU_CHOI");
            }

            var ketQua = await DocFastApiAsync(phanHoi, "Odo", huy);
            if (ketQua.TrangThai is not ("DOC_DUOC" or "CAN_XAC_NHAN" or "MAU_THUAN" or "KHONG_DOC_DUOC"))
            {
                return new(ketQua.TrangThai, LoiKyThuat: true);
            }

            int? soLuot = phanHoi.Headers.TryGetValues(HeaderSoLuotOcr, out var giaTri)
                && int.TryParse(giaTri.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int dem)
                && dem is >= 0 and <= 2 ? dem : null;
            bool hetNganSach = ketQua.TrangThai == "KHONG_DOC_DUOC" && ketQua.MaLyDo == "HET_NGAN_SACH"
                && ketQua.LoaiDuLieu == "KHONG_RO";
            return new(ketQua.TrangThai, ketQua.LoaiDuLieu, ketQua.Odo, ketQua.DonVi, ketQua.MaLyDo,
                LoiKyThuat: hetNganSach, SoLuot: soLuot);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or NotSupportedException)
        {
            return new("LOI_FASTAPI_ODO", LoiKyThuat: true);
        }
    }

    internal CheDoNhienLieu LayCheDoNhienLieu() => _config["OcrNhienLieu:CheDo"]?.Trim().ToUpperInvariant() switch
    {
        "SHADOW" => CheDoNhienLieu.Shadow,
        "OCRFIRST" => CheDoNhienLieu.OcrFirst,
        "OCRONLY" => CheDoNhienLieu.OcrOnly,
        null when _nhienLieu is not null => CheDoNhienLieu.Shadow,
        _ => CheDoNhienLieu.Gemini
    };

    private Uri? LayDiaChiNhienLieu() =>
        Uri.TryCreate(_config["OcrNhienLieu:Url"] ?? _config["OcrShadow:NhienLieu:Url"], UriKind.Absolute, out var diaChi)
        && DiaChiHopLe(diaChi) ? diaChi : null;

    internal TimeSpan LayTimeoutNhienLieuTrucTiep() =>
        int.TryParse(_config["OcrNhienLieu:TimeoutOcrMs"], NumberStyles.None, CultureInfo.InvariantCulture, out int ms)
        && ms is > 0 and <= 31_000 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.FromSeconds(28);

    public LuotDoiChieu? ThuXepHangNhienLieu(byte[] anh, string? kieuNoiDung)
    {
        if (LayCheDoNhienLieu() != CheDoNhienLieu.Shadow)
        {
            return null;
        }

        var diaChi = LayDiaChiNhienLieu();
        return diaChi is null ? null : ThuXepHang(_hangPaddle,
            new("NhienLieu", diaChi, _nhienLieu?.Timeout ?? TimeSpan.FromSeconds(45)), anh, kieuNoiDung);
    }

    internal async Task<KetQuaNhienLieuTrucTiep> DocNhienLieuTruocAsync(byte[] anh, string? kieuNoiDung,
        TimeSpan nganSach, long batDau, CancellationToken huy)
    {
        var diaChi = LayDiaChiNhienLieu();
        if (diaChi is null)
        {
            return new("CAU_HINH_KHONG_HOP_LE", LoiKyThuat: true);
        }
        var kieuAnh = kieuNoiDung?.Trim().ToLowerInvariant();
        if (kieuAnh is not ("image/jpeg" or "image/png"))
        {
            return new("ANH_BI_TU_CHOI");
        }

        try
        {
            using var http = _httpClientFactory.CreateClient(TenHttpClient);
            using var form = TaoFormAnh(anh, kieuAnh);
            using var phanHoi = await GuiAnhCoNganSachAsync(http, diaChi, form, nganSach, batDau, huy, 31_000);
            if (phanHoi is null)
            {
                return new("KHONG_DU_NGAN_SACH_FASTAPI", LoiKyThuat: true, SoLuot: 0);
            }
            if ((int)phanHoi.StatusCode is 400 or 413 or 415 or 422)
            {
                return new("ANH_BI_TU_CHOI");
            }

            var ketQua = await DocFastApiAsync(phanHoi, "NhienLieu", huy, docTrucTiep: true);
            bool loiKyThuat = ketQua.TrangThai is not ("DOC_DUOC" or "CAN_XAC_NHAN" or "MAU_THUAN" or "KHONG_DOC_DUOC")
                || ketQua.MaLyDo == "HET_NGAN_SACH";
            int? soLuot = phanHoi.Headers.TryGetValues(HeaderSoLuotOcr, out var giaTri)
                && int.TryParse(giaTri.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int dem)
                && dem is >= 0 and <= 4 ? dem : null;
            return new(ketQua.TrangThai, LoiKyThuat: loiKyThuat, SoLuot: soLuot,
                LoaiAnh: ketQua.LoaiDuLieu, MaLyDo: ketQua.MaLyDo, SoLit: ketQua.SoLit, DonGia: ketQua.DonGia,
                ThanhTien: ketQua.ThanhTien, ChiSoCongDon: ketQua.ChiSoCongDon);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or NotSupportedException)
        {
            return new("LOI_FASTAPI_NHIEN_LIEU", LoiKyThuat: true);
        }
    }

    private LuotDoiChieu? ThuXepHang(HangDoi hang, DichVu? dichVu, byte[] anh, string? kieuNoiDung)
    {
        if (dichVu is null)
        {
            return null;
        }

        Guid maDoiChieu = Guid.NewGuid();
        kieuNoiDung = kieuNoiDung?.Trim().ToLowerInvariant();
        if (kieuNoiDung is not ("image/jpeg" or "image/png"))
        {
            GhiBoQua(dichVu.Loai, maDoiChieu, "DINH_DANG_KHONG_HO_TRO");
            return null;
        }

        lock (hang.Khoa)
        {
            if (hang.SoAnh < GioiHanSoAnh && anh.LongLength <= GioiHanBoNhoByte - hang.SoByteAnh)
            {
                var luot = new LuotDoiChieu(dichVu, maDoiChieu, anh, kieuNoiDung);
                if (hang.Kenh.Writer.TryWrite(luot))
                {
                    hang.SoAnh++;
                    hang.SoByteAnh += anh.LongLength;
                    return luot;
                }
            }
        }

        GhiBoQua(dichVu.Loai, maDoiChieu, "HANG_DOI_KHONG_NHAN_ANH");
        return null;
    }

    protected override Task ExecuteAsync(CancellationToken dung) => Task.WhenAll(
        XuLyHangAsync(_hangContainer, dung),
        XuLyHangAsync(_hangPaddle, dung));

    private async Task XuLyHangAsync(HangDoi hang, CancellationToken dung)
    {
        try
        {
            await foreach (var luot in hang.Kenh.Reader.ReadAllAsync(dung))
            {
                try
                {
                    await DoiChieuAsync(luot, dung);
                }
                catch (Exception)
                {
                    GhiBoQua(luot.DichVu.Loai, luot.MaDoiChieu, "LOI_SHADOW", Stopwatch.GetElapsedTime(luot.BatDau));
                }
                finally
                {
                    lock (hang.Khoa)
                    {
                        hang.SoAnh--;
                        hang.SoByteAnh -= luot.Anh.LongLength;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (dung.IsCancellationRequested)
        {
        }
        finally
        {
            hang.Kenh.Writer.TryComplete();
            while (hang.Kenh.Reader.TryRead(out _))
            {
            }
        }
    }

    private async Task DoiChieuAsync(LuotDoiChieu luot, CancellationToken dung)
    {
        TimeSpan conLai = luot.DichVu.Timeout - Stopwatch.GetElapsedTime(luot.BatDau);
        using var gioiHan = CancellationTokenSource.CreateLinkedTokenSource(dung);
        var fastApi = new KetQuaQuanSat("QUA_HAN_HANG_DOI");
        int? httpStatus = null;
        TimeSpan? doTreFastApi = null;
        if (conLai > TimeSpan.Zero)
        {
            gioiHan.CancelAfter(conLai);
            long batDauGoi = Stopwatch.GetTimestamp();
            try
            {
                using var http = _httpClientFactory.CreateClient(TenHttpClient);
                using var form = TaoFormAnh(luot.Anh, luot.KieuNoiDung);

                using var phanHoi = luot.DichVu.Loai == "Container"
                    ? await GuiAnhCoNganSachAsync(http, luot.DichVu.Url, form, luot.DichVu.Timeout, luot.BatDau, gioiHan.Token)
                    : await http.PostAsync(luot.DichVu.Url, form, gioiHan.Token);
                if (phanHoi is not null)
                {
                    httpStatus = (int)phanHoi.StatusCode;
                    fastApi = await DocFastApiAsync(phanHoi, luot.DichVu.Loai, gioiHan.Token);
                }
            }
            catch (OperationCanceledException) when (dung.IsCancellationRequested)
            {
                fastApi = new("DUNG_DICH_VU");
            }
            catch (OperationCanceledException) when (gioiHan.IsCancellationRequested)
            {
                fastApi = new("TIMEOUT");
            }
            catch (HttpRequestException ex)
            {
                fastApi = new(ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                    ? "MAT_KET_NOI" : "LOI_HTTP");
            }
            catch (JsonException)
            {
                fastApi = new("SAI_HOP_DONG_JSON");
            }
            finally
            {
                doTreFastApi = Stopwatch.GetElapsedTime(batDauGoi);
            }
        }

        var gemini = new KetQuaQuanSat("GEMINI_CHUA_CO_KET_QUA");
        if (conLai > TimeSpan.Zero || luot.KetQuaGemini.IsCompleted)
        {
            try
            {
                var ketQua = await luot.KetQuaGemini.WaitAsync(gioiHan.Token);
                gemini = PhanLoaiGemini(ketQua);
            }
            catch (OperationCanceledException) when (gioiHan.IsCancellationRequested)
            {
            }
        }

        bool? khop = fastApi.MaContainer is not null && gemini.MaContainer is not null
            ? string.Equals(fastApi.MaContainer, gemini.MaContainer, StringComparison.Ordinal)
            : null;
        var tongTre = Stopwatch.GetElapsedTime(luot.BatDau);
        if (luot.DichVu.Loai == "Container")
        {
            GhiLog(luot.MaDoiChieu, fastApi.TrangThai, gemini.TrangThai, khop, tongTre, httpStatus, doTreFastApi);
        }
        else
        {
            GhiLogPaddle(luot.DichVu.Loai, luot.MaDoiChieu, fastApi, gemini, tongTre, httpStatus, doTreFastApi);
        }
    }

    private static async Task<HttpResponseMessage?> GuiAnhCoNganSachAsync(HttpClient http, Uri diaChi,
        MultipartFormDataContent form, TimeSpan nganSach, long batDau, CancellationToken huy, int tranMs = 30_000)
    {
        double conLaiMs = (nganSach - Stopwatch.GetElapsedTime(batDau)).TotalMilliseconds - DuPhongPhanHoiMs;
        int ms = (int)Math.Floor(Math.Min(conLaiMs, tranMs));
        if (ms <= 0) return null;

        using var yeuCau = new HttpRequestMessage(HttpMethod.Post, diaChi) { Content = form };
        yeuCau.Headers.Add(HeaderNganSachOcr, ms.ToString(CultureInfo.InvariantCulture));
        return await http.SendAsync(yeuCau, huy);
    }

    private static MultipartFormDataContent TaoFormAnh(byte[] anh, string kieuNoiDung)
    {
        var form = new MultipartFormDataContent();
        var noiDungAnh = new ByteArrayContent(anh);
        noiDungAnh.Headers.ContentType = new MediaTypeHeaderValue(kieuNoiDung);
        form.Add(noiDungAnh, "anh", kieuNoiDung == "image/png" ? "anh.png" : "anh.jpg");
        return form;
    }

    private static async Task<KetQuaQuanSat> DocFastApiAsync(HttpResponseMessage phanHoi, string loai, CancellationToken huy,
        bool docTrucTiep = false)
    {
        if (phanHoi.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            try
            {
                var loi = await phanHoi.Content.ReadFromJsonAsync<PhanHoiFastApi>(huy);
                return new(loi?.MaLoi switch
                {
                    "DICH_VU_CHUA_SAN_SANG" => "DICH_VU_CHUA_SAN_SANG",
                    "DICH_VU_DANG_BAN" => "DICH_VU_DANG_BAN",
                    _ => "HTTP_503"
                });
            }
            catch (JsonException)
            {
                return new("HTTP_503");
            }
        }

        if (!phanHoi.IsSuccessStatusCode)
        {
            return new("LOI_HTTP");
        }

        var ketQua = await phanHoi.Content.ReadFromJsonAsync<PhanHoiFastApi>(huy);
        if (ketQua?.PhienBan != "1" || ketQua.MoPhong is null || ketQua.DuLieu is null)
        {
            return new("SAI_HOP_DONG_JSON");
        }

        if (ketQua.MoPhong == true)
        {
            return new("MO_PHONG");
        }

        if (loai != "Container")
        {
            return DocPaddle(ketQua, loai, docTrucTiep);
        }

        var ma = ChuanHoaMaHopLe(ketQua.DuLieu.MaContainer);
        if (docTrucTiep)
        {
            var ungVien = DocUngVienContainer(ketQua.DuLieu.UngVien);
            return ketQua.TrangThai switch
            {
                "DOC_DUOC" when ketQua.DuLieu.CachDoc == "doc_du_11" && ketQua.TruongNghiNgo is { Length: 0 } &&
                    ketQua.DuLieu.ChecksumHopLe == true && ungVien is [var duyNhat] &&
                    ketQua.DuLieu.UngVien.GetArrayLength() == 1 && duyNhat == ma =>
                    new("DOC_DUOC", ma, UngVien: ungVien),
                "DOC_DUOC" or "CAN_XAC_NHAN" => new("CAN_XAC_NHAN", UngVien: ungVien),
                "MAU_THUAN" => new("MAU_THUAN", UngVien: ungVien.Length >= 2 ? ungVien : []),
                "KHONG_DOC_DUOC" when ketQua.MaLyDo == "HET_NGAN_SACH" => new("HET_NGAN_SACH_FASTAPI"),
                "KHONG_DOC_DUOC" => new("KHONG_DOC_DUOC"),
                _ => new("SAI_HOP_DONG_JSON")
            };
        }
        return ketQua.TrangThai switch
        {
            "DOC_DUOC" when ketQua.DuLieu.ChecksumHopLe == true && ma is not null => new("DOC_DUOC", ma),
            "CAN_XAC_NHAN" or "MAU_THUAN" or "KHONG_DOC_DUOC" => new(ketQua.TrangThai),
            _ => new("SAI_HOP_DONG_JSON")
        };
    }

    private static string[] DocUngVienContainer(JsonElement duLieu)
    {
        if (duLieu.ValueKind != JsonValueKind.Array) return [];

        var ungVien = new List<string>();
        foreach (var muc in duLieu.EnumerateArray())
        {
            if (muc.ValueKind != JsonValueKind.String) continue;

            var ma = ChuanHoaMaHopLe(muc.GetString());
            if (ma is not null && ma[3] is 'U' or 'J' or 'Z') ungVien.Add(ma);
        }
        return ungVien.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static KetQuaQuanSat DocPaddle(PhanHoiFastApi ketQua, string loai, bool docTrucTiep)
    {
        if (ketQua.TrangThai is not ("DOC_DUOC" or "CAN_XAC_NHAN" or "MAU_THUAN" or "KHONG_DOC_DUOC"))
        {
            return new("SAI_HOP_DONG_JSON");
        }

        var duLieu = ketQua.DuLieu!;
        bool coGiaTri = ketQua.TrangThai is "CAN_XAC_NHAN" or "DOC_DUOC";
        if (loai == "Odo")
        {
            return duLieu.LoaiChiSo switch
            {
                "ODO_TONG" when coGiaTri => new(ketQua.TrangThai, LoaiDuLieu: "ODO_TONG",
                    Odo: duLieu.OdoTong, DonVi: duLieu.DonVi, MaLyDo: ketQua.MaLyDo),
                "ODO_TONG" or "TRIP" or "KHONG_RO" => new(ketQua.TrangThai, LoaiDuLieu: duLieu.LoaiChiSo,
                    MaLyDo: ketQua.MaLyDo),
                _ => new("SAI_HOP_DONG_JSON")
            };
        }

        if (docTrucTiep)
        {
            return duLieu.LoaiAnh switch
            {
                "MAN_LED" when coGiaTri && duLieu.HeSoGiaDinh == 1 && duLieu.CachDocSoLit == "DAU_THAP_PHAN"
                    && duLieu.KhopSoLieu == true && duLieu.SoLit is > 0 and <= 2000
                    && duLieu.DonGia is >= 5000 and <= 50000 && duLieu.ThanhTienDoc is > 0 and <= 101_000_000
                    && Math.Abs(duLieu.SoLit.Value * duLieu.DonGia.Value - duLieu.ThanhTienDoc.Value)
                        <= duLieu.SoLit.Value * duLieu.DonGia.Value * 0.01m =>
                    new(ketQua.TrangThai, LoaiDuLieu: "MAN_LED", SoLit: duLieu.SoLit, DonGia: duLieu.DonGia,
                        ThanhTien: duLieu.ThanhTienDoc, MaLyDo: ketQua.MaLyDo),
                "DONG_HO_CO" when coGiaTri && duLieu.ChiSoCongDon is { Length: >= 5 and <= 9 } chiSo
                    && chiSo.All(char.IsAsciiDigit) =>
                    new(ketQua.TrangThai, LoaiDuLieu: "DONG_HO_CO", ChiSoCongDon: chiSo, MaLyDo: ketQua.MaLyDo),
                "MAN_LED" or "DONG_HO_CO" or "KHONG_RO" =>
                    new(ketQua.TrangThai, LoaiDuLieu: duLieu.LoaiAnh, MaLyDo: ketQua.MaLyDo),
                _ => new("SAI_HOP_DONG_JSON")
            };
        }

        return duLieu.LoaiAnh switch
        {
            "MAN_LED" when coGiaTri => new(ketQua.TrangThai, LoaiDuLieu: "MAN_LED",
                SoLit: duLieu.SoLit, DonGia: duLieu.DonGia,
                ThanhTien: duLieu.HeSoGiaDinh == 1 ? duLieu.ThanhTienDoc : null,
                TienQuyDoi: duLieu.HeSoGiaDinh > 1),
            "MAN_LED" or "DONG_HO_CO" or "KHONG_RO" => new(ketQua.TrangThai, LoaiDuLieu: duLieu.LoaiAnh),
            _ => new("SAI_HOP_DONG_JSON")
        };
    }

    private static KetQuaQuanSat PhanLoaiGemini(object? ketQua) => ketQua switch
    {
        GeminiOcrResult container => PhanLoaiGeminiContainer(container),
        DocOdoKetQuaAi { LaDongHoOdo: true, Odo: not null } odo =>
            new(odo.TruongNghiNgo.Count == 0 ? "DOC_DUOC" : "CAN_XAC_NHAN", Odo: odo.Odo, DonVi: odo.DonVi),
        DocHoaDonKetQuaAi { LaHoaDon: true } xang when xang.SoLit.HasValue || xang.DonGia.HasValue || xang.ThanhTien.HasValue =>
            new(xang.TruongNghiNgo.Count == 0 ? "DOC_DUOC" : "CAN_XAC_NHAN",
                SoLit: xang.SoLit, DonGia: xang.DonGia, ThanhTien: xang.ThanhTien),
        null => new("GEMINI_LOI"),
        _ => new("KHONG_DOC_DUOC")
    };

    private static KetQuaQuanSat PhanLoaiGeminiContainer(GeminiOcrResult ketQua)
    {
        if (!string.IsNullOrWhiteSpace(ketQua.GhiChu))
        {
            return new("GEMINI_LOI");
        }

        if (!ketQua.DocDuoc || string.IsNullOrWhiteSpace(ketQua.MaContainer))
        {
            return new("KHONG_DOC_DUOC");
        }

        var ma = ChuanHoaMaHopLe(ketQua.MaContainer);
        return ma is not null ? new("DOC_DUOC", ma) : new("CHECKSUM_SAI");
    }

    private static string? ChuanHoaMaHopLe(string? giaTri)
    {
        var ma = giaTri?.Trim().Replace(" ", "").ToUpperInvariant();
        return ma is not null && Regex.IsMatch(ma, @"\A[A-Z]{4}[0-9]{7}\z") &&
            Iso6346Validator.IsValid(ma, out _) ? ma : null;
    }

    private void GhiLog(Guid maDoiChieu, string fastApi, string gemini, bool? khop, TimeSpan doTre,
        int? httpStatus = null, TimeSpan? doTreFastApi = null)
    {
        try
        {
            _logger.LogInformation(
                "Shadow container {MaDoiChieu} FastApi={TrangThaiFastApi} Gemini={TrangThaiGemini} KhopMa={KhopMa} HTTP={HttpStatus} DoTreFastApiMs={DoTreFastApiMs} TongDoTreMs={TongDoTreMs}",
                maDoiChieu, fastApi, gemini, khop, httpStatus,
                doTreFastApi is TimeSpan tre ? (long?)tre.TotalMilliseconds : null, (long)doTre.TotalMilliseconds);
        }
        catch (Exception)
        {
        }
    }

    private void GhiBoQua(string loai, Guid ma, string trangThai, TimeSpan tre = default)
    {
        if (loai == "Container")
        {
            GhiLog(ma, trangThai, "KHONG_DOI_CHIEU", null, tre);
        }
        else
        {
            GhiLogPaddle(loai, ma, new(trangThai), new("KHONG_DOI_CHIEU"), tre, null, null);
        }
    }

    private void GhiLogPaddle(string loai, Guid ma, KetQuaQuanSat fastApi, KetQuaQuanSat gemini,
        TimeSpan tre, int? httpStatus, TimeSpan? treFastApi)
    {
        bool cungDonVi = fastApi.DonVi is "km" or "mi" &&
            string.Equals(fastApi.DonVi, gemini.DonVi?.Trim(), StringComparison.OrdinalIgnoreCase);
        try
        {
            _logger.LogInformation(
                "Shadow {LoaiOcr} {MaDoiChieu} FastApi={TrangThaiFastApi} Gemini={TrangThaiGemini} LoaiDuLieu={LoaiDuLieu} KhopOdo={KhopOdo} KhopSoLit={KhopSoLit} KhopDonGia={KhopDonGia} KhopThanhTien={KhopThanhTien} TienQuyDoi={TienQuyDoi} HTTP={HttpStatus} DoTreFastApiMs={DoTreFastApiMs} TongDoTreMs={TongDoTreMs}",
                loai, ma, fastApi.TrangThai, gemini.TrangThai, fastApi.LoaiDuLieu,
                cungDonVi ? Khop(fastApi.Odo, gemini.Odo) : null,
                Khop(fastApi.SoLit, gemini.SoLit), Khop(fastApi.DonGia, gemini.DonGia),
                Khop(fastApi.ThanhTien, gemini.ThanhTien), fastApi.TienQuyDoi, httpStatus,
                treFastApi is TimeSpan thoigian ? (long?)thoigian.TotalMilliseconds : null, (long)tre.TotalMilliseconds);
        }
        catch (Exception)
        {
        }
    }

    private static bool? Khop(decimal? a, decimal? b) => a.HasValue && b.HasValue ? a == b : null;

    internal sealed record DichVu(string Loai, Uri Url, TimeSpan Timeout);
    internal enum CheDoContainer { Gemini, Shadow, OcrFirst, OcrOnly }
    internal enum CheDoOdo { Gemini, Shadow, OcrFirst, OcrOnly }
    internal enum CheDoNhienLieu { Gemini, Shadow, OcrFirst, OcrOnly }
    internal sealed record KetQuaNhienLieuTrucTiep(string TrangThai, bool LoiKyThuat = false, int? SoLuot = null,
        string? LoaiAnh = null, string? MaLyDo = null, decimal? SoLit = null, decimal? DonGia = null,
        decimal? ThanhTien = null, string? ChiSoCongDon = null);
    internal sealed record KetQuaOdoTrucTiep(string TrangThai, string? LoaiChiSo = null, int? Odo = null,
        string? DonVi = null, string? MaLyDo = null, bool LoiKyThuat = false, int? SoLuot = null);
    internal sealed record KetQuaContainerTrucTiep(string TrangThai, string[] UngVien);

    private sealed class HangDoi
    {
        public object Khoa { get; } = new();
        public Channel<LuotDoiChieu> Kenh { get; } = Channel.CreateBounded<LuotDoiChieu>(
            new BoundedChannelOptions(GioiHanSoAnh) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        public int SoAnh { get; set; }
        public long SoByteAnh { get; set; }
    }

    public sealed class LuotDoiChieu
    {
        private readonly TaskCompletionSource<object?> _ketQua = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal LuotDoiChieu(DichVu dichVu, Guid maDoiChieu, byte[] anh, string kieuNoiDung)
        {
            DichVu = dichVu;
            MaDoiChieu = maDoiChieu;
            Anh = anh;
            KieuNoiDung = kieuNoiDung;
        }

        internal DichVu DichVu { get; }
        internal Guid MaDoiChieu { get; }
        internal byte[] Anh { get; }
        internal string KieuNoiDung { get; }
        internal long BatDau { get; } = Stopwatch.GetTimestamp();
        internal Task<object?> KetQuaGemini => _ketQua.Task;

        public void GhiKetQuaGemini(GeminiOcrResult? ketQua) => _ketQua.TrySetResult(ketQua);
        public void GhiKetQuaOdo(DocOdoKetQuaAi? ketQua) => _ketQua.TrySetResult(ketQua);
        public void GhiKetQuaNhienLieu(DocHoaDonKetQuaAi? ketQua) => _ketQua.TrySetResult(ketQua);
    }

    private sealed record KetQuaQuanSat(string TrangThai, string? MaContainer = null, string? LoaiDuLieu = null,
        int? Odo = null, string? DonVi = null, decimal? SoLit = null, decimal? DonGia = null,
        decimal? ThanhTien = null, bool TienQuyDoi = false, string[]? UngVien = null, string? MaLyDo = null,
        string? ChiSoCongDon = null);

    private sealed record PhanHoiFastApi(
        [property: JsonPropertyName("phien_ban")] string? PhienBan,
        [property: JsonPropertyName("mo_phong")] bool? MoPhong,
        [property: JsonPropertyName("trang_thai")] string? TrangThai,
        [property: JsonPropertyName("du_lieu")] DuLieuFastApi? DuLieu,
        [property: JsonPropertyName("ma_loi")] string? MaLoi,
        [property: JsonPropertyName("ma_ly_do")] string? MaLyDo,
        [property: JsonPropertyName("truong_nghi_ngo")] string[]? TruongNghiNgo);

    private sealed record DuLieuFastApi(
        [property: JsonPropertyName("ma_container")] string? MaContainer,
        [property: JsonPropertyName("checksum_hop_le")] bool? ChecksumHopLe,
        [property: JsonPropertyName("cach_doc")] string? CachDoc,
        [property: JsonPropertyName("ung_vien")] JsonElement UngVien,
        [property: JsonPropertyName("loai_chi_so")] string? LoaiChiSo,
        [property: JsonPropertyName("odo_tong")] int? OdoTong,
        [property: JsonPropertyName("don_vi")] string? DonVi,
        [property: JsonPropertyName("loai_anh")] string? LoaiAnh,
        [property: JsonPropertyName("so_lit"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? SoLit,
        [property: JsonPropertyName("don_gia")] decimal? DonGia,
        [property: JsonPropertyName("thanh_tien_doc")] decimal? ThanhTienDoc,
        [property: JsonPropertyName("he_so_gia_dinh")] int? HeSoGiaDinh,
        [property: JsonPropertyName("cach_doc_so_lit")] string? CachDocSoLit,
        [property: JsonPropertyName("khop_so_lieu")] bool? KhopSoLieu,
        [property: JsonPropertyName("chi_so_cong_don")] string? ChiSoCongDon);
}
