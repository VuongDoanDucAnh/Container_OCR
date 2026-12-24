using System.Security.Claims;
using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using DoAnOlympics.Api.Data;
using DoAnOlympics.Api.DTOs;
using DoAnOlympics.Api.Models;
using DoAnOlympics.Api.Services;

namespace DoAnOlympics.Api.Controllers;

[ApiController]
[Route("api/chiphi")]
[Authorize]
public class ChiPhiController : ControllerBase
{
    private const long GioiHanAnhByte = AnhAnToan.GioiHanByte;
    private const long GioiHanYeuCauByte = 11 * 1024 * 1024;
    private static readonly TimeSpan NganSachNhanDien = TimeSpan.FromSeconds(38);
    private static readonly TimeSpan NganSachGeminiToiThieu = TimeSpan.FromSeconds(8);
    private static readonly SemaphoreSlim KhoaGeminiDuPhong = new(1, 1);
    private const string HuongDanNhapTay =
        "Xóa số liệu còn lại từ ảnh trước và nhập số lít giao dịch, đơn giá, thành tiền theo chứng từ.";

    private readonly AppDbContext _db;
    private readonly IGeminiHoaDonClient _hoaDonClient;
    private readonly OcrShadowService _ocrShadow;
    private readonly ILogger<ChiPhiController> _logger;

