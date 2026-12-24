using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using DoAnOlympics.Api.Data;
using DoAnOlympics.Api.Models;
using DoAnOlympics.Api.Repositories;
using DoAnOlympics.Api.Services;
using DoAnOlympics.Api.Validators;

namespace DoAnOlympics.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ContainerController : ControllerBase
{
    private readonly IGeminiOcrClient _geminiClient;
    private readonly IGoogleSheetsService _sheetsService;
    private readonly IContainerRecordRepository _recordRepo;
    private readonly IDriverRepository _driverRepo;
    private readonly IAnhLuuTruService _anhLuuTru;
    private readonly AppDbContext _db;
    private readonly ILogger<ContainerController> _logger;
    private readonly OcrShadowService _ocrShadow;
    private readonly IDataProtector _baoVePhieu;

    private const int DungSaiPhut = 5;
    private const int ChoKhoaContainerMs = 5000;
    private const long GioiHanAnhByte = AnhAnToan.GioiHanByte;
    private const long GioiHanYeuCauByte = 11 * 1024 * 1024;
    private static readonly TimeSpan NganSachNhanDien = TimeSpan.FromSeconds(24);
    private static readonly TimeSpan NganSachGemini = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan NganSachGeminiToiThieu = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan HanPhieuXacNhan = TimeSpan.FromMinutes(30);

    public ContainerController(
        IGeminiOcrClient geminiClient,
        IGoogleSheetsService sheetsService,
        IContainerRecordRepository recordRepo,
        IDriverRepository driverRepo,
        IAnhLuuTruService anhLuuTru,
        AppDbContext db,
        ILogger<ContainerController> logger,
        OcrShadowService ocrShadow,
        IDataProtectionProvider baoVeDuLieu)
    {
        _geminiClient = geminiClient;
        _sheetsService = sheetsService;
        _recordRepo = recordRepo;
        _driverRepo = driverRepo;
        _anhLuuTru = anhLuuTru;
        _db = db;
        _logger = logger;
        _ocrShadow = ocrShadow;
        _baoVePhieu = baoVeDuLieu.CreateProtector("AoDA.Container.XacNhan.v1");
    }

    [HttpPost("scan")]
    [RequestSizeLimit(GioiHanYeuCauByte)]
    public async Task<IActionResult> Scan(
      IFormFile anh,
      [FromForm] int? loaiHinhChuyenId,
      [FromForm] string? diaDiem,
      [FromForm] Guid? maYeuCau,
      [FromForm] DateTimeOffset? thoiGianChup,
      [FromForm] double? viDo,
      [FromForm] double? kinhDo,
      [FromForm] bool hoTroXacNhan = false,
      [FromForm] bool xacNhan = false,
      [FromForm] string? phieuXacNhan = null,
      [FromForm] string? maContainerXacNhan = null)
    {
        var dongHo = Stopwatch.StartNew();
        var cheDo = _ocrShadow.LayCheDoContainer();
        bool chiOcr = cheDo == OcrShadowService.CheDoContainer.OcrOnly;
        bool ocrFirst = chiOcr || cheDo == OcrShadowService.CheDoContainer.OcrFirst;
        bool dangXacNhan = xacNhan || phieuXacNhan is not null || maContainerXacNhan is not null;
        int driverId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

        if (anh is null || anh.Length == 0)
        {
            return BadRequest(new
            {
                thanhCong = false,
                loi = "Chưa có ảnh nào được gửi lên",
                huongGiaiQuyet = "Vui lòng chụp ảnh container rồi thử lại",
                maLoi = "CHUA_CO_ANH"
            });
        }

        int kichThuocAnh = (int)Math.Min(anh.Length, int.MaxValue);

        if (anh.Length > GioiHanAnhByte)
        {
            var loi = BadRequest(new
            {
                thanhCong = false,
                loi = "Ảnh quá lớn",
                huongGiaiQuyet = "Vui lòng chụp lại với độ phân giải thấp hơn",
                maLoi = "ANH_QUA_LON"
            });
            return ocrFirst || dangXacNhan ? loi : await KetThucQuet(loi, driverId, maYeuCau, kichThuocAnh, dongHo, "ANH_QUA_LON");
        }

        var driver = await _driverRepo.TimTheoIdAsync(driverId);
        if (driver is null) return Unauthorized();

        if (!dangXacNhan && maYeuCau.HasValue)
        {
            var daLuuTruoc = await _db.ContainerRecords
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.MaYeuCau == maYeuCau.Value && c.DriverId == driverId);

            if (daLuuTruoc is not null)
            {
                var ketQua = KetQuaDaLuu(daLuuTruoc);
                return ocrFirst ? ketQua : await KetThucQuet(ketQua, driverId, maYeuCau, kichThuocAnh, dongHo, "TRUNG_YEU_CAU", daLuuTruoc.MaContainer);
            }
        }

