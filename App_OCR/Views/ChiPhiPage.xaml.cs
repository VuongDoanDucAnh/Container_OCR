using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace App_OCR;

public partial class ChiPhiPage : ContentPage
{
    private readonly HttpClient _httpClient = new();
    private const string ApiBaseUrl = ApiCauHinh.DiaChiApi;
    private static readonly TimeSpan ThoiGianChoDocHoaDon = TimeSpan.FromSeconds(45);
    internal static readonly CultureInfo TiengViet = CultureInfo.GetCultureInfo("vi-VN");
    private readonly Dictionary<Entry, decimal> _tienDangHienThi = new();
    private CancellationTokenSource? _luotDocHoaDon;
    private bool _dangChonAnh;
    private bool _dangGuiChiPhi;
    private string? _ghiChuTuOcr;

    public ChiPhiPage()
    {
        InitializeComponent();
        VienONhap.AnGachChan(EdSoTien, EdGiaDau, EdSoLit, EdGhiChu);
#if ANDROID
        foreach (var oNhap in new[] { EdSoTien, EdGiaDau, EdSoLit })
        {
            oNhap.HandlerChanged += (_, _) =>
            {
                if (oNhap.Handler?.PlatformView is not Android.Widget.EditText oAndroid) return;
                oAndroid.KeyListener = Android.Text.Method.TextKeyListener.Instance;
                oAndroid.SetRawInputType(oNhap == EdSoLit
                    ? Android.Text.InputTypes.ClassNumber | Android.Text.InputTypes.NumberFlagDecimal
                    : Android.Text.InputTypes.ClassNumber);
            };
        }
#endif
        foreach (var oTien in new[] { EdSoTien, EdGiaDau })
        {
            oTien.Focused += (_, _) =>
            {
                if (_tienDangHienThi.Remove(oTien, out var giaTri) && oTien.Text == DinhDangTien(giaTri))
                    oTien.Text = giaTri.ToString(CultureInfo.InvariantCulture);
            };
            oTien.Unfocused += (_, _) =>
            {
                if (DocSo(oTien, out var giaTri))
                    HienTien(oTien, giaTri);
            };
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await TaiDanhSachAsync();
    }

    private async void RvChiPhi_Refreshing(object sender, EventArgs e)
    {
        await TaiDanhSachAsync();
        RvChiPhi.IsRefreshing = false;
    }

    private async Task TaiDanhSachAsync()
    {
        try
        {
            var token = await SecureStorage.Default.GetAsync("jwt_token");

            using var yeuCau = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/api/chiphi");
            yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var phanHoi = await _httpClient.SendAsync(yeuCau);
            if (phanHoi.IsSuccessStatusCode)
            {
                var ds = await phanHoi.Content.ReadFromJsonAsync<List<ChiPhiItem>>();
                CvChiPhi.ItemsSource = ds;
            }
        }
        catch (Exception)
        {
        }
    }

    private async void BtnQuetHoaDon_Clicked(object sender, EventArgs e)
    {
        if (_dangChonAnh || _dangGuiChiPhi) return;

        FileResult? anh = null;
        _dangChonAnh = true;
        CapNhatNutChiPhi();
        try
        {
            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            {
                using var huy = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    using var phanHoi = await _httpClient.GetAsync($"{ApiBaseUrl}/trang-thai/hoat-dong", huy.Token);
                    phanHoi.EnsureSuccessStatusCode();
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or WebException)
                {
                    LblKetQua.Text = "Chưa kết nối được máy chủ AoDA. Bạn có thể nhập tay chi phí.";
                    return;
                }

                if (Window is null) return;
            }

            string lua = await DisplayActionSheetAsync(
                "Ảnh hóa đơn nhiên liệu",
                "Hủy",
                null,
                "Chụp ảnh",
                "Chọn ảnh");

            if (lua == "Chụp ảnh")
            {
                if (!MediaPicker.Default.IsCaptureSupported)
                {
                    LblKetQua.Text = "Thiết bị không hỗ trợ chụp ảnh.";
                    return;
                }

                anh = await MediaPicker.Default.CapturePhotoAsync();
            }
            else if (lua == "Chọn ảnh")
            {
                anh = await MediaPicker.Default.PickPhotoAsync();
            }
        }
        catch (Exception)
        {
            LblKetQua.Text = "Không mở được ảnh hóa đơn. Chọn ảnh khác hoặc chụp lại.";
        }
        finally
        {
            _dangChonAnh = false;
            CapNhatNutChiPhi();
        }

        if (anh is null) return;

        await DocHoaDonAsync(anh);
    }