    public ChiPhiController(AppDbContext db, IGeminiHoaDonClient hoaDonClient, ILogger<ChiPhiController> logger, OcrShadowService ocrShadow)
    {
        _db = db;
        _hoaDonClient = hoaDonClient;
        _ocrShadow = ocrShadow;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> DanhSach()
    {
        int driverId = LayDriverId();
        var ds = await _db.ChiPhiPhatSinhs
            .Where(c => c.DriverId == driverId)
            .OrderByDescending(c => c.ThoiGianGui).Take(50)
            .Select(c => new
            {
                id = c.Id,
                soTien = c.SoTien,
                giaDau = c.GiaDau,
                soLit = c.SoLit,
                ghiChu = c.GhiChu,
                thoiGianGui = DateTime.SpecifyKind(c.ThoiGianGui, DateTimeKind.Utc),
                daGiaiChi = c.TrangThai == TrangThaiChiPhi.DaGiaiChi
            }).ToListAsync();
        return Ok(ds);
    }

    [HttpPost]
    public async Task<IActionResult> Gui(GuiChiPhiDto dto)
    {
        int driverId = LayDriverId();
        if (!await _db.Drivers.AnyAsync(d => d.Id == driverId)) return Unauthorized();

        if (dto.SoTien <= 0 || dto.GiaDau <= 0 || dto.SoLit <= 0)
        {
            return BadRequest(new
            {
                thanhCong = false,
                loi = "Vui lòng nhập đầy đủ số tiền, giá dầu và số lít lớn hơn 0",
                huongGiaiQuyet = "Kiểm tra lại các ô nhập",
                maLoi = "DU_LIEU_KHONG_HOP_LE"
            });
        }

        if (dto.SoTien >= 1_000_000_000_000_000_000m || dto.GiaDau >= 1_000_000_000_000_000_000m
            || dto.SoTien != decimal.Truncate(dto.SoTien) || dto.GiaDau != decimal.Truncate(dto.GiaDau)
            || dto.SoLit >= 100_000_000m || dto.SoLit != decimal.Round(dto.SoLit, 2))
        {
            return BadRequest(new
            {
                thanhCong = false,
                loi = "Số liệu nhiên liệu vượt giới hạn hoặc sai định dạng.",
                huongGiaiQuyet = "Nhập tiền theo đồng nguyên và số lít có tối đa hai chữ số thập phân.",
                maLoi = "DU_LIEU_KHONG_HOP_LE"
            });
        }

        var chiPhi = new ChiPhiPhatSinh
        {
            DriverId = driverId,
            SoTien = dto.SoTien,
            GiaDau = dto.GiaDau,
            SoLit = dto.SoLit,
            GhiChu = string.IsNullOrWhiteSpace(dto.GhiChu) ? null : dto.GhiChu.Trim()
        };

        _db.ChiPhiPhatSinhs.Add(chiPhi);
        await _db.SaveChangesAsync();

        return Ok(new { thanhCong = true });
    }

    [HttpPost("doc-hoa-don")]
    [RequestSizeLimit(GioiHanYeuCauByte)]
    public async Task<IActionResult> DocHoaDon(IFormFile anh)
    {
        var dongHo = Stopwatch.StartNew();
        if (anh is null || anh.Length == 0)
        {
            return BadRequest(new DocHoaDonResponseDto
            {
                ThanhCong = false,
                Loi = "Chưa có ảnh hóa đơn được gửi lên",
                HuongGiaiQuyet = "Vui lòng chọn hoặc chụp ảnh hóa đơn nhiên liệu",
                MaLoi = "CHUA_CO_ANH"
            });
        }

        if (anh.Length > GioiHanAnhByte)
        {
            return BadRequest(new DocHoaDonResponseDto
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
        HttpContext.RequestAborted.ThrowIfCancellationRequested();
        var kieuAnh = AnhAnToan.XacDinhKieu(anhBytes);
        HttpContext.RequestAborted.ThrowIfCancellationRequested();
        if (kieuAnh is null)
            return NhapTay("ANH_KHONG_HOP_LE", "Ảnh nhiên liệu phải là JPEG hoặc PNG hợp lệ, tối đa 25 triệu điểm ảnh.", 400);

        var nganSach = NganSachNhanDien - dongHo.Elapsed;
        if (nganSach <= TimeSpan.Zero)
        {
            return NhapTay("QUA_HAN_OCR", "Máy chủ đã hết thời gian đọc ảnh nhiên liệu.", 503);
        }

        using var huy = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        huy.CancelAfter(nganSach);
        var cheDo = _ocrShadow.LayCheDoNhienLieu();
        if (cheDo is OcrShadowService.CheDoNhienLieu.OcrFirst or OcrShadowService.CheDoNhienLieu.OcrOnly)
        {
            return await DocNhienLieuTruocAsync(anhBytes, kieuAnh, dongHo, nganSach, cheDo == OcrShadowService.CheDoNhienLieu.OcrOnly, huy.Token);
        }

        var luotShadow = _ocrShadow.ThuXepHangNhienLieu(anhBytes, kieuAnh);

        DocHoaDonKetQuaAi ketQuaAi;
        try
        {
            ketQuaAi = await _hoaDonClient.DocHoaDonAsync(anhBytes, kieuAnh, huy.Token);
            huy.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (huy.IsCancellationRequested)
        {
            luotShadow?.GhiKetQuaNhienLieu(null);
            if (HttpContext.RequestAborted.IsCancellationRequested)
            {
                return new EmptyResult();
            }
            return NhapTay("QUA_HAN_OCR", "Đọc ảnh quá lâu.", 503);
        }
        catch (Exception ex)
        {
            luotShadow?.GhiKetQuaNhienLieu(null);
            _logger.LogError("Gemini nhiên liệu thất bại. HTTP={HttpStatus} LoaiLoi={LoaiLoi} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                (int?)((ex as HttpRequestException)?.StatusCode), ex.GetType().Name, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
            return StatusCode(503, new DocHoaDonResponseDto
            {
                ThanhCong = false,
                Loi = "Hệ thống đọc hóa đơn đang tạm gián đoạn",
                HuongGiaiQuyet = "Vui lòng thử lại sau ít phút, hoặc nhập tay số liệu từ hóa đơn",
                MaLoi = "LOI_DICH_VU_AI"
            });
        }

        luotShadow?.GhiKetQuaNhienLieu(ketQuaAi);
        if (!ketQuaAi.LaHoaDon)
        {
            return Ok(new DocHoaDonResponseDto
            {
                ThanhCong = false,
                LaHoaDon = false,
                Loi = "Ảnh gửi lên không phải là hóa đơn nhiên liệu",
                HuongGiaiQuyet = "Hãy chụp lại rõ nét hóa đơn cây xăng (xăng/dầu diesel)",
                MaLoi = "KHONG_PHAI_HOA_DON"
            });
        }

        bool khopSoLieu = true;
        string? canhBao = null;

        if (ketQuaAi.SoLit.HasValue && ketQuaAi.DonGia.HasValue && ketQuaAi.ThanhTien.HasValue)
        {
            var tich = ketQuaAi.SoLit.Value * ketQuaAi.DonGia.Value;
            var lech = Math.Abs(tich - ketQuaAi.ThanhTien.Value);

            if (lech > 1000m)
            {
                khopSoLieu = false;
                canhBao = $"Số tiền tính toán ({tich:N0} đ) lệch so với tổng tiền trên hóa đơn ({ketQuaAi.ThanhTien.Value:N0} đ). Vui lòng kiểm tra kỹ lại.";
            }
        }

        return Ok(new DocHoaDonResponseDto
        {
            ThanhCong = true,
            LaHoaDon = true,
            SoLit = ketQuaAi.SoLit,
            DonGia = ketQuaAi.DonGia,
            ThanhTien = ketQuaAi.ThanhTien,
            LoaiNhienLieu = ketQuaAi.LoaiNhienLieu,
            NgayGio = ketQuaAi.NgayGio,
            TenCuaHang = ketQuaAi.TenCuaHang,
            KhopSoLieu = khopSoLieu,
            CanhBao = canhBao,
            TruongNghiNgo = ketQuaAi.TruongNghiNgo
        });
    }

    private async Task<IActionResult> DocNhienLieuTruocAsync(byte[] anh, string kieuNoiDung, Stopwatch dongHo,
        TimeSpan nganSach, bool chiOcr, CancellationToken huy)
    {
        using var huyPaddle = CancellationTokenSource.CreateLinkedTokenSource(huy);
        var gioiHanPaddle = _ocrShadow.LayTimeoutNhienLieuTrucTiep();
        if (nganSach > gioiHanPaddle)
        {
            nganSach = gioiHanPaddle;
        }
        long batDauPaddle = Stopwatch.GetTimestamp();
        huyPaddle.CancelAfter(nganSach);

        OcrShadowService.KetQuaNhienLieuTrucTiep ketQua;
        try
        {
            ketQua = await _ocrShadow.DocNhienLieuTruocAsync(anh, kieuNoiDung, nganSach, batDauPaddle, huyPaddle.Token);
            huyPaddle.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (huyPaddle.IsCancellationRequested || (chiOcr && !HttpContext.RequestAborted.IsCancellationRequested))
        {
            ketQua = new("TIMEOUT", LoiKyThuat: true);
        }
        _logger.LogInformation(
            "{CheDo} nhiên liệu Paddle={TrangThai} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
            chiOcr ? "OcrOnly" : "OcrFirst", ketQua.TrangThai, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);

        if (ketQua.LoiKyThuat)
        {
            if (chiOcr)
                return NhapTay("LOI_DICH_VU_AI", "Chưa đọc được ảnh nhiên liệu.", 503);

            return await DocNhienLieuDuPhongAsync(anh, kieuNoiDung, dongHo, huy);
        }
        if (ketQua.TrangThai == "ANH_BI_TU_CHOI")
        {
            return NhapTay("ANH_KHONG_HOP_LE", "Ảnh nhiên liệu phải là JPEG hoặc PNG hợp lệ.", 400);
        }
        if (ketQua.LoaiAnh == "DONG_HO_CO")
        {
            var chiSo = ketQua.ChiSoCongDon;
            return NhapTay(ketQua.TrangThai == "MAU_THUAN" ? "MAU_THUAN" : "DONG_HO_CO",
                chiSo is null ? "Chưa xác định được chỉ số cộng dồn của đồng hồ cơ."
                : $"OCR gợi ý chỉ số cộng dồn {chiSo}. Hãy đối chiếu với đồng hồ. Chỉ số cộng dồn không phải số lít giao dịch.",
                loaiAnh: ketQua.LoaiAnh, chiSoCongDon: chiSo);
        }
        if (ketQua.SoLit is null || ketQua.DonGia is null || ketQua.ThanhTien is null)
        {
            var loi = ketQua.TrangThai == "MAU_THUAN" ? "Ảnh có nhiều bộ số liệu mâu thuẫn."
                : "Chưa đủ bằng chứng để điền số liệu giao dịch.";
            return NhapTay(ketQua.TrangThai == "MAU_THUAN" ? "MAU_THUAN" : "CAN_XAC_NHAN",
                loi, loaiAnh: ketQua.LoaiAnh);
        }

        return Ok(new DocNhienLieuResponse
        {
            ThanhCong = true, LaHoaDon = true, LoaiAnh = ketQua.LoaiAnh,
            SoLit = ketQua.SoLit, DonGia = ketQua.DonGia, ThanhTien = ketQua.ThanhTien,
            KhopSoLieu = true, TruongNghiNgo = ["so_lit", "don_gia", "thanh_tien"]
        });
    }

    private async Task<IActionResult> DocNhienLieuDuPhongAsync(byte[] anh, string kieuNoiDung,
        Stopwatch dongHo, CancellationToken huy)
    {
        if (huy.IsCancellationRequested || NganSachNhanDien - dongHo.Elapsed < NganSachGeminiToiThieu
            || !KhoaGeminiDuPhong.Wait(0))
        {
            return NhapTay("LOI_DICH_VU_AI", "Chưa đọc được ảnh nhiên liệu.", 503);
        }

        _logger.LogInformation("OCR First nhiên liệu gọi Gemini dự phòng. MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
            HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
        DocHoaDonKetQuaAi? ketQua;
        try
        {
            ketQua = await _hoaDonClient.DocHoaDonAsync(anh, kieuNoiDung, huy);
            huy.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (huy.IsCancellationRequested)
        {
            if (HttpContext.RequestAborted.IsCancellationRequested)
            {
                return new EmptyResult();
            }
            return NhapTay("QUA_HAN_OCR", "Đọc ảnh quá lâu.", 503);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Gemini nhiên liệu dự phòng thất bại. HTTP={HttpStatus} LoaiLoi={LoaiLoi} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                (int?)((ex as HttpRequestException)?.StatusCode), ex.GetType().Name, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
            ketQua = null;
        }
        finally
        {
            KhoaGeminiDuPhong.Release();
        }

        if (ketQua is not { LaHoaDon: true, SoLit: > 0 and <= 2000, DonGia: >= 5000 and <= 50000,
                ThanhTien: > 0 and <= 101_000_000, TruongNghiNgo.Count: 0 }
            || string.IsNullOrWhiteSpace(ketQua.TenCuaHang) || string.IsNullOrWhiteSpace(ketQua.NgayGio)
            || Math.Abs(ketQua.SoLit.Value * ketQua.DonGia.Value - ketQua.ThanhTien.Value)
                > ketQua.SoLit.Value * ketQua.DonGia.Value * 0.01m)
        {
            return NhapTay("CAN_XAC_NHAN", "Chưa xác minh được số liệu giao dịch từ ảnh.");
        }

        return Ok(new DocNhienLieuResponse
        {
            ThanhCong = true, LaHoaDon = true, KhopSoLieu = true,
            SoLit = ketQua.SoLit, DonGia = ketQua.DonGia, ThanhTien = ketQua.ThanhTien,
            LoaiNhienLieu = ketQua.LoaiNhienLieu, NgayGio = ketQua.NgayGio, TenCuaHang = ketQua.TenCuaHang,
            TruongNghiNgo = ["so_lit", "don_gia", "thanh_tien"]
        });
    }

    private ObjectResult NhapTay(string maLoi, string loi, int maHttp = 200, string? loaiAnh = null,
        string? chiSoCongDon = null) =>
        StatusCode(maHttp, new DocNhienLieuResponse
        {
            MaLoi = maLoi, Loi = loi, HuongGiaiQuyet = $"{loi} {HuongDanNhapTay}",
            LoaiAnh = loaiAnh, ChiSoCongDon = chiSoCongDon
        });

    private int LayDriverId() => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private sealed class DocNhienLieuResponse : DocHoaDonResponseDto
    {
        public string? LoaiAnh { get; init; }
        public string? ChiSoCongDon { get; init; }
        public bool CanXacNhan => true;
    }
}