        if (!dangXacNhan && !hoTroXacNhan)
        {
            return StatusCode(426, new
            {
                thanhCong = false,
                maLoi = "CAN_CAP_NHAT_APP",
                huongGiaiQuyet = "Cập nhật ứng dụng AoDA để xác nhận mã container. Hãy giữ ảnh đang chờ."
            });
        }

        if (!dangXacNhan && (maYeuCau is null || maYeuCau == Guid.Empty))
        {
            return BadRequest(new
            {
                thanhCong = false,
                maLoi = "MA_YEU_CAU_KHONG_HOP_LE",
                huongGiaiQuyet = "Mã yêu cầu không hợp lệ. Hãy gửi lại ảnh từ ứng dụng AoDA."
            });
        }

        if (!dangXacNhan && diaDiem is { Length: > 512 })
        {
            return BadRequest(new
            {
                thanhCong = false,
                maLoi = "KHONG_DOC_DUOC",
                huongGiaiQuyet = "Địa điểm quá dài. Vui lòng nhập tối đa 512 ký tự."
            });
        }

        using var ms = new MemoryStream();
        await anh.CopyToAsync(ms, HttpContext.RequestAborted);
        byte[] anhBytes = ms.ToArray();
        bool toaDoHopLe = viDo is >= -90 and <= 90 && kinhDo is >= -180 and <= 180;
        var thongTin = new ThongTinQuet(loaiHinhChuyenId, diaDiem, thoiGianChup?.ToUniversalTime(),
            toaDoHopLe ? viDo : null, toaDoHopLe ? kinhDo : null);
        if (dangXacNhan)
        {
            return await XacNhanMaAsync(driver, anhBytes, maYeuCau, phieuXacNhan, maContainerXacNhan, dongHo);
        }

        HttpContext.RequestAborted.ThrowIfCancellationRequested();
        var kieuAnh = AnhAnToan.XacDinhKieu(anhBytes);
        HttpContext.RequestAborted.ThrowIfCancellationRequested();
        if (kieuAnh is null)
        {
            return BadRequest(new
            {
                thanhCong = false,
                maLoi = "KHONG_DOC_DUOC",
                huongGiaiQuyet = "Vui lòng chụp lại hoặc chọn ảnh JPEG hoặc PNG hợp lệ, tối đa 25 triệu điểm ảnh."
            });
        }

        var nganSach = cheDo == OcrShadowService.CheDoContainer.Gemini ? NganSachGemini : NganSachNhanDien;
        var conLai = nganSach - dongHo.Elapsed;
        if (conLai <= TimeSpan.Zero)
        {
            return PhanHoiLoiAi(GeminiLoiLoai.TamThoi);
        }

        using var huyNhanDien = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        huyNhanDien.CancelAfter(conLai);
        if (ocrFirst)
        {
            return await DocOcrFirstAsync(driverId, anhBytes, kieuAnh, maYeuCau, thongTin, hoTroXacNhan, chiOcr, dongHo, huyNhanDien.Token);
        }

        var doiChieu = cheDo == OcrShadowService.CheDoContainer.Shadow
            ? _ocrShadow.ThuXepHang(anhBytes, kieuAnh)
            : null;

        GeminiOcrResult ketQuaOcr;
        try
        {
            ketQuaOcr = await _geminiClient.DocMaContainerAsync(anhBytes, kieuAnh, huyNhanDien.Token);
            huyNhanDien.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            doiChieu?.GhiKetQuaGemini(null);
            throw;
        }
        catch (Exception ex)
        {
            doiChieu?.GhiKetQuaGemini(null);
            var loaiLoi = PhanLoaiNgoaiLe(ex);
            GhiLoiGemini(ex, huyNhanDien.Token, dongHo);
            return await KetThucQuet(PhanHoiLoiAi(loaiLoi), driverId, maYeuCau, kichThuocAnh, dongHo, MaLoiAi(loaiLoi));
        }
        doiChieu?.GhiKetQuaGemini(ketQuaOcr);

