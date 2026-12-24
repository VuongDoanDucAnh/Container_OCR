using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace App_OCR;

public partial class ScanPage : ContentPage
{
    private const string ApiBaseUrl = ApiCauHinh.DiaChiApi;
    private readonly HttpClient _httpClient = new();
    private readonly HangDoiAnh _hangDoi = new();
    private readonly DongBoAnh _dongBo;
    private readonly List<LoaiHinhChuyenItem> _dsLoaiHinh = new();
    private readonly Button _nutXemXacNhan = new() { Text = "Xem ảnh chờ xác nhận", IsVisible = false };
    private readonly VerticalStackLayout _khungXacNhan = new() { Spacing = 8, IsVisible = false };
    private readonly Label _lblUngVien = new();
    private readonly Entry _oMaContainer = new() { Placeholder = "Nhập 11 ký tự trên ảnh", MaxLength = 11 };
    private readonly Button _nutXacNhan = new() { Text = "Xác nhận và lưu" };
    private readonly Button _nutDeSau = new() { Text = "Để sau" };

    private byte[]? _duLieuAnh;
    private DateTime _thoiGianChupUtc;
    private AnhChoGui? _anhChoGui;
    private bool _dangGui;
    private string _maTaiXeHienTai = string.Empty;
    private string? _maYeuCauDangXacNhan;
    private int _soChoXacNhan;

    public ScanPage()
    {
        InitializeComponent();
        VienONhap.AnGachChan(PkLoaiHinh, EdDiaDiem, _oMaContainer);
        _dongBo = new DongBoAnh(_hangDoi, _httpClient, ApiBaseUrl);
        TaoKhungXacNhan();
    }

    private void TaoKhungXacNhan()
    {
        var tieuDe = new Label { Text = "Kiểm tra mã container" };
        tieuDe.SetDynamicResource(StyleProperty, "Title");
        SemanticProperties.SetHint(_oMaContainer, "Mã container để đối chiếu với ảnh gốc");
        _nutXemXacNhan.SetDynamicResource(StyleProperty, "SecondaryAction");
        _nutDeSau.SetDynamicResource(StyleProperty, "SecondaryAction");
        _nutXemXacNhan.Clicked += XemAnhChoXacNhan_Clicked;
        _nutXacNhan.Clicked += XacNhanContainer_Clicked;
        _nutDeSau.Clicked += (_, _) => DatLaiForm();
        _khungXacNhan.Add(tieuDe);
        _khungXacNhan.Add(_lblUngVien);
        _oMaContainer.BackgroundColor = Colors.White;
        _oMaContainer.TextColor = Color.FromArgb("#1B1F23");
        _oMaContainer.PlaceholderColor = Color.FromArgb("#5B6168");
        var vienMa = new Border
        {
            Content = _oMaContainer,
            Stroke = Color.FromArgb("#7D858E"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            BackgroundColor = Colors.White,
            Padding = new Thickness(8, 0),
            MinimumHeightRequest = 48
        };
        _oMaContainer.Focused += (_, _) =>
        {
            vienMa.Stroke = Color.FromArgb("#1D4E89");
            vienMa.StrokeThickness = 2;
        };
        _oMaContainer.Unfocused += (_, _) =>
        {
            vienMa.Stroke = Color.FromArgb("#7D858E");
            vienMa.StrokeThickness = 1;
        };
        _khungXacNhan.Add(vienMa);
        _khungXacNhan.Add(_nutXacNhan);
        _khungXacNhan.Add(_nutDeSau);
        if (Content is ScrollView { Content: VerticalStackLayout noiDung })
        {
            noiDung.Children.Insert(noiDung.Children.Count - 1, _khungXacNhan);
            noiDung.Children.Insert(noiDung.Children.Count - 1, _nutXemXacNhan);
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        DongBoAnh.DaDongBoNen += KhiDongBoXong;
        var taiXeTruoc = _maTaiXeHienTai;
        await LayMaTaiXeHienTaiAsync();
        if (taiXeTruoc != _maTaiXeHienTai)
        {
            _soChoXacNhan = 0;
            BrdChoGui.IsVisible = false;
            DatLaiForm();
        }
        await TaiLoaiHinhChuyenAsync();
        await CapNhatSoChoGuiAsync();

        if (!string.IsNullOrEmpty(_maTaiXeHienTai))
        {
            await _dongBo.DongBoTatCaAsync(_maTaiXeHienTai, tuDong: true);
            await CapNhatSoChoGuiAsync();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        DongBoAnh.DaDongBoNen -= KhiDongBoXong;
    }

    private void KhiDongBoXong(string maTaiXe)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (maTaiXe == _maTaiXeHienTai && !_dangGui) await CapNhatSoChoGuiAsync();
        });
    }