    private async Task DocHoaDonAsync(FileResult anh)
    {
        using var huy = new CancellationTokenSource(ThoiGianChoDocHoaDon);
        var luotCu = _luotDocHoaDon;
        _luotDocHoaDon = huy;
        luotCu?.Cancel();
        XoaSoLieuHoaDon();
        CapNhatNutChiPhi();
        LblKetQua.Text = "Đang đọc hóa đơn...";

        try
        {
            var token = await SecureStorage.Default.GetAsync("jwt_token");
            huy.Token.ThrowIfCancellationRequested();

            using var luongAnh = await anh.OpenReadAsync();
            huy.Token.ThrowIfCancellationRequested();
            using var noiDungAnh = new StreamContent(luongAnh);
            noiDungAnh.Headers.ContentType = new MediaTypeHeaderValue(
                string.IsNullOrWhiteSpace(anh.ContentType) ? "image/jpeg" : anh.ContentType);

            using var noiDungGui = new MultipartFormDataContent();
            noiDungGui.Add(
                noiDungAnh,
                "anh",
                string.IsNullOrWhiteSpace(anh.FileName) ? "hoadon.jpg" : anh.FileName);

            using var yeuCau = new HttpRequestMessage(HttpMethod.Post, $"{ApiBaseUrl}/api/chiphi/doc-hoa-don")
            {
                Content = noiDungGui
            };
            yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var phanHoi = await _httpClient.SendAsync(yeuCau, HttpCompletionOption.ResponseHeadersRead, huy.Token);
            if (!ReferenceEquals(_luotDocHoaDon, huy)) return;
            huy.Token.ThrowIfCancellationRequested();

            if (phanHoi.StatusCode == HttpStatusCode.Unauthorized)
            {
                LblKetQua.Text = "Phiên đã hết hạn. Đăng nhập lại.";
                return;
            }

            DocHoaDonPhanHoi? ketQua = null;
            try
            {
                ketQua = await phanHoi.Content.ReadFromJsonAsync<DocHoaDonPhanHoi>(cancellationToken: huy.Token);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
            }

            if (!ReferenceEquals(_luotDocHoaDon, huy)) return;
            huy.Token.ThrowIfCancellationRequested();

            if (ketQua is null)
            {
                LblKetQua.Text = "Chưa đọc được hóa đơn. Nhập tay chi phí.";
                return;
            }

            if (!phanHoi.IsSuccessStatusCode || !ketQua.ThanhCong || ketQua.MaLoi == "MAU_THUAN")
            {
                LblKetQua.Text = ketQua.HuongGiaiQuyet ?? ketQua.Loi ?? "Không đọc được hóa đơn. Nhập tay chi phí.";
                return;
            }

            DienFormTuHoaDon(ketQua);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_luotDocHoaDon, huy))
                LblKetQua.Text = "Đọc hóa đơn quá lâu. Thử lại hoặc nhập tay.";
        }
        catch (Exception)
        {
            if (ReferenceEquals(_luotDocHoaDon, huy))
                LblKetQua.Text = "Mất kết nối. Nhập tay chi phí.";
        }
        finally
        {
            if (ReferenceEquals(_luotDocHoaDon, huy))
            {
                _luotDocHoaDon = null;
                CapNhatNutChiPhi();
            }
        }
    }

    private void XoaSoLieuHoaDon()
    {
        _tienDangHienThi.Clear();
        EdSoLit.Text = string.Empty;
        EdGiaDau.Text = string.Empty;
        EdSoTien.Text = string.Empty;
        if (EdGhiChu.Text == _ghiChuTuOcr)
            EdGhiChu.Text = string.Empty;
        _ghiChuTuOcr = null;
    }

    private void CapNhatNutChiPhi()
    {
        BtnQuetHoaDon.IsEnabled = !_dangChonAnh && !_dangGuiChiPhi;
        BtnGuiChiPhi.IsEnabled = BtnQuetHoaDon.IsEnabled && _luotDocHoaDon is null;
    }

    private void DienFormTuHoaDon(DocHoaDonPhanHoi ketQua)
    {
        if (ketQua.SoLit.HasValue) EdSoLit.Text = DinhDangSo(ketQua.SoLit.Value);
        if (ketQua.DonGia.HasValue) HienTien(EdGiaDau, ketQua.DonGia.Value);
        if (ketQua.ThanhTien.HasValue) HienTien(EdSoTien, ketQua.ThanhTien.Value);

        if (string.IsNullOrWhiteSpace(EdGhiChu.Text))
        {
            var ghiChu = string.Join(
                " - ",
                new[] { ketQua.TenCuaHang, ketQua.LoaiNhienLieu }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (ghiChu.Length > 0)
            {
                _ghiChuTuOcr = ghiChu;
                EdGhiChu.Text = ghiChu;
            }
        }

        var canhBao = new List<string>();

        if (!ketQua.KhopSoLieu && !string.IsNullOrWhiteSpace(ketQua.CanhBao))
        {
            canhBao.Add(ketQua.CanhBao);
        }

        if (ketQua.TruongNghiNgo is { Count: > 0 })
        {
            canhBao.Add($"Cần kiểm tra kỹ: {string.Join(", ", ketQua.TruongNghiNgo.Select(TenTruongHienThi))}");
        }

        if (!ketQua.SoLit.HasValue || !ketQua.DonGia.HasValue || !ketQua.ThanhTien.HasValue)
        {
            canhBao.Add("Nhập các số liệu còn thiếu.");
        }

        LblKetQua.Text = canhBao.Count == 0
            ? "Kiểm tra số liệu trên hóa đơn trước khi gửi."
            : string.Join("\n", canhBao);
    }

    private static string DinhDangSo(decimal giaTri)
    {
        return giaTri.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string DinhDangTien(decimal giaTri) =>
        giaTri.ToString("#,0.############################", TiengViet);

    private void HienTien(Entry oTien, decimal giaTri)
    {
        if (oTien.IsFocused)
        {
            _tienDangHienThi.Remove(oTien);
            oTien.Text = giaTri.ToString(CultureInfo.InvariantCulture);
            return;
        }

        _tienDangHienThi[oTien] = giaTri;
        oTien.Text = DinhDangTien(giaTri);
    }

    private bool DocSo(Entry oNhap, out decimal giaTri)
    {
        if (_tienDangHienThi.TryGetValue(oNhap, out giaTri) && oNhap.Text == DinhDangTien(giaTri))
            return true;

        var soLit = oNhap == EdSoLit;
        var chuoi = oNhap.Text?.Trim() ?? string.Empty;
        if (soLit) chuoi = chuoi.Replace(',', '.');
        var kieu = soLit ? NumberStyles.AllowDecimalPoint : NumberStyles.None;
        return decimal.TryParse(chuoi, kieu, CultureInfo.InvariantCulture, out giaTri);
    }

    private static string TenTruongHienThi(string ten) => ten switch
    {
        "so_lit" => "số lít",
        "don_gia" => "đơn giá",
        "thanh_tien" => "thành tiền",
        "loai_nhien_lieu" => "loại nhiên liệu",
        "ngay_gio" => "ngày giờ",
        "ten_cua_hang" => "tên cửa hàng",
        _ => ten
    };

    private async void BtnGuiChiPhi_Clicked(object sender, EventArgs e)
    {
        if (_dangChonAnh || _dangGuiChiPhi || _luotDocHoaDon is not null) return;

        if (!DocSo(EdSoTien, out var soTien)
            || !DocSo(EdGiaDau, out var giaDau)
            || !DocSo(EdSoLit, out var soLit)
            || soTien <= 0 || giaDau <= 0 || soLit <= 0
            || soTien >= 1_000_000_000_000_000_000m || giaDau >= 1_000_000_000_000_000_000m
            || soTien != decimal.Truncate(soTien) || giaDau != decimal.Truncate(giaDau)
            || soLit >= 100_000_000m || soLit != decimal.Round(soLit, 2))
        {
            LblKetQua.Text = "Số tiền và đơn giá phải là số nguyên dương. Số lít phải lớn hơn 0 và có tối đa hai chữ số thập phân.";
            await VungNhapChiPhi.ScrollToAsync(LblKetQua, ScrollToPosition.MakeVisible, true);
            return;
        }

        _dangGuiChiPhi = true;
        CapNhatNutChiPhi();
        LblKetQua.Text = "";

        try
        {
            var tienTinh = giaDau * soLit;
            if (soTien != tienTinh && !await DisplayAlertAsync("Kiểm tra số tiền",
                $"{soLit.ToString("0.##", TiengViet)} lít × {DinhDangTien(giaDau)} đ/lít = {DinhDangTien(tienTinh)} đ. Bạn xác nhận đã trả {DinhDangTien(soTien)} đ?",
                "Gửi số thực trả", "Kiểm tra lại"))
                return;

            var token = await SecureStorage.Default.GetAsync("jwt_token");

            var noiDung = new
            {
                SoTien = soTien,
                GiaDau = giaDau,
                SoLit = soLit,
                GhiChu = EdGhiChu.Text
            };

            using var yeuCau = new HttpRequestMessage(HttpMethod.Post, $"{ApiBaseUrl}/api/chiphi")
            {
                Content = JsonContent.Create(noiDung)
            };
            yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var phanHoi = await _httpClient.SendAsync(yeuCau);

            if (phanHoi.IsSuccessStatusCode)
            {
                LblKetQua.Text = "Đã gửi. Chờ giải chi.";
                XoaSoLieuHoaDon();
                EdGhiChu.Text = string.Empty;
                await TaiDanhSachAsync();
            }
            else
            {
                LblKetQua.Text = "Chưa gửi được. Kiểm tra lại thông tin.";
            }
        }
        catch (Exception)
        {
            LblKetQua.Text = "Chưa xác định được kết quả gửi. Hãy làm mới danh sách chi phí trước khi gửi lại.";
        }
        finally
        {
            _dangGuiChiPhi = false;
            CapNhatNutChiPhi();
            if (!string.IsNullOrEmpty(LblKetQua.Text))
                await VungNhapChiPhi.ScrollToAsync(LblKetQua, ScrollToPosition.MakeVisible, true);
        }
    }
}

public class ChiPhiItem
{
    public int Id { get; set; }
    public decimal SoTien { get; set; }
    public decimal GiaDau { get; set; }
    public decimal SoLit { get; set; }
    public string? GhiChu { get; set; }
    public DateTime ThoiGianGui { get; set; }
    public bool DaGiaiChi { get; set; }

    public bool CoGhiChu => !string.IsNullOrWhiteSpace(GhiChu);
    public string SoTienHienThi => $"{SoTien.ToString("N0", ChiPhiPage.TiengViet)} đ";
    public string ChiTietHienThi => $"{SoLit.ToString("N2", ChiPhiPage.TiengViet)} lít × {GiaDau.ToString("N0", ChiPhiPage.TiengViet)} đ/lít";
    public string ThoiGianHienThi => ThoiGianGui.ToLocalTime().ToString("HH:mm dd/MM/yyyy");
    public string TrangThaiHienThi => DaGiaiChi ? "Đã giải chi" : "Chờ giải chi";
    public Color MauTrangThai => DaGiaiChi ? Color.FromArgb("#2E7D32") : Color.FromArgb("#E65100");
}

public class DocHoaDonPhanHoi
{
    public bool ThanhCong { get; set; }
    public string? Loi { get; set; }
    public string? HuongGiaiQuyet { get; set; }
    public string? MaLoi { get; set; }
    public decimal? SoLit { get; set; }
    public decimal? DonGia { get; set; }
    public decimal? ThanhTien { get; set; }
    public string? LoaiNhienLieu { get; set; }
    public string? TenCuaHang { get; set; }
    public bool KhopSoLieu { get; set; }
    public string? CanhBao { get; set; }
    public List<string> TruongNghiNgo { get; set; } = new();
}