        if (!string.IsNullOrWhiteSpace(ketQuaOcr.GhiChu))
        {
            _logger.LogWarning("Gemini Container báo lỗi. HTTP={HttpStatus} LoaiLoi={LoaiLoi} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                ketQuaOcr.MaHttp, MaLoiAi(ketQuaOcr.Loai), maYeuCau, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
            return await KetThucQuet(PhanHoiLoiAi(ketQuaOcr.Loai), driverId, maYeuCau, kichThuocAnh, dongHo, MaLoiAi(ketQuaOcr.Loai));
        }

        if (!ketQuaOcr.DocDuoc || string.IsNullOrWhiteSpace(ketQuaOcr.MaContainer))
        {
            return await KetThucQuet(
                Ok(new
                {
                    thanhCong = false,
                    loi = "Không đọc được mã container trong ảnh",
                    huongGiaiQuyet = "Vui lòng chụp lại, đảm bảo mã container rõ nét và đủ ánh sáng",
                    maLoi = "KHONG_DOC_DUOC"
                }),
                driverId, maYeuCau, kichThuocAnh, dongHo, "KHONG_DOC_DUOC");
        }

        bool hopLe = Iso6346Validator.IsValid(ketQuaOcr.MaContainer, out _);

        if (!hopLe)
        {
            return await KetThucQuet(
                Ok(new
                {
                    thanhCong = false,
                    loi = $"Mã container đọc được ({ketQuaOcr.MaContainer}) không đúng định dạng",
                    huongGiaiQuyet = "Vui lòng chụp lại ảnh rõ hơn, đảm bảo thấy đủ toàn bộ mã container",
                    maLoi = "CHECKSUM_SAI",
                    maContainer = ketQuaOcr.MaContainer
                }),
                driverId, maYeuCau, kichThuocAnh, dongHo, "CHECKSUM_SAI", ketQuaOcr.MaContainer);
        }

        var maGoiY = ketQuaOcr.MaContainer.Trim().Replace(" ", "").ToUpperInvariant();
        return PhanHoiCanXacNhan("CAN_XAC_NHAN", "Gemini", driverId, maYeuCau, thongTin,
            anhBytes, hoTroXacNhan, [maGoiY]);
    }

    private async Task<IActionResult> XacNhanMaAsync(Driver driver, byte[] anh, Guid? maYeuCau, string? phieu,
        string? maNhap, Stopwatch dongHo)
    {
        PhieuQuet? daCap = null;
        if (phieu is { Length: > 0 and <= 8192 } && maYeuCau.HasValue && maYeuCau.Value != Guid.Empty)
        {
            try
            {
                daCap = JsonSerializer.Deserialize<PhieuQuet>(_baoVePhieu.Unprotect(phieu));
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException)
            {
            }
        }

        if (daCap is null || daCap.DriverId != driver.Id || daCap.MaYeuCau != maYeuCau ||
            !string.Equals(daCap.Sha256, Convert.ToHexString(SHA256.HashData(anh)), StringComparison.Ordinal))
        {
            return StatusCode(403, new
            {
                thanhCong = false,
                maLoi = "PHIEU_XAC_NHAN_KHONG_HOP_LE",
                huongGiaiQuyet = "Không xác thực được yêu cầu và ảnh gốc. Hãy kiểm tra tài khoản hoặc báo quản lý."
            });
        }

        var ma = maNhap?.Trim().Replace(" ", "").ToUpperInvariant();
        if (ma is not { Length: 11 } || !ma[..3].All(c => c is >= 'A' and <= 'Z') ||
            ma[3] is not ('U' or 'J' or 'Z') || !ma[4..].All(c => c is >= '0' and <= '9') ||
            !Iso6346Validator.IsValid(ma, out _))
        {
            return BadRequest(new
            {
                thanhCong = false,
                maLoi = "CHECKSUM_SAI",
                huongGiaiQuyet = "Mã chưa đúng chuẩn ISO 6346. Hãy đối chiếu đủ 11 ký tự trên ảnh."
            });
        }

        var daLuu = await _db.ContainerRecords.AsNoTracking().FirstOrDefaultAsync(c => c.MaYeuCau == daCap.MaYeuCau);
        if (daLuu is not null)
        {
            return daLuu.DriverId == driver.Id ? KetQuaDaLuu(daLuu) : XungDotMaYeuCau();
        }

        HttpContext.RequestAborted.ThrowIfCancellationRequested();
        if (daCap.HetHanUtc is null || daCap.HetHanUtc <= DateTimeOffset.UtcNow)
        {
            return StatusCode(403, new
            {
                thanhCong = false,
                maLoi = "PHIEU_XAC_NHAN_HET_HAN",
                maYeuCau,
                phieuXacNhan = TaoPhieuXacNhan(daCap),
                huongGiaiQuyet = "Phiếu xác nhận đã hết hạn. Hãy đối chiếu lại mã trên ảnh gốc rồi xác nhận lần nữa."
            });
        }

        return await LuuKetQuaAsync(driver, anh, ma, maYeuCau, daCap.ThongTin, dongHo);
    }