    private async Task LayMaTaiXeHienTaiAsync()
    {
        _maTaiXeHienTai = await SecureStorage.Default.GetAsync("ma_tai_xe") ?? string.Empty;
    }

    private async Task CapNhatSoChoGuiAsync()
    {
        if (string.IsNullOrEmpty(_maTaiXeHienTai)) return;

        var maTaiXe = _maTaiXeHienTai;
        var soChoGui = await _hangDoi.DemChoGuiAsync(maTaiXe);
        var dsChoXacNhan = await _hangDoi.LayChoXacNhanAsync(maTaiXe);
        if (maTaiXe != _maTaiXeHienTai) return;
        _soChoXacNhan = dsChoXacNhan.Count;
        _nutXemXacNhan.IsVisible = _soChoXacNhan > 0 && !_khungXacNhan.IsVisible;
        _nutXemXacNhan.Text = $"Xem ảnh chờ xác nhận ({_soChoXacNhan})";
        LblSoChoGui.Text = $"Chờ gửi: {soChoGui}";
        BrdChoGui.IsVisible = soChoGui > 0;

        if (_anhChoGui is not { } anh) return;
        var muc = await _hangDoi.TimAsync(anh.Id);
        if (_anhChoGui != anh || maTaiXe != _maTaiXeHienTai) return;
        if (muc is null)
        {
            DatLaiForm();
            return;
        }
        if (muc.TrangThai == TrangThaiAnh.ChoXacNhan)
        {
            await MoAnhXacNhanAsync(muc);
            return;
        }
        _anhChoGui = muc;
        BtnGuiAnh.IsVisible = muc.TrangThai == TrangThaiAnh.ChoGui;
        BtnGuiAnh.Text = "Gửi lại";
        if (!_dangGui && muc.LoiCuoi is not null) LblKetQua.Text = muc.LoiCuoi;
    }

    private async Task TaiLoaiHinhChuyenAsync()
    {
        try
        {
            var token = await SecureStorage.Default.GetAsync("jwt_token");
            using var yeuCau = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/api/loaihinhchuyen");
            yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var phanHoi = await _httpClient.SendAsync(yeuCau);
            if (!phanHoi.IsSuccessStatusCode) return;

            var ds = await phanHoi.Content.ReadFromJsonAsync<List<LoaiHinhChuyenItem>>();
            if (ds is null) return;

            _dsLoaiHinh.Clear();
            _dsLoaiHinh.AddRange(ds);
            PkLoaiHinh.ItemsSource = _dsLoaiHinh.Select(x => x.Ten).ToList();
        }
        catch (Exception)
        {
        }
    }

    private async void BtnChupAnh_Clicked(object sender, EventArgs e)
    {
        if (!MediaPicker.Default.IsCaptureSupported)
        {
            LblKetQua.Text = "Thiết bị không hỗ trợ camera.";
            return;
        }

        var ketQua = await MediaPicker.Default.CapturePhotoAsync();
        await XuLyChonAnh(ketQua);
    }

    private async void BtnChonThuVien_Clicked(object sender, EventArgs e)
    {
        var ketQua = await MediaPicker.Default.PickPhotoAsync();
        await XuLyChonAnh(ketQua);
    }

