using System.Security.Claims;
using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DoAnOlympics.Api.Data;
using DoAnOlympics.Api.DTOs;
using DoAnOlympics.Api.Models;
using DoAnOlympics.Api.Services;

namespace DoAnOlympics.Api.Controllers;

[ApiController]
[Route("api/trangchu")]
[Authorize]
public class TrangChuController : ControllerBase
{
    private const long GioiHanAnhByte = AnhAnToan.GioiHanByte;
    private static readonly TimeSpan HanPhieuAnhOdo = TimeSpan.FromMinutes(30);
    private const string MocBatDau = "bat-dau";
    private const string MocKetThuc = "ket-thuc";
    private const int OdoToiDa = 9_999_999;
    private const string ThuMucAnhOdo = "odo";
    private static readonly TimeSpan NganSachOdo = TimeSpan.FromSeconds(38);
    private static readonly TimeSpan DuPhongLuuAnhOdo = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan NganSachGeminiOdoToiThieu = TimeSpan.FromSeconds(8);

    private readonly AppDbContext _db;
    private readonly IDataProtector _baoVeAnhOdo;
    private readonly IGeminiOdoClient _odoClient;
    private readonly OcrShadowService _ocrShadow;
    private readonly IAnhLuuTruService _anhLuuTru;
    private readonly ILogger<TrangChuController> _logger;
    private readonly IConfiguration _config;

    public TrangChuController(AppDbContext db, IGeminiOdoClient odoClient, IAnhLuuTruService anhLuuTru, ILogger<TrangChuController> logger, IConfiguration config, OcrShadowService ocrShadow, IDataProtectionProvider baoVeDuLieu)
    {
        _db = db;
        _baoVeAnhOdo = baoVeDuLieu.CreateProtector("AoDA.ODO.AnhBangChungChuyen.v2");
        _odoClient = odoClient;
        _ocrShadow = ocrShadow;
        _anhLuuTru = anhLuuTru;
        _logger = logger;
        _config = config;
    }

    [HttpGet]
    public async Task<IActionResult> LayTrangChu()
    {
        int driverId = LayDriverId();

        var driver = await _db.Drivers.AsNoTracking().FirstOrDefaultAsync(d => d.Id == driverId);
        if (driver is null) return Unauthorized();

        var homNay = GioVietNam.HomNay();
        var (batDauUtc, ketThucUtc) = GioVietNam.KhoangNgayUtc(homNay);

        var chuyenTho = await _db.PhanCongChuyens
            .AsNoTracking()
            .Where(p => p.DriverId == driverId && p.DonHang!.NgayChay == homNay)
            .OrderBy(p => p.Id)
            .Select(p => new
            {
                p.Id,
                p.TrangThai,
                p.ThoiGianBatDau,
                p.ThoiGianKetThuc,
                MaDon = p.DonHang!.MaDon,
                KhachHang = p.DonHang!.TenKhachHang,
                LoaiHang = p.DonHang!.LoaiHang,
                GhiChu = p.DonHang!.GhiChu,
                TenTuyen = p.DonHang!.TuyenDuong!.TenTuyen,
                DiemDi = p.DonHang!.TuyenDuong!.DiemDi,
                DiemDen = p.DonHang!.TuyenDuong!.DiemDen,
                KhoangCachKm = p.DonHang!.TuyenDuong!.KhoangCachKm
            })
            .ToListAsync();

        var chuyenHomNay = chuyenTho
            .Select(c => new
            {
                phanCongId = c.Id,
                maDon = c.MaDon,
                khachHang = c.KhachHang,
                loaiHang = c.LoaiHang,
                ghiChu = c.GhiChu,
                tenTuyen = c.TenTuyen,
                diemDi = c.DiemDi,
                diemDen = c.DiemDen,
                khoangCachKm = c.KhoangCachKm,
                trangThai = c.TrangThai.ToString(),
                thoiGianBatDau = DaDatUtc(c.ThoiGianBatDau),
                thoiGianKetThuc = DaDatUtc(c.ThoiGianKetThuc)
            })
            .ToList();

        int soQuetHomNay = await _db.ContainerRecords.CountAsync(c =>
            c.DriverId == driverId && c.ThoiGianQuet >= batDauUtc && c.ThoiGianQuet < ketThucUtc);

        int soTinChuaDoc = await _db.TinNhans.CountAsync(t =>
            t.DriverId == driverId && t.NguoiGui == NguoiGuiTin.QuanLy && !t.DaDoc);

        return Ok(new
        {
            maTaiXe = driver.MaTaiXe,
            hoTen = driver.HoTen,
            ngay = homNay.ToString("yyyy-MM-dd"),
            soQuetHomNay,
            soTinChuaDoc,
            chuyenHomNay
        });
    }