    private IActionResult XungDotMaYeuCau() => Conflict(new
    {
        thanhCong = false,
        maLoi = "TRUNG_KHAC_TAI_XE",
        huongGiaiQuyet = "Yêu cầu này đã được ghi nhận. Hãy báo quản lý để kiểm tra."
    });

    private async Task<IActionResult> LuuKetQuaAsync(Driver driver, byte[] anhBytes, string maContainer, Guid? maYeuCau,
        ThongTinQuet thongTin, Stopwatch dongHo)
    {
        int driverId = driver.Id;
        int kichThuocAnh = anhBytes.Length;
        var (loaiHinhChuyenId, diaDiem, thoiGianChup, viDo, kinhDo) = thongTin;
        var bayGio = DateTime.UtcNow;
        var thoiGianQuet = bayGio;
        if (thoiGianChup.HasValue)
        {
            var gioChup = thoiGianChup.Value.UtcDateTime;
            thoiGianQuet = gioChup > bayGio ? bayGio : gioChup;
        }

        maContainer = maContainer.Trim().Replace(" ", "").ToUpperInvariant();
        var ngayChup = GioVietNam.NgayCuaThoiDiem(thoiGianQuet);
        var moBatDauMuon = thoiGianQuet.AddMinutes(DungSaiPhut);
        var chuyenKhop = await _db.PhanCongChuyens
            .Where(p => p.DriverId == driverId
                && p.DonHang!.NgayChay == ngayChup
                && p.ThoiGianBatDau != null
                && p.ThoiGianBatDau <= moBatDauMuon
                && (p.ThoiGianKetThuc == null || p.ThoiGianKetThuc >= thoiGianQuet))
            .OrderBy(p => p.ThoiGianBatDau)
            .FirstOrDefaultAsync();

        int? loaiHinhHopLe = null;
        if (loaiHinhChuyenId.HasValue
            && await _db.LoaiHinhChuyens.AnyAsync(l => l.Id == loaiHinhChuyenId.Value))
        {
            loaiHinhHopLe = loaiHinhChuyenId.Value;
        }

        double? viDoHopLe = null;
        double? kinhDoHopLe = null;
        if (viDo is >= -90 and <= 90 && kinhDo is >= -180 and <= 180)
        {
            viDoHopLe = viDo;
            kinhDoHopLe = kinhDo;
        }

        var record = new ContainerRecord
        {
            DriverId = driverId,
            MaContainer = maContainer,
            ChecksumHopLe = true,
            ThoiGianQuet = thoiGianQuet,
            PhanCongChuyenId = chuyenKhop?.Id,
            LoaiHinhChuyenId = loaiHinhHopLe,
            DiaDiem = string.IsNullOrWhiteSpace(diaDiem) ? null : diaDiem.Trim(),
            MaYeuCau = maYeuCau,
            ViDo = viDoHopLe,
            KinhDo = kinhDoHopLe,
            ThoiGianNhanServer = bayGio
        };

        var huy = HttpContext.RequestAborted;
        ContainerRecord? daLuu;
        int maKhoa;
        try
        {
            (maKhoa, daLuu) = await KiemTraVaGhiContainerAsync(record, ngayChup, huy);
        }
        catch (DbUpdateException) when (maYeuCau.HasValue)
        {
            _db.Entry(record).State = EntityState.Detached;
            daLuu = await _db.ContainerRecords.AsNoTracking()
                .FirstOrDefaultAsync(c => c.MaYeuCau == maYeuCau.Value, huy);
            if (daLuu is null) throw;
            maKhoa = 0;
        }

        if (maKhoa < 0)
        {
            huy.ThrowIfCancellationRequested();
            _logger.LogWarning("Không lấy được khóa ghi Container. MaKhoa={MaKhoa} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet}",
                maKhoa, maYeuCau, HttpContext.TraceIdentifier);
            Response.Headers.RetryAfter = "2";
            return StatusCode(503, new
            {
                thanhCong = false,
                maLoi = "CONTAINER_DANG_XU_LY",
                huongGiaiQuyet = "Chưa thể ghi nhận lúc này. Hãy giữ ảnh và thử lại sau."
            });
        }

        if (daLuu is not null)
        {
            if (maYeuCau.HasValue && daLuu.MaYeuCau == maYeuCau)
            {
                if (daLuu.DriverId != driverId) return XungDotMaYeuCau();
                return KetQuaDaLuu(daLuu);
            }

            bool cungTaiXe = daLuu.DriverId == driverId;
            var maLoi = cungTaiXe ? "LAP_DON" : "TRUNG_KHAC_TAI_XE";
            return await KetThucQuet(
                Conflict(new
                {
                    thanhCong = false,
                    loi = cungTaiXe ? "Bạn đã quét container này trong cùng ngày rồi"
                        : "Container này đã được tài xế khác ghi nhận trong cùng ngày",
                    huongGiaiQuyet = cungTaiXe
                        ? "Không cần quét lại. Nếu đây thực sự là 2 chuyến hàng khác nhau, báo cho quản lý kiểm tra"
                        : "Kiểm tra lại đúng thùng container. Nếu chắc chắn đúng thùng này, báo cho quản lý kiểm tra",
                    maLoi,
                    maContainer,
                    thoiGianDaQuetTruoc = daLuu.ThoiGianQuet
                }),
                driverId, maYeuCau, kichThuocAnh, dongHo, maLoi, maContainer);
        }

        try
        {
            record.AnhPublicId = await _anhLuuTru.TaiLenAsync(anhBytes, "container");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Lưu ảnh Container thất bại. LoaiLoi={LoaiLoi} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet}",
                ex.GetType().Name, maYeuCau, HttpContext.TraceIdentifier);
        }

        try
        {
            await _sheetsService.GhiDongLuongAsync(driver.MaTaiXe, driver.HoTen, maContainer, record.ThoiGianQuet);
            record.DaGhiSheet = true;
        }
        catch (Exception ex)
        {
            _logger.LogError("Ghi bảng lương Google Sheets thất bại. LoaiLoi={LoaiLoi} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                ex.GetType().Name, maYeuCau, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
        }

        if (record.AnhPublicId is not null || record.DaGhiSheet)
        {
            try
            {
                await _recordRepo.CapNhatAsync(record);
            }
            catch (DbUpdateException ex)
            {
                _db.Entry(record).State = EntityState.Detached;
                record.AnhPublicId = null;
                record.DaGhiSheet = false;
                _logger.LogError("Không cập nhật được trạng thái đồng bộ Container. LoaiLoi={LoaiLoi} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet}",
                    ex.GetType().Name, maYeuCau, HttpContext.TraceIdentifier);
            }
        }

        return await KetThucQuet(
            KetQuaDaLuu(record), driverId, maYeuCau, kichThuocAnh, dongHo,
            !record.DaGhiSheet ? "THANH_CONG_LOI_SHEET" : record.AnhPublicId is null ? "THANH_CONG_LOI_ANH" : "THANH_CONG",
            maContainer);
    }

    private async Task<(int MaKhoa, ContainerRecord? DaLuu)> KiemTraVaGhiContainerAsync(
        ContainerRecord record, DateTime ngayNghiepVu, CancellationToken huy)
    {
        var (tuUtc, denUtc) = GioVietNam.KhoangNgayUtc(ngayNghiepVu);
        var ngayKhoa = ngayNghiepVu.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        await using var giaoDich = await _db.Database.BeginTransactionAsync(huy);
        var maKhoa = new SqlParameter("@KetQua", SqlDbType.Int) { Direction = ParameterDirection.Output };
        var taiNguyen = new SqlParameter("@TaiNguyen", SqlDbType.NVarChar, 255)
        {
            Value = $"AoDA.Container:{ngayKhoa}:{record.MaContainer}"
        };
        var choKhoa = new SqlParameter("@ChoKhoa", SqlDbType.Int) { Value = ChoKhoaContainerMs };
        await _db.Database.ExecuteSqlRawAsync(
            "EXEC @KetQua = sys.sp_getapplock @Resource = @TaiNguyen, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @ChoKhoa",
            new object[] { maKhoa, taiNguyen, choKhoa }, huy);
        var ketQua = maKhoa.Value is int giaTri ? giaTri : -999;
        if (ketQua < 0) return (ketQua, null);

        ContainerRecord? daLuu = null;
        if (record.MaYeuCau.HasValue)
        {
            daLuu = await _db.ContainerRecords.AsNoTracking()
                .FirstOrDefaultAsync(c => c.MaYeuCau == record.MaYeuCau, huy);
        }

        daLuu ??= await _recordRepo.TimBanGhiTrungAsync(record.MaContainer, tuUtc, denUtc);
        if (daLuu is not null) return (ketQua, daLuu);

        huy.ThrowIfCancellationRequested();
        await _recordRepo.ThemMoiAsync(record);
        await giaoDich.CommitAsync(huy);
        return (ketQua, null);
    }

    private async Task<IActionResult> DocOcrFirstAsync(int driverId, byte[] anh, string kieuNoiDung, Guid? maYeuCau,
        ThongTinQuet thongTin, bool hoTroXacNhan, bool chiOcr, Stopwatch dongHo, CancellationToken huy)
    {
        OcrShadowService.KetQuaContainerTrucTiep ketQuaFastApi;
        var batDauOcr = Stopwatch.GetTimestamp();
        var conLai = NganSachNhanDien - dongHo.Elapsed - NganSachGeminiToiThieu - TimeSpan.FromMilliseconds(250);
        var timeoutOcr = _ocrShadow.LayTimeoutOcrFirst();
        var nganSachOcr = conLai < timeoutOcr ? conLai : timeoutOcr;
        if (nganSachOcr <= TimeSpan.Zero)
        {
            ketQuaFastApi = new("KHONG_DU_NGAN_SACH_FASTAPI", []);
        }
        else
        {
            using var huyOcr = CancellationTokenSource.CreateLinkedTokenSource(huy);
            huyOcr.CancelAfter(nganSachOcr);
            try
            {
                ketQuaFastApi = await _ocrShadow.DocContainerTruocAsync(anh, kieuNoiDung, nganSachOcr, batDauOcr, huyOcr.Token);
                huyOcr.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (huyOcr.IsCancellationRequested || (chiOcr && !HttpContext.RequestAborted.IsCancellationRequested))
            {
                HttpContext.RequestAborted.ThrowIfCancellationRequested();
                ketQuaFastApi = new("TIMEOUT_HTTP", []);
            }
        }

        var (trangThai, ungVien) = ketQuaFastApi;
        _logger.LogInformation("Container {CheDo} FastApi={TrangThaiFastApi} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
            chiOcr ? "OcrOnly" : "OcrFirst", trangThai, maYeuCau, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);

        if (trangThai == "ANH_BI_TU_CHOI")
        {
            return Ok(new
            {
                thanhCong = false,
                maLoi = "KHONG_DOC_DUOC",
                huongGiaiQuyet = "Vui lòng chụp lại hoặc chọn ảnh JPEG hoặc PNG hợp lệ."
            });
        }
        if (trangThai == "KHONG_DOC_DUOC")
        {
            return Ok(new
            {
                thanhCong = false,
                maLoi = "KHONG_DOC_DUOC",
                trangThaiOcr = trangThai,
                canXacNhan = false,
                nguonNhanDien = "FastApi",
                maYeuCau,
                ungVien,
                huongGiaiQuyet = "Vui lòng chụp lại, đảm bảo mã container rõ nét và đủ ánh sáng."
            });
        }
        if (trangThai is "DOC_DUOC" or "CAN_XAC_NHAN" or "MAU_THUAN")
        {
            return PhanHoiCanXacNhan(trangThai, "FastApi", driverId, maYeuCau, thongTin, anh, hoTroXacNhan, ungVien);
        }

        if (chiOcr)
        {
            _logger.LogInformation("OcrOnly Container {TrangThai} - chờ thử lại", trangThai);
            return StatusCode(503, new
            {
                thanhCong = false,
                maLoi = "HET_LUOT",
                huongGiaiQuyet = "Chưa đọc được mã. Giữ ảnh để thử lại sau."
            });
        }

        if (huy.IsCancellationRequested || NganSachNhanDien - dongHo.Elapsed < NganSachGeminiToiThieu)
        {
            _logger.LogInformation("Container OCR First Gemini={TrangThaiGemini} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                "BO_QUA_HET_NGAN_SACH", maYeuCau, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
            return PhanHoiLoiAi(GeminiLoiLoai.TamThoi);
        }

        try
        {
            var ketQua = await _geminiClient.DocMaContainerAsync(anh, kieuNoiDung, huy);
            huy.ThrowIfCancellationRequested();
            var loaiLoi = string.IsNullOrWhiteSpace(ketQua.GhiChu) ? GeminiLoiLoai.KhongCoNoiDung : ketQua.Loai;
            if (!string.IsNullOrWhiteSpace(ketQua.GhiChu) || !ketQua.DocDuoc || string.IsNullOrWhiteSpace(ketQua.MaContainer)
                || !Iso6346Validator.IsValid(ketQua.MaContainer, out _))
            {
                _logger.LogInformation("Container OCR First Gemini={TrangThaiGemini} HTTP={HttpStatus} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                    MaLoiAi(loaiLoi), ketQua.MaHttp, maYeuCau, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
                return PhanHoiLoiAi(loaiLoi);
            }

            _logger.LogInformation("Container OCR First Gemini={TrangThaiGemini} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                "CAN_XAC_NHAN", maYeuCau, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
            return PhanHoiCanXacNhan("CAN_XAC_NHAN", "Gemini", driverId, maYeuCau, thongTin, anh, hoTroXacNhan,
                [ketQua.MaContainer.Trim().Replace(" ", "").ToUpperInvariant()]);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var loaiLoi = PhanLoaiNgoaiLe(ex);
            GhiLoiGemini(ex, huy, dongHo);
            return PhanHoiLoiAi(loaiLoi);
        }
    }

    private IActionResult PhanHoiCanXacNhan(string trangThai, string nguon, int driverId, Guid? maYeuCau,
        ThongTinQuet thongTin, byte[] anh, bool hoTroXacNhan, string[] ungVien)
    {
        string? phieuXacNhan = null;
        if (hoTroXacNhan && maYeuCau.HasValue && maYeuCau.Value != Guid.Empty)
        {
            var phieu = new PhieuQuet(driverId, maYeuCau.Value, Convert.ToHexString(SHA256.HashData(anh)), thongTin);
            phieuXacNhan = TaoPhieuXacNhan(phieu);
        }

        return Ok(new
        {
            thanhCong = false,
            maLoi = phieuXacNhan is null ? "KHONG_DOC_DUOC" : "CAN_XAC_NHAN",
            trangThaiOcr = trangThai,
            canXacNhan = true,
            nguonNhanDien = nguon,
            maYeuCau,
            phieuXacNhan,
            ungVien = phieuXacNhan is null ? [] : ungVien,
            huongGiaiQuyet = "Hãy đối chiếu mã trên ảnh gốc rồi xác nhận. Ảnh vẫn được giữ trên thiết bị."
        });
    }

    private string TaoPhieuXacNhan(PhieuQuet phieu) =>
        _baoVePhieu.Protect(JsonSerializer.Serialize(phieu with { HetHanUtc = DateTimeOffset.UtcNow.Add(HanPhieuXacNhan) }));

    private sealed record ThongTinQuet(int? LoaiHinhChuyenId, string? DiaDiem, DateTimeOffset? ThoiGianChup,
        double? ViDo, double? KinhDo);

    private sealed record PhieuQuet(int DriverId, Guid MaYeuCau, string Sha256, ThongTinQuet ThongTin,
        DateTimeOffset? HetHanUtc = null);

    private void GhiLoiGemini(Exception ex, CancellationToken huy, Stopwatch dongHo)
    {
        var http = ex as HttpRequestException;
        var goc = ex.GetBaseException();
        var loai = ex switch
        {
            OperationCanceledException when huy.IsCancellationRequested => "HET_NGAN_SACH",
            OperationCanceledException when goc is TimeoutException => "HET_HAN_HTTP",
            OperationCanceledException => "BI_HUY",
            HttpRequestException when http?.StatusCode is not null => "LOI_HTTP",
            HttpRequestException => "LOI_KET_NOI",
            JsonException or KeyNotFoundException => "LOI_DOC_JSON",
            _ => "LOI_XU_LY"
        };
        _logger.LogError("Gemini Container LoaiLoi={LoaiLoi} NgoaiLe={NgoaiLe} LoiGoc={LoiGoc} KetNoi={KetNoi} Socket={Socket} HTTP={HttpStatus} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
            loai, ex.GetType().Name, goc.GetType().Name, http?.HttpRequestError,
            (goc as System.Net.Sockets.SocketException)?.SocketErrorCode, (int?)http?.StatusCode,
            HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
    }

    private static GeminiLoiLoai PhanLoaiNgoaiLe(Exception ex) => ex switch
    {
        InvalidOperationException or KeyNotFoundException or JsonException => GeminiLoiLoai.KhongCoNoiDung,
        _ => GeminiLoiLoai.TamThoi
    };

    private IActionResult PhanHoiLoiAi(GeminiLoiLoai loai)
    {
        switch (loai)
        {
            case GeminiLoiLoai.CauHinh:
                return StatusCode(500, new
                {
                    thanhCong = false,
                    loi = "Hệ thống nhận diện ảnh đang gặp sự cố cấu hình",
                    huongGiaiQuyet = "Vui lòng báo cho quản lý để kiểm tra",
                    maLoi = "LOI_CAU_HINH_AI"
                });
            case GeminiLoiLoai.KhongCoNoiDung:
                return Ok(new
                {
                    thanhCong = false,
                    loi = "Không đọc được mã container trong ảnh",
                    huongGiaiQuyet = "Vui lòng chụp lại, đảm bảo mã container rõ nét và đủ ánh sáng",
                    maLoi = "KHONG_DOC_DUOC"
                });
            default:
                return StatusCode(503, new
                {
                    thanhCong = false,
                    loi = "Hệ thống nhận diện ảnh đang tạm ngừng hoạt động",
                    huongGiaiQuyet = "Vui lòng thử lại sau ít phút. Nếu vẫn không được, báo cho quản lý",
                    maLoi = "HET_LUOT"
                });
        }
    }

    private static string MaLoiAi(GeminiLoiLoai loai) => loai switch
    {
        GeminiLoiLoai.CauHinh => "LOI_CAU_HINH_AI",
        GeminiLoiLoai.KhongCoNoiDung => "KHONG_DOC_DUOC",
        _ => "HET_LUOT"
    };

    private async Task<IActionResult> KetThucQuet(
        IActionResult ketQua,
        int driverId,
        Guid? maYeuCau,
        int kichThuocAnh,
        System.Diagnostics.Stopwatch dongHo,
        string maKetQua,
        string? maContainerDoc = null)
    {
        try
        {
            _db.ChangeTracker.Clear();
            _db.NhatKyQuets.Add(new NhatKyQuet
            {
                DriverId = driverId,
                MaYeuCau = maYeuCau,
                KetQua = maKetQua,
                MaContainerDoc = maContainerDoc is { Length: > 20 } ? maContainerDoc[..20] : maContainerDoc,
                DoTreMs = (int)dongHo.ElapsedMilliseconds,
                KichThuocAnhByte = kichThuocAnh
            });
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Không ghi được nhật ký quét. LoaiLoi={LoaiLoi} KetQua={KetQua} MaYeuCau={MaYeuCau} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
                ex.GetType().Name, maKetQua, maYeuCau, HttpContext.TraceIdentifier, dongHo.ElapsedMilliseconds);
        }

        return ketQua;
    }

    private IActionResult KetQuaDaLuu(ContainerRecord banGhi)
    {
        if (!banGhi.DaGhiSheet || banGhi.AnhPublicId is null)
        {
            var thieu = banGhi.DaGhiSheet ? "ảnh bằng chứng"
                : banGhi.AnhPublicId is null ? "ảnh bằng chứng và bảng lương" : "bảng lương";
            return Ok(new
            {
                thanhCong = true,
                maContainer = banGhi.MaContainer,
                checksumHopLe = banGhi.ChecksumHopLe,
                canhBao = $"Đã ghi nhận thành công, nhưng chưa đồng bộ {thieu}",
                huongGiaiQuyet = "Không cần chụp lại. Báo cho quản lý để kiểm tra bản ghi.",
                maLoi = banGhi.DaGhiSheet ? "LOI_LUU_ANH" : "LOI_GHI_SHEET"
            });
        }

        return Ok(new
        {
            thanhCong = true,
            maContainer = banGhi.MaContainer,
            checksumHopLe = banGhi.ChecksumHopLe
        });
    }

    [HttpGet("lich-su")]
    public async Task<IActionResult> LichSu()
    {
        int driverId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var danhSach = await _recordRepo.LayTheoTaiXeAsync(driverId);
        return Ok(danhSach);
    }
}