    private async Task XuLyChonAnh(FileResult? ketQua)
    {
        if (ketQua is null || _dangGui) return;
        byte[] anh;
        try
        {
            using var luongGoc = await ketQua.OpenReadAsync();
            using var boNho = new MemoryStream();
            await luongGoc.CopyToAsync(boNho);
            anh = boNho.ToArray();
            if (anh.Length == 0) throw new IOException();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LblKetQua.Text = "Không mở được ảnh. Chọn ảnh khác hoặc chụp lại.";
            return;
        }

        AnKhungXacNhan();
        _anhChoGui = null;
        _thoiGianChupUtc = DateTime.UtcNow;
        _duLieuAnh = anh;
        ImgPreview.Source = ImageSource.FromStream(() => new MemoryStream(anh));
        VslChoAnh.IsVisible = false;
        BtnChupLai.IsVisible = true;
        BtnGuiAnh.Text = "Gửi ảnh";
        BtnGuiAnh.IsVisible = true;
        PkLoaiHinh.IsEnabled = EdDiaDiem.IsEnabled = true;
        LblKetQua.Text = "";
        await TrangQuet.ScrollToAsync(BtnGuiAnh, ScrollToPosition.MakeVisible, true);
    }

    private async Task<(double? ViDo, double? KinhDo)> LayToaDoHienTaiAsync()
    {
        try
        {
            var trangThaiQuyen = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (trangThaiQuyen != PermissionStatus.Granted)
            {
                trangThaiQuyen = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            }

            if (trangThaiQuyen != PermissionStatus.Granted)
            {
                return (null, null);
            }

            var yeuCauViTri = new GeolocationRequest(GeolocationAccuracy.Medium, TimeSpan.FromSeconds(5));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var viTri = await Geolocation.Default.GetLocationAsync(yeuCauViTri, cts.Token);

            if (viTri is null)
            {
                viTri = await Geolocation.Default.GetLastKnownLocationAsync();
            }

            if (viTri is not null)
            {
                return (viTri.Latitude, viTri.Longitude);
            }
        }
        catch (Exception)
        {
        }

        return (null, null);
    }