    [HttpPost("doc-odo")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> DocOdo(IFormFile anh, [FromForm] int phanCongId, [FromForm] string? moc)
    {
        var dongHo = Stopwatch.StartNew();
        if (phanCongId <= 0 || moc is not (MocBatDau or MocKetThuc))
            return LoiOdoTrucTiep("THIEU_NGU_CANH_ODO", "Thiếu mã chuyến hoặc mốc ghi nhận ODO", 400);

        var nguCanh = new NguCanhOdo(LayDriverId(), phanCongId, moc);
        var trangThai = await ChuyenCuaTaiXe(nguCanh)
            .Select(chuyen => (TrangThaiChuyen?)chuyen.TrangThai)
            .SingleOrDefaultAsync(HttpContext.RequestAborted);
        if (trangThai is null)
            return LoiOdoTrucTiep("KHONG_TIM_THAY_CHUYEN", "Không tìm thấy chuyến này", 404);
        if (trangThai != (moc == MocBatDau ? TrangThaiChuyen.ChuaNhan : TrangThaiChuyen.DangChay))
            return LoiOdoTrucTiep("SAI_TRANG_THAI", "Chuyến không ở trạng thái cho phép ghi mốc ODO này", 409);

        if (anh is null || anh.Length == 0)
        {
            return BadRequest(new DocOdoResponseDto
            {
                ThanhCong = false,
                Loi = "Chưa có ảnh đồng hồ được gửi lên",
                HuongGiaiQuyet = "Vui lòng chụp ảnh đồng hồ công-tơ-mét",
                MaLoi = "CHUA_CO_ANH"
            });
        }

        if (anh.Length > GioiHanAnhByte)
        {
            return BadRequest(new DocOdoResponseDto
            {
                ThanhCong = false,
                Loi = "Ảnh quá lớn",
                HuongGiaiQuyet = "Vui lòng chụp lại với độ phân giải thấp hơn",
                MaLoi = "ANH_QUA_LON"
            });
        }

        using var ms = new MemoryStream();
        await anh.CopyToAsync(ms, HttpContext.RequestAborted);
        var anhBytes = ms.ToArray();
        var kieuAnh = AnhAnToan.XacDinhKieu(anhBytes);
        if (kieuAnh is null)
            return LoiOdoTrucTiep("ANH_KHONG_HOP_LE", "Ảnh đồng hồ phải là JPEG hoặc PNG hợp lệ", 400);
        var cheDo = _ocrShadow.LayCheDoOdo();
        if (cheDo is OcrShadowService.CheDoOdo.OcrFirst or OcrShadowService.CheDoOdo.OcrOnly)
        {
            return await DocOdoTruocAsync(anhBytes, kieuAnh, dongHo, nguCanh, cheDo == OcrShadowService.CheDoOdo.OcrOnly);
        }

        var nganSachGemini = NganSachOdo - dongHo.Elapsed - DuPhongLuuAnhOdo;
        if (nganSachGemini <= TimeSpan.Zero)
            return LoiOdoTrucTiep("QUA_HAN_OCR", "Máy chủ đã hết thời gian xử lý ảnh đồng hồ", 503);
        using var huyGemini = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        huyGemini.CancelAfter(nganSachGemini);
        var luotShadow = _ocrShadow.ThuXepHangOdo(anhBytes, kieuAnh);

        DocOdoKetQuaAi ketQuaAi;
        try
        {
            ketQuaAi = await _odoClient.DocOdoAsync(anhBytes, kieuAnh, huyGemini.Token);
            huyGemini.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            luotShadow?.GhiKetQuaOdo(null);
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            luotShadow?.GhiKetQuaOdo(null);
            GhiLoiGeminiOdo(ex, dongHo);
            var phieu = await TaoPhieuAnhOdoAsync(anhBytes, nguCanh, HttpContext.RequestAborted);
            if (phieu is null) return LoiLuuAnhOdo();
            return StatusCode(503, new DocOdoResponseDto
            {
                ThanhCong = false,
                AnhPublicId = phieu,
                Loi = "Hệ thống đọc đồng hồ đang tạm gián đoạn",
                HuongGiaiQuyet = "Bạn có thể nhập tay số ODO đang hiển thị trên đồng hồ",
                MaLoi = "LOI_DICH_VU_AI"
            });
        }

        luotShadow?.GhiKetQuaOdo(ketQuaAi);
        if (ketQuaAi.TruongNghiNgo.Contains("CHI_CO_TRIP"))
        {
            return LoiOdoTrucTiep("CHI_CO_TRIP", "Ảnh chỉ hiển thị quãng đường chuyến TRIP", 200);
        }
        if (!ketQuaAi.LaDongHoOdo)
        {
            return Ok(new DocOdoResponseDto
            {
                ThanhCong = false,
                LaDongHoOdo = false,
                Loi = "Ảnh gửi lên không phải đồng hồ công-tơ-mét",
                HuongGiaiQuyet = "Hãy chụp rõ mặt đồng hồ, thấy đủ dãy số ODO",
                MaLoi = "KHONG_PHAI_DONG_HO"
            });
        }

        var phieuAnh = await TaoPhieuAnhOdoAsync(anhBytes, nguCanh, HttpContext.RequestAborted);
        if (phieuAnh is null) return LoiLuuAnhOdo();

        var canhBao = new List<string>();
        if (!ketQuaAi.Odo.HasValue)
        {
            canhBao.Add("Không đọc rõ số ODO, vui lòng nhập tay");
        }
        else if (ketQuaAi.TruongNghiNgo.Count > 0)
        {
            canhBao.Add("Số ODO có thể chưa chính xác, vui lòng kiểm tra lại");
        }

        if (string.Equals(ketQuaAi.DonVi, "mi", StringComparison.OrdinalIgnoreCase))
        {
            canhBao.Add("Đồng hồ đang hiển thị dặm, vui lòng đối chiếu lại đơn vị km");
        }

        return Ok(new DocOdoResponseDto
        {
            ThanhCong = true,
            LaDongHoOdo = true,
            Odo = ketQuaAi.Odo,
            DonVi = ketQuaAi.DonVi,
            AnhPublicId = phieuAnh,
            CanhBao = canhBao.Count == 0 ? null : string.Join(". ", canhBao),
            TruongNghiNgo = ketQuaAi.TruongNghiNgo
        });
    }

    private async Task<IActionResult> DocOdoTruocAsync(byte[] anh, string kieuNoiDung, Stopwatch dongHo, NguCanhOdo nguCanh, bool chiOcr)
    {
        using var huy = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        var conLai = NganSachOdo - dongHo.Elapsed;
        if (conLai <= TimeSpan.Zero)
        {
            return LoiOdoTrucTiep("QUA_HAN_OCR", "Máy chủ đã hết thời gian xử lý ảnh đồng hồ", 503);
        }
        huy.CancelAfter(conLai);

        var nganSachPaddle = conLai - DuPhongLuuAnhOdo;
        var timeoutPaddle = _ocrShadow.LayTimeoutOdoTrucTiep();
        if (nganSachPaddle > timeoutPaddle)
        {
            nganSachPaddle = timeoutPaddle;
        }

        OcrShadowService.KetQuaOdoTrucTiep ketQua = new("QUA_HAN_OCR", LoiKyThuat: true);
        if (nganSachPaddle > TimeSpan.Zero)
        {
            using var huyPaddle = CancellationTokenSource.CreateLinkedTokenSource(huy.Token);
            long batDauPaddle = Stopwatch.GetTimestamp();
            huyPaddle.CancelAfter(nganSachPaddle);
            try
            {
                ketQua = await _ocrShadow.DocOdoTruocAsync(anh, kieuNoiDung, nganSachPaddle, batDauPaddle, huyPaddle.Token);
                huyPaddle.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (huyPaddle.IsCancellationRequested || (chiOcr && !HttpContext.RequestAborted.IsCancellationRequested))
            {
                ketQua = new("TIMEOUT", LoiKyThuat: true);
            }
        }

        _logger.LogInformation("{CheDo} ODO Paddle={TrangThai} LyDo={MaLyDo} LoaiChiSo={LoaiChiSo} SoLuot={SoLuot} DoTreMs={DoTreMs}",
            chiOcr ? "OcrOnly" : "OcrFirst", ketQua.TrangThai, ketQua.MaLyDo, ketQua.LoaiChiSo, ketQua.SoLuot, dongHo.ElapsedMilliseconds);

        if (ketQua.LoiKyThuat)
        {
            if (chiOcr)
                return LoiOdoTrucTiep("LOI_DICH_VU_AI", "Chưa đọc được ODO. Giữ ảnh để thử lại hoặc chụp lại.", 503);

            return await DocOdoDuPhongAsync(anh, kieuNoiDung, dongHo, nguCanh, huy.Token);
        }
        if (ketQua.TrangThai == "ANH_BI_TU_CHOI")
        {
            return LoiOdoTrucTiep("ANH_KHONG_HOP_LE", "Ảnh đồng hồ phải là JPEG hoặc PNG hợp lệ", 400);
        }
        if (ketQua.LoaiChiSo == "TRIP" || ketQua.MaLyDo == "CHI_CO_TRIP")
        {
            return LoiOdoTrucTiep("CHI_CO_TRIP", "Ảnh chỉ hiển thị quãng đường chuyến TRIP", 200);
        }
        if (ketQua.TrangThai == "KHONG_DOC_DUOC")
        {
            return LoiOdoTrucTiep("KHONG_DOC_DUOC", "Không tìm thấy chỉ số ODO tổng trong ảnh", 200);
        }

        int? odo = ketQua.TrangThai != "MAU_THUAN" && ketQua.LoaiChiSo == "ODO_TONG"
            && ketQua.DonVi == "km" && ketQua.Odo is int chiSo && OdoHopLe(chiSo) ? chiSo : null;
        var canhBao = ketQua.TrangThai == "MAU_THUAN"
            ? "Ảnh có nhiều chỉ số mâu thuẫn. Hãy đối chiếu và nhập ODO tổng theo km, không nhập TRIP."
            : odo.HasValue ? "Hãy đối chiếu ODO tổng trên đồng hồ trước khi xác nhận."
            : "Chưa xác định rõ ODO tổng theo km. Chỉ nhập số ODO tổng nếu thấy rõ trên đồng hồ, không nhập TRIP.";

        return await TraOdoCanXacNhanAsync(anh, odo, canhBao, nguCanh, huy.Token);
    }

    private async Task<IActionResult> DocOdoDuPhongAsync(byte[] anh, string kieuNoiDung,
        Stopwatch dongHo, NguCanhOdo nguCanh, CancellationToken huy)
    {
        var nganSach = NganSachOdo - dongHo.Elapsed - DuPhongLuuAnhOdo;
        int? odo = null;
        var canhBao = "Chưa đọc được ODO tổng. Chỉ nhập số ODO tổng theo km nếu thấy rõ trên đồng hồ, không nhập TRIP.";
        if (!huy.IsCancellationRequested && nganSach >= NganSachGeminiOdoToiThieu)
        {
            using var huyGemini = CancellationTokenSource.CreateLinkedTokenSource(huy);
            huyGemini.CancelAfter(nganSach);
            _logger.LogInformation("OCR First ODO gọi Gemini dự phòng với ngân sách {NganSachMs} ms",
                (long)nganSach.TotalMilliseconds);
            try
            {
                var ketQua = await _odoClient.DocOdoAsync(anh, kieuNoiDung, huyGemini.Token, chiNhanOdoTong: true);
                huyGemini.Token.ThrowIfCancellationRequested();
                if (ketQua.TruongNghiNgo.Contains("CHI_CO_TRIP"))
                {
                    return LoiOdoTrucTiep("CHI_CO_TRIP", "Ảnh chỉ hiển thị quãng đường chuyến TRIP", 200);
                }
                if (ketQua.LaDongHoOdo && ketQua.DonVi == "km" && ketQua.Odo is int chiSo && OdoHopLe(chiSo))
                {
                    odo = chiSo;
                    canhBao = "Đối chiếu ODO tổng trên đồng hồ trước khi xác nhận.";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || huyGemini.IsCancellationRequested)
            {
                GhiLoiGeminiOdo(ex, dongHo);
            }
        }

        return await TraOdoCanXacNhanAsync(anh, odo, canhBao, nguCanh, huy);
    }

    private async Task<IActionResult> TraOdoCanXacNhanAsync(byte[] anh, int? odo, string canhBao,
        NguCanhOdo nguCanh, CancellationToken huy)
    {
        try
        {
            huy.ThrowIfCancellationRequested();
            var phieu = await TaoPhieuAnhOdoAsync(anh, nguCanh, huy);
            if (phieu is null) return LoiLuuAnhOdo();
            return Ok(new DocOdoResponseDto
            {
                ThanhCong = true,
                LaDongHoOdo = true,
                Odo = odo,
                DonVi = odo.HasValue ? "km" : null,
                AnhPublicId = phieu,
                CanhBao = canhBao,
                TruongNghiNgo = ["odo_tong"]
            });
        }
        catch (OperationCanceledException) when (huy.IsCancellationRequested)
        {
            return LoiOdoTrucTiep("QUA_HAN_OCR", "Máy chủ đã hết thời gian xử lý ảnh đồng hồ", 503);
        }
    }

    private ObjectResult LoiOdoTrucTiep(string maLoi, string loi, int maHttp) =>
        StatusCode(maHttp, new DocOdoResponseDto
        {
            Loi = loi,
            HuongGiaiQuyet = "Hãy chụp lại mặt đồng hồ hiển thị ODO tổng theo km.",
            MaLoi = maLoi
        });

    [HttpPost("chuyen/{id:int}/bat-dau")]
    public async Task<IActionResult> BatDau(int id, [FromBody] BatDauChuyenDto? dto)
    {
        int driverId = LayDriverId();
        var nguCanh = new NguCanhOdo(driverId, id, MocBatDau);

        var chuyen = await ChuyenCuaTaiXe(nguCanh).SingleOrDefaultAsync();
        if (chuyen is null)
        {
            return NotFound(Loi(
                "Không tìm thấy chuyến này",
                "Kéo để làm mới danh sách chuyến rồi thử lại",
                "KHONG_TIM_THAY_CHUYEN"));
        }

        if (dto?.OdoBatDau is not int odoBatDau || !OdoHopLe(odoBatDau))
        {
            return BadRequest(Loi(
                "Vui lòng chụp và xác nhận số ODO lúc bắt đầu chuyến",
                "Chụp ảnh đồng hồ công-tơ-mét rồi thử lại",
                "THIEU_ODO_BAT_DAU"));
        }

        var phieu = DocPhieuAnhOdo(dto.AnhOdoPublicId, nguCanh);
        if (phieu is null) return LoiPhieuAnhOdo();

        bool CungXacNhan(PhanCongChuyen p) =>
            p.OdoBatDau == odoBatDau && p.AnhOdoBatDauPublicId == phieu.MaAnh;
        if (chuyen.TrangThai != TrangThaiChuyen.ChuaNhan || chuyen.OdoBatDau.HasValue
            || phieu.HetHanUtc <= DateTime.UtcNow)
            return await DoiChieuOdoAsync(chuyen, nguCanh, phieu, CungXacNhan);

        int? odoCuoiChuyenTruoc = await _db.PhanCongChuyens
            .Where(p => p.DriverId == driverId
                && p.Id != chuyen.Id
                && p.TrangThai == TrangThaiChuyen.HoanThanh
                && p.OdoKetThuc != null)
            .OrderByDescending(p => p.ThoiGianKetThuc)
            .Select(p => p.OdoKetThuc)
            .FirstOrDefaultAsync();

        double dungSaiKm = _config.GetValue("KiemSoat:DungSaiOdoDauKm", KiemSoatChuyen.DungSaiOdoDauMacDinh);
        var canhBao = KiemSoatChuyen.KiemTraOdoDau(chuyen.Id, driverId, odoBatDau, odoCuoiChuyenTruoc, dungSaiKm);

        var ghiDuoc = await LuuOdoAsync(() => ChuyenCuaTaiXe(nguCanh)
            .Where(p => p.TrangThai == TrangThaiChuyen.ChuaNhan && p.OdoBatDau == null
                && DateTime.UtcNow < phieu.HetHanUtc)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.TrangThai, TrangThaiChuyen.DangChay)
                .SetProperty(p => p.ThoiGianBatDau, p => DateTime.UtcNow)
                .SetProperty(p => p.OdoBatDau, odoBatDau)
                .SetProperty(p => p.AnhOdoBatDauPublicId, phieu.MaAnh)), canhBao, phieu.HetHanUtc);
        if (ghiDuoc) return TraXacNhanOdo(nguCanh, canhBao?.MoTa);
        return await DoiChieuOdoAsync(await ChuyenCuaTaiXe(nguCanh).SingleOrDefaultAsync(),
            nguCanh, phieu, CungXacNhan);
    }

    [HttpPost("chuyen/{id:int}/hoan-thanh")]
    public async Task<IActionResult> HoanThanh(int id, [FromBody] HoanThanhChuyenDto? dto)
    {
        int driverId = LayDriverId();
        var nguCanh = new NguCanhOdo(driverId, id, MocKetThuc);

        var chuyen = await ChuyenCuaTaiXe(nguCanh).SingleOrDefaultAsync();
        if (chuyen is null)
        {
            return NotFound(Loi(
                "Không tìm thấy chuyến này",
                "Kéo để làm mới danh sách chuyến rồi thử lại",
                "KHONG_TIM_THAY_CHUYEN"));
        }

        if (dto?.OdoKetThuc is not int odoKetThuc || !OdoHopLe(odoKetThuc))
        {
            return BadRequest(Loi(
                "Vui lòng chụp và xác nhận số ODO lúc kết thúc chuyến",
                "Chụp ảnh đồng hồ công-tơ-mét rồi thử lại",
                "THIEU_ODO_KET_THUC"));
        }

        if (chuyen.OdoBatDau.HasValue && odoKetThuc < chuyen.OdoBatDau.Value)
        {
            return BadRequest(Loi(
                $"ODO kết thúc ({odoKetThuc}) nhỏ hơn ODO lúc bắt đầu ({chuyen.OdoBatDau.Value})",
                "Kiểm tra lại số ODO vừa nhập",
                "ODO_KET_THUC_NHO_HON_BAT_DAU"));
        }

        var phieu = DocPhieuAnhOdo(dto.AnhOdoPublicId, nguCanh);
        if (phieu is null) return LoiPhieuAnhOdo();

        byte[]? anhChuKy = null;
        byte[]? anhGiaoHang = null;

        if (!string.IsNullOrWhiteSpace(dto.AnhChuKyBase64)
            && !TryGiaiMaBase64(dto.AnhChuKyBase64, out anhChuKy, out _))
        {
            return BadRequest(Loi(
                "Ảnh chữ ký gửi lên không hợp lệ",
                "Vui lòng ký lại và xác nhận lần nữa",
                "ANH_CHU_KY_KHONG_HOP_LE"));
        }

        string? kieuAnhGiaoHang = null;
        if (!string.IsNullOrWhiteSpace(dto.AnhGiaoHangBase64)
            && !TryGiaiMaBase64(dto.AnhGiaoHangBase64, out anhGiaoHang, out kieuAnhGiaoHang))
        {
            return BadRequest(Loi(
                "Ảnh biên bản giao hàng gửi lên không hợp lệ",
                "Vui lòng chụp lại biên bản và xác nhận lần nữa",
                "ANH_GIAO_HANG_KHONG_HOP_LE"));
        }

        var nguoiKy = string.IsNullOrWhiteSpace(dto.NguoiKyTen) ? null : dto.NguoiKyTen.Trim();
        bool CungXacNhan(PhanCongChuyen p) =>
            p.OdoKetThuc == odoKetThuc && p.AnhOdoKetThucPublicId == phieu.MaAnh
            && (nguoiKy is null || p.NguoiKyTen == nguoiKy)
            && (anhChuKy is null || (p.AnhChuKy is not null && p.AnhChuKy.AsSpan().SequenceEqual(anhChuKy)))
            && (anhGiaoHang is null || (p.AnhGiaoHang is not null && p.AnhGiaoHang.AsSpan().SequenceEqual(anhGiaoHang)));
        if (chuyen.TrangThai != TrangThaiChuyen.DangChay || chuyen.OdoKetThuc.HasValue
            || phieu.HetHanUtc <= DateTime.UtcNow)
            return await DoiChieuOdoAsync(chuyen, nguCanh, phieu, CungXacNhan);

        double kmMotChieu = await _db.DonHangs
            .Where(d => d.Id == chuyen.DonHangId)
            .Select(d => d.TuyenDuong!.KhoangCachKm)
            .FirstOrDefaultAsync();

        CanhBaoChuyen? canhBao = null;
        if (chuyen.OdoBatDau.HasValue)
        {
            double nguongPhanTram = _config.GetValue("KiemSoat:NguongLechQuangDuongPhanTram", KiemSoatChuyen.NguongLechQuangDuongMacDinh);
            canhBao = KiemSoatChuyen.KiemTraQuangDuong(chuyen.Id, driverId, chuyen.OdoBatDau.Value, odoKetThuc, kmMotChieu, nguongPhanTram);
        }

        var ghiDuoc = await LuuOdoAsync(() => ChuyenCuaTaiXe(nguCanh)
            .Where(p => p.TrangThai == TrangThaiChuyen.DangChay && p.OdoKetThuc == null
                && (p.OdoBatDau == null || p.OdoBatDau <= odoKetThuc) && DateTime.UtcNow < phieu.HetHanUtc)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.TrangThai, TrangThaiChuyen.HoanThanh)
                .SetProperty(p => p.ThoiGianKetThuc, p => DateTime.UtcNow)
                .SetProperty(p => p.OdoKetThuc, odoKetThuc)
                .SetProperty(p => p.AnhOdoKetThucPublicId, phieu.MaAnh)
                .SetProperty(p => p.NguoiKyTen, p => nguoiKy ?? p.NguoiKyTen)
                .SetProperty(p => p.AnhChuKy, p => anhChuKy ?? p.AnhChuKy)
                .SetProperty(p => p.AnhGiaoHang, p => anhGiaoHang ?? p.AnhGiaoHang)
                .SetProperty(p => p.AnhGiaoHangLoaiNoiDung, p => kieuAnhGiaoHang ?? p.AnhGiaoHangLoaiNoiDung)),
            canhBao, phieu.HetHanUtc);
        if (ghiDuoc) return TraXacNhanOdo(nguCanh, canhBao?.MoTa);
        return await DoiChieuOdoAsync(await ChuyenCuaTaiXe(nguCanh).SingleOrDefaultAsync(),
            nguCanh, phieu, CungXacNhan);
    }

    private static bool OdoHopLe(int odo) => odo is >= 0 and <= OdoToiDa;

    private IQueryable<PhanCongChuyen> ChuyenCuaTaiXe(NguCanhOdo nguCanh) =>
        _db.PhanCongChuyens.AsNoTracking().Where(p => p.Id == nguCanh.PhanCongId && p.DriverId == nguCanh.DriverId);

    private async Task<bool> LuuOdoAsync(Func<Task<int>> capNhat, CanhBaoChuyen? canhBao, DateTime hetHanUtc)
    {
        await using var giaoDich = await _db.Database.BeginTransactionAsync();
        if (await capNhat() == 0 || hetHanUtc <= DateTime.UtcNow) return false;
        if (canhBao is not null)
        {
            _db.CanhBaoChuyens.Add(canhBao);
            await _db.SaveChangesAsync();
        }
        await giaoDich.CommitAsync();
        return true;
    }

    private async Task<IActionResult> DoiChieuOdoAsync(PhanCongChuyen? chuyen, NguCanhOdo nguCanh,
        PhieuAnhOdo phieu, Func<PhanCongChuyen, bool> cungXacNhan)
    {
        if (chuyen is null)
            return NotFound(Loi("Không tìm thấy chuyến này", "Kéo để làm mới danh sách chuyến", "KHONG_TIM_THAY_CHUYEN"));

        bool batDau = nguCanh.Moc == MocBatDau;
        var trangThaiCanCo = batDau ? TrangThaiChuyen.ChuaNhan : TrangThaiChuyen.DangChay;
        if (chuyen.TrangThai != trangThaiCanCo && cungXacNhan(chuyen))
        {
            var loai = batDau ? LoaiCanhBao.OdoDauLech : LoaiCanhBao.QuangDuongLech;
            var canhBao = await _db.CanhBaoChuyens.AsNoTracking()
                .Where(c => c.PhanCongChuyenId == nguCanh.PhanCongId && c.DriverId == nguCanh.DriverId && c.Loai == loai)
                .OrderByDescending(c => c.Id).Select(c => c.MoTa).FirstOrDefaultAsync();
            return TraXacNhanOdo(nguCanh, canhBao);
        }

        if (chuyen.TrangThai != trangThaiCanCo || (batDau ? chuyen.OdoBatDau : chuyen.OdoKetThuc).HasValue)
            return Conflict(Loi("Trạng thái chuyến hoặc dữ liệu ODO đã thay đổi",
                "Làm mới chuyến để đối chiếu kết quả đã lưu", "SAI_TRANG_THAI"));

        if (phieu.HetHanUtc <= DateTime.UtcNow)
            return Conflict(Loi("Phiếu ảnh ODO đã hết hạn", "Gửi lại ảnh ODO gốc để xin phiếu mới", "PHIEU_ODO_HET_HAN"));

        return Conflict(Loi("Không thể cập nhật mốc ODO", "Làm mới chuyến rồi thử lại", "SAI_TRANG_THAI"));
    }

    private IActionResult TraXacNhanOdo(NguCanhOdo nguCanh, string? canhBao) =>
        Ok(new { thanhCong = true, trangThai = nguCanh.Moc == MocBatDau ? nameof(TrangThaiChuyen.DangChay)
            : nameof(TrangThaiChuyen.HoanThanh), canhBao });

    private IActionResult LoiPhieuAnhOdo() =>
        BadRequest(Loi("Phiếu ảnh ODO không hợp lệ", "Gửi lại ảnh ODO đúng chuyến và mốc", "ANH_ODO_KHONG_HOP_LE"));

    private IActionResult LoiLuuAnhOdo() =>
        StatusCode(503, Loi("Chưa lưu được ảnh ODO", "Vui lòng giữ ảnh và gửi lại sau", "LOI_LUU_ANH_ODO"));

    private async Task<string?> TaoPhieuAnhOdoAsync(byte[] anh, NguCanhOdo nguCanh, CancellationToken huy)
    {
        var maAnh = await _anhLuuTru.TaiLenAsync(anh, ThuMucAnhOdo).WaitAsync(huy);
        return CloudinaryAnhService.MaAnhHopLe(maAnh, ThuMucAnhOdo)
            ? _baoVeAnhOdo.Protect(JsonSerializer.Serialize(new PhieuAnhOdo(nguCanh, maAnh!,
                DateTime.UtcNow.Add(HanPhieuAnhOdo))))
            : null;
    }

    private PhieuAnhOdo? DocPhieuAnhOdo(string? giaTri, NguCanhOdo nguCanh)
    {
        if (string.IsNullOrWhiteSpace(giaTri) || giaTri.Length > 2048) return null;

        try
        {
            var phieu = JsonSerializer.Deserialize<PhieuAnhOdo>(_baoVeAnhOdo.Unprotect(giaTri));
            if (phieu is null || phieu.NguCanh != nguCanh || phieu.HetHanUtc.Kind != DateTimeKind.Utc
                || !CloudinaryAnhService.MaAnhHopLe(phieu.MaAnh, ThuMucAnhOdo))
                return null;

            return phieu;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private void GhiLoiGeminiOdo(Exception loi, Stopwatch dongHo) =>
        _logger.LogWarning("Gemini ODO thất bại. MaHttp={MaHttp} LoaiLoi={LoaiLoi} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
            (int?)(loi as HttpRequestException)?.StatusCode, loi.GetType().Name, HttpContext.TraceIdentifier,
            dongHo.ElapsedMilliseconds);

    private sealed record NguCanhOdo(int DriverId, int PhanCongId, string Moc);
    private sealed record PhieuAnhOdo(NguCanhOdo NguCanh, string MaAnh, DateTime HetHanUtc);

    private static bool TryGiaiMaBase64(string chuoi, out byte[]? duLieu, out string? kieuAnh)
    {
        duLieu = null;
        kieuAnh = null;
        if (chuoi.Length > ((AnhAnToan.GioiHanByte + 2) / 3) * 4) return false;

        try
        {
            duLieu = Convert.FromBase64String(chuoi);
            kieuAnh = AnhAnToan.XacDinhKieu(duLieu);
            return kieuAnh is not null;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    [HttpGet("anh-container/{id:int}")]
    public async Task<IActionResult> XemAnhContainer(int id, CancellationToken huy)
    {
        var driverId = LayDriverId();
        var maAnh = await _db.ContainerRecords.AsNoTracking()
            .Where(c => c.Id == id && c.DriverId == driverId).Select(c => c.AnhPublicId).FirstOrDefaultAsync(huy);
        return await TraAnhLuuTru(maAnh, "container", huy);
    }

    [HttpGet("anh-odo/{id:int}/{moc}")]
    public async Task<IActionResult> XemAnhOdo(int id, string moc, CancellationToken huy)
    {
        if (moc is not ("bat-dau" or "ket-thuc")) return NotFound();
        var driverId = LayDriverId();
        var maAnh = await _db.PhanCongChuyens.AsNoTracking()
            .Where(c => c.Id == id && c.DriverId == driverId)
            .Select(c => moc == "bat-dau" ? c.AnhOdoBatDauPublicId : c.AnhOdoKetThucPublicId)
            .FirstOrDefaultAsync(huy);
        return await TraAnhLuuTru(maAnh, "odo", huy);
    }

    private async Task<IActionResult> TraAnhLuuTru(string? maAnh, string thuMuc, CancellationToken huy) =>
        TraAnhHopLe(maAnh is null ? null : await _anhLuuTru.DocAnhAsync(maAnh, thuMuc, huy));

    private IActionResult TraAnhHopLe(byte[]? anh)
    {
        var kieu = AnhAnToan.XacDinhKieu(anh);
        if (anh is null || kieu is null) return NotFound();

        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(anh, kieu);
    }


    private int LayDriverId() => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static DateTime? DaDatUtc(DateTime? giaTri) =>
        giaTri.HasValue ? DateTime.SpecifyKind(giaTri.Value, DateTimeKind.Utc) : null;

    private static object Loi(string loi, string huongGiaiQuyet, string maLoi) => new
    {
        thanhCong = false,
        loi,
        huongGiaiQuyet,
        maLoi
    };
}