    private async void BtnGuiAnh_Clicked(object? sender, EventArgs e)
    {
        if (_dangGui || _duLieuAnh is not { Length: > 0 } anh || _khungXacNhan.IsVisible) return;
        DatTrangThaiGui(true);
        var maTaiXe = _maTaiXeHienTai;
        try
        {
            if (string.IsNullOrEmpty(maTaiXe) || await SecureStorage.Default.GetAsync("ma_tai_xe") != maTaiXe)
            {
                LblKetQua.Text = "Đăng nhập lại để gửi ảnh.";
                return;
            }
            var muc = _anhChoGui;
            using var luongMoi = muc is null ? new MemoryStream(anh) : null;
            if (muc is null)
            {
                LblKetQua.Text = "Đang chuẩn bị ảnh…";
                var viTri = await LayToaDoHienTaiAsync();
                if (_duLieuAnh != anh || _maTaiXeHienTai != maTaiXe) return;
                var viTriChon = PkLoaiHinh.SelectedIndex;
                muc = new AnhChoGui
                {
                    MaTaiXe = maTaiXe,
                    ThoiGianChupUtc = _thoiGianChupUtc,
                    ViDo = viTri.ViDo,
                    KinhDo = viTri.KinhDo,
                    LoaiHinhChuyenId = viTriChon >= 0 && viTriChon < _dsLoaiHinh.Count ? _dsLoaiHinh[viTriChon].Id : null,
                    DiaDiem = string.IsNullOrWhiteSpace(EdDiaDiem.Text) ? null : EdDiaDiem.Text.Trim()
                };
            }
            LblKetQua.Text = "Đang gửi ảnh...";
            var ketQua = await _dongBo.GuiMotAnhAsync(muc, luongMoi);
            if (_duLieuAnh != anh || _maTaiXeHienTai != maTaiXe) return;
            _anhChoGui = muc;
            await CapNhatSoChoGuiAsync();
            if (ketQua.Loai == LoaiKetQuaGui.ThanhCong)
            {
                LblKetQua.Text = ketQua.ThongBao ?? $"Đã ghi nhận container {ketQua.MaContainer}.";
                await Shell.Current.GoToAsync("//lichsu");
            }
            else if (ketQua.Loai != LoaiKetQuaGui.CanXacNhan && !_khungXacNhan.IsVisible)
            {
                LblKetQua.Text = ketQua.ThongBao ?? "Ảnh đã lưu trên máy. Bạn có thể gửi lại sau.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SQLite.SQLiteException)
        {
            LblKetQua.Text = "Không thể xử lý ảnh trên máy. Kiểm tra dung lượng trống rồi thử lại.";
        }
        finally
        {
            DatTrangThaiGui(false);
        }
    }

    private async void XemAnhChoXacNhan_Clicked(object? sender, EventArgs e)
    {
        var ds = await _hangDoi.LayChoXacNhanAsync(_maTaiXeHienTai);
        if (ds.Count == 0)
        {
            await CapNhatSoChoGuiAsync();
            return;
        }

        if (ds.Count == 1)
        {
            await MoAnhXacNhanAsync(ds[0]);
            return;
        }

        var luaChon = ds.Select((muc, i) =>
            $"Ảnh {i + 1} · {DateTime.SpecifyKind(muc.ThoiGianChupUtc, DateTimeKind.Utc).ToLocalTime():HH:mm dd/MM}").ToArray();
        var chon = await DisplayActionSheetAsync("Chọn ảnh cần xác nhận", "Đóng", null, luaChon);
        int viTri = Array.IndexOf(luaChon, chon);
        if (viTri >= 0) await MoAnhXacNhanAsync(ds[viTri]);
    }

    private async Task MoAnhXacNhanAsync(AnhChoGui muc)
    {
        byte[] anh;
        try
        {
            anh = await File.ReadAllBytesAsync(muc.DuongDanAnh);
        }
        catch (IOException)
        {
            LblKetQua.Text = "Không tìm thấy ảnh gốc trên thiết bị. Hãy báo quản lý để kiểm tra.";
            return;
        }

        if (muc.MaTaiXe != _maTaiXeHienTai) return;
        _maYeuCauDangXacNhan = muc.Id;
        _anhChoGui = null;
        _duLieuAnh = null;
        BtnGuiAnh.IsVisible = false;
        PkLoaiHinh.IsEnabled = EdDiaDiem.IsEnabled = false;
        ImgPreview.Source = ImageSource.FromStream(() => new MemoryStream(anh));
        VslChoAnh.IsVisible = false;
        BtnChupLai.IsVisible = true;
        var ungVien = muc.UngVienContainer?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        _lblUngVien.Text = ungVien switch
        {
            [var ma] when System.Text.RegularExpressions.Regex.IsMatch(ma, @"\A[A-Z]{3}[UJZ][0-9]{7}\z") =>
                $"Mã đọc được là: {ma}. Nếu phát hiện chưa trùng khớp, vui lòng sửa lại.",
            [] or [_] => "Đối chiếu ảnh gốc rồi nhập mã container.",
            _ => $"Mã gợi ý {string.Join(" · ", ungVien)}. Hãy đối chiếu với ảnh gốc."
        };
        _oMaContainer.Text = muc.MaContainerNhap ?? (ungVien.Length == 1 ? ungVien[0] : string.Empty);
        _khungXacNhan.IsVisible = true;
        _nutXemXacNhan.IsVisible = false;
        LblKetQua.Text = "Ảnh đang chờ xác nhận.";
        await TrangQuet.ScrollToAsync(_nutXacNhan, ScrollToPosition.MakeVisible, true);
    }

    private async void XacNhanContainer_Clicked(object? sender, EventArgs e)
    {
        if (_dangGui || _maYeuCauDangXacNhan is not { } id) return;
        var ma = _oMaContainer.Text?.Trim().Replace(" ", "").ToUpperInvariant();
        if (ma is not { Length: 11 })
        {
            LblKetQua.Text = "Hãy nhập đủ 11 ký tự trên ảnh gốc.";
            return;
        }

        DatTrangThaiGui(dangGui: true);
        LblKetQua.Text = "Đang gửi xác nhận...";
        try
        {
            var ketQua = await _dongBo.GuiXacNhanAsync(id, _maTaiXeHienTai, ma);
            if (ketQua.Loai == LoaiKetQuaGui.ThanhCong)
            {
                DatLaiForm();
                LblKetQua.Text = ketQua.ThongBao ?? $"Đã ghi nhận container {ketQua.MaContainer}.";
            }
            else
            {
                LblKetQua.Text = ketQua.ThongBao ?? "Chưa gửi được xác nhận. Bạn có thể thử lại sau.";
            }
            await CapNhatSoChoGuiAsync();
        }
        finally
        {
            DatTrangThaiGui(dangGui: false);
        }
    }

    private async void BtnDongBoNgay_Clicked(object sender, EventArgs e)
    {
        if (_dangGui) return;
        if (string.IsNullOrEmpty(_maTaiXeHienTai))
        {
            await LayMaTaiXeHienTaiAsync();
            if (string.IsNullOrEmpty(_maTaiXeHienTai))
            {
                await DisplayAlertAsync("Chưa xác thực", "Đăng nhập lại để đồng bộ ảnh.", "OK");
                return;
            }
        }

        DatTrangThaiGui(true);
        LblKetQua.Text = "Đang đồng bộ ảnh...";

        try
        {
            var tongKet = await _dongBo.DongBoTatCaAsync(_maTaiXeHienTai, tuDong: false);
            await CapNhatSoChoGuiAsync();

            if (tongKet.BoQua)
            {
                LblKetQua.Text = "Đang gửi ảnh. Chờ một lát.";
                return;
            }

            if (tongKet.HetPhien)
            {
                LblKetQua.Text = "Phiên đã hết hạn. Đăng nhập lại.";
                return;
            }

            if (!_khungXacNhan.IsVisible)
                LblKetQua.Text = tongKet.ThongBao ?? $"Đã gửi: {tongKet.DaGui} | Chờ xác nhận: {_soChoXacNhan} | Cần xử lý: {tongKet.CanXuLy} | Còn chờ: {tongKet.ConCho}";

            var dsLoi = await _hangDoi.LayAnhLoiAsync(_maTaiXeHienTai);
            if (dsLoi.Count > 0)
            {
                bool muonXoa = await DisplayAlertAsync(
                    "Ảnh cần xử lý",
                    $"Có {dsLoi.Count} ảnh bị lỗi không thể gửi (mờ hoặc trùng). Bạn có muốn xoá bỏ các ảnh lỗi này?",
                    "Xoá ảnh lỗi",
                    "Giữ lại");

                if (muonXoa)
                {
                    await _hangDoi.XoaAnhLoiAsync(_maTaiXeHienTai);
                    await CapNhatSoChoGuiAsync();
                }
            }
        }
        finally
        {
            DatTrangThaiGui(false);
        }
    }

    private void BtnChupLai_Clicked(object sender, EventArgs e)
    {
        DatLaiForm();
    }

    private void DatLaiForm()
    {
        AnKhungXacNhan();
        _anhChoGui = null;
        _duLieuAnh = null;
        BtnGuiAnh.IsVisible = false;
        PkLoaiHinh.IsEnabled = EdDiaDiem.IsEnabled = !_dangGui;
        ImgPreview.Source = null;
        VslChoAnh.IsVisible = true;
        BtnChupLai.IsVisible = false;
        LblKetQua.Text = "";
        PkLoaiHinh.SelectedIndex = -1;
        EdDiaDiem.Text = string.Empty;
    }

    private void AnKhungXacNhan()
    {
        _maYeuCauDangXacNhan = null;
        _khungXacNhan.IsVisible = false;
        _nutXemXacNhan.IsVisible = _soChoXacNhan > 0;
    }

    private void DatTrangThaiGui(bool dangGui)
    {
        _dangGui = dangGui;
        BtnGuiAnh.IsEnabled = !dangGui;
        PkLoaiHinh.IsEnabled = EdDiaDiem.IsEnabled = !dangGui && _anhChoGui is null && !_khungXacNhan.IsVisible;
        BtnChupAnh.IsEnabled = !dangGui;
        BtnChonThuVien.IsEnabled = !dangGui;
        BtnChupLai.IsEnabled = !dangGui;
        BtnDongBoNgay.IsEnabled = !dangGui;
        _nutXemXacNhan.IsEnabled = !dangGui;
        _nutXacNhan.IsEnabled = !dangGui;
        _nutDeSau.IsEnabled = !dangGui;
        _oMaContainer.IsEnabled = !dangGui;
        LoadingScan.IsVisible = dangGui;
        LoadingScan.IsRunning = dangGui;
    }
}

public class LoaiHinhChuyenItem
{
    public int Id { get; set; }
    public string? Ten { get; set; }
}
