using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace App_OCR;

public partial class TrangChuPage : ContentPage
{
    private readonly HttpClient _httpClient = new();
    private long _lanTai;
    private bool _dangDongBoOdo;
    private bool _manHinhNgang;
    private double _chieuRongDanhSach;
    private AppShell.PhienTaiXe? _phienHienThi;
    private const string ApiBaseUrl = ApiCauHinh.DiaChiApi;

    public TrangChuPage()
    {
        InitializeComponent();
        CvChuyen.SizeChanged += KhiDoiKichThuocDanhSach;
    }

    private void KhiDoiKichThuocDanhSach(object? sender, EventArgs e)
    {
        double rong = CvChuyen.Width;
        if (rong <= 0 || Math.Abs(rong - _chieuRongDanhSach) < 1) return;
        _chieuRongDanhSach = rong;
        if (CvChuyen.ItemsSource is not List<ChuyenHomNayItem> { Count: > 0 } ds) return;
        Dispatcher.Dispatch(() =>
        {
            if (ReferenceEquals(CvChuyen.ItemsSource, ds) && _chieuRongDanhSach == rong)
                CvChuyen.ItemsSource = ds.ToList();
        });
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (height <= 0 || KhungTrangChu is null) return;

        bool ngang = width >= 600 && width > height && height < 480;
        if (_manHinhNgang == ngang) return;
        _manHinhNgang = ngang;
        KhungTrangChu.Padding = new Thickness(20, ngang ? 6 : 16);
        KhungTrangChu.RowSpacing = ngang ? 2 : 8;
        KhungTrangChu.ColumnDefinitions[1].Width = ngang ? new GridLength(1.6, GridUnitType.Star) : new GridLength(0);
        KhungTrangChu.ColumnSpacing = ngang ? 16 : 0;
        KhungTrangChu.RowDefinitions[2].Height = ngang ? GridLength.Star : GridLength.Auto;
        foreach (var vung in new View[] { RvTrangChu, LoadingTrangChu })
        {
            Grid.SetColumn(vung, ngang ? 1 : 0);
            Grid.SetRow(vung, ngang ? 0 : 1);
            Grid.SetRowSpan(vung, ngang ? 3 : 1);
        }
        CapNhatVungChuyen();
    }

    private void CapNhatVungChuyen()
    {
        bool trong = CvChuyen.ItemsSource is List<ChuyenHomNayItem> { Count: 0 };
        KhungTrangChu.RowDefinitions[1].Height = _manHinhNgang ? new GridLength(0)
            : trong ? new GridLength(80) : GridLength.Star;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await TaiDuLieuAsync(hienSpinnerToanTrang: true);
    }

    private async void RvTrangChu_Refreshing(object sender, EventArgs e)
    {
        await TaiDuLieuAsync(hienSpinnerToanTrang: false);
    }

    private async Task TaiDuLieuAsync(bool hienSpinnerToanTrang)
    {
        if (Shell.Current is not AppShell shell) return;

        long lanTai = ++_lanTai;
        AppShell.PhienTaiXe? phien = null;
        if (!shell.LaPhienHienTai(_phienHienThi))
            XoaDuLieu();

        LoadingTrangChu.IsVisible = hienSpinnerToanTrang;
        LoadingTrangChu.IsRunning = hienSpinnerToanTrang;

        try
        {
            phien = await shell.LayPhienAsync();
            if (lanTai != _lanTai) return;
            if (phien is null || !shell.LaPhienHienTai(phien))
            {
                XoaDuLieu();
                return;
            }

            if (!ReferenceEquals(_phienHienThi, phien))
                XoaDuLieu();

            using var yeuCau = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/api/trangchu");
            yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", phien.Jwt);

            using var phanHoi = await _httpClient.SendAsync(yeuCau, phien.Huy);
            if (!shell.LaPhienHienTai(phien) || lanTai != _lanTai) return;

            if (phanHoi.StatusCode == HttpStatusCode.Unauthorized)
            {
                XoaDuLieu();
                await shell.DongPhienAsync(phien, this, biTuChoi: true);
            }
            else if (phanHoi.IsSuccessStatusCode)
            {
                var ketQua = await phanHoi.Content.ReadFromJsonAsync<TrangChuResponse>(phien.Huy);
                if (!shell.LaPhienHienTai(phien) || lanTai != _lanTai) return;

                _phienHienThi = phien;
                LblLoiChao.Text = $"Xin chào, {ketQua?.HoTen}";
                LblNgay.Text = DateTime.Now.ToString("dddd, dd/MM/yyyy",
                    System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));
                LblSoQuet.Text = (ketQua?.SoQuetHomNay ?? 0).ToString();
                LblTinChuaDoc.Text = (ketQua?.SoTinChuaDoc ?? 0).ToString();
                CvChuyen.ItemsSource = ketQua?.ChuyenHomNay ?? new List<ChuyenHomNayItem>();
                CapNhatVungChuyen();
                await DongBoOdoAsync(shell, phien);
            }
            else
            {
                await DisplayAlertAsync("Lỗi", $"Không tải được trang chủ: {phanHoi.StatusCode}", "OK");
            }
        }
        catch (Exception)
        {
            if (lanTai == _lanTai && (phien is null || shell.LaPhienHienTai(phien)))
                await DisplayAlertAsync("Không tải được trang chủ", "Vui lòng kiểm tra kết nối rồi thử lại.", "OK");
        }
        finally
        {
            if (lanTai == _lanTai && (phien is null || shell.LaPhienHienTai(phien)))
            {
                LoadingTrangChu.IsVisible = false;
                LoadingTrangChu.IsRunning = false;
                RvTrangChu.IsRefreshing = false;
            }
        }
    }

    private async Task DongBoOdoAsync(AppShell shell, AppShell.PhienTaiXe phien)
    {
        if (_dangDongBoOdo) return;
        _dangDongBoOdo = true;
        try
        {
            var ketQua = await OdoHelper.DongBoBanNhapAsync(phien);
            if (!shell.LaPhienHienTai(phien)) return;
            if (ketQua.HetPhien)
            {
                XoaDuLieu();
                await shell.DongPhienAsync(phien, this, biTuChoi: true);
            }
            else if (ketQua.ThanhCong)
            {
                await TaiDuLieuAsync(hienSpinnerToanTrang: false);
            }
        }
        finally
        {
            _dangDongBoOdo = false;
        }
    }

    private void XoaDuLieu()
    {
        _phienHienThi = null;
        LblLoiChao.Text = "Trang chủ";
        LblNgay.Text = "";
        LblSoQuet.Text = "0";
        LblTinChuaDoc.Text = "0";
        CvChuyen.ItemsSource = null;
        CapNhatVungChuyen();
    }


    private async void BtnChiDuong_Clicked(object sender, EventArgs e)
    {
        if (sender is not Button nut || nut.BindingContext is not ChuyenHomNayItem chuyen)
            return;

        try
        {
            var diemDen = Uri.EscapeDataString(chuyen.DiemDen ?? string.Empty);
            var diemDi = Uri.EscapeDataString(chuyen.DiemDi ?? string.Empty);
            var uri = new Uri($"https://www.google.com/maps/dir/?api=1&origin={diemDi}&destination={diemDen}");
            await Launcher.Default.OpenAsync(uri);
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Không mở được bản đồ", "Vui lòng kiểm tra đã cài Google Maps trên máy.", "OK");
        }
    }
    private async void BtnChiPhi_Clicked(object sender, EventArgs e)
    {
        await Navigation.PushAsync(new ChiPhiPage());
    }
    private async void BtnBatDau_Clicked(object sender, EventArgs e)
    {
        if (sender is not Button nut || nut.BindingContext is not ChuyenHomNayItem chuyen)
            return;

        var phien = _phienHienThi;
        if (Shell.Current is not AppShell shell || phien is null || !shell.LaPhienHienTai(phien)) return;

        nut.IsEnabled = false;

        try
        {
            var ketQua = await OdoHelper.ChupVaGuiAsync(this, phien, chuyen.PhanCongId, OdoHelper.MocBatDau);
            if (!shell.LaPhienHienTai(phien)) return;

            if (ketQua.HetPhien)
            {
                XoaDuLieu();
                await shell.DongPhienAsync(phien, this, biTuChoi: true);
            }
            else if (ketQua.ThanhCong)
            {
                await TaiDuLieuAsync(hienSpinnerToanTrang: false);
            }
            else if (ketQua.Loi is not null)
            {
                await DisplayAlertAsync("Chưa ghi nhận ODO", ketQua.Loi, "OK");
            }
        }
        finally
        {
            if (shell.LaPhienHienTai(phien)) nut.IsEnabled = true;
        }
    }

    private async void BtnHoanThanh_Clicked(object sender, EventArgs e)
    {
        if (sender is not Button nut || nut.BindingContext is not ChuyenHomNayItem chuyen) return;

        var phien = _phienHienThi;
        if (Shell.Current is not AppShell shell || phien is null || !shell.LaPhienHienTai(phien)) return;
        await Navigation.PushAsync(new KyNhanPage(chuyen.PhanCongId, chuyen.MaDon ?? string.Empty,
            chuyen.KhachHang ?? string.Empty, phien));
    }
}

public class TrangChuResponse
{
    public string? MaTaiXe { get; set; }
    public string? HoTen { get; set; }
    public string? Ngay { get; set; }
    public int SoQuetHomNay { get; set; }
    public int SoTinChuaDoc { get; set; }
    public List<ChuyenHomNayItem> ChuyenHomNay { get; set; } = new();
}

public class ChuyenHomNayItem
{
    public int PhanCongId { get; set; }
    public string? MaDon { get; set; }
    public string? KhachHang { get; set; }
    public string? LoaiHang { get; set; }
    public string? GhiChu { get; set; }
    public string? TenTuyen { get; set; }
    public string? DiemDi { get; set; }
    public string? DiemDen { get; set; }
    public double KhoangCachKm { get; set; }
    public string? TrangThai { get; set; }
    public DateTime? ThoiGianBatDau { get; set; }
    public DateTime? ThoiGianKetThuc { get; set; }

    public bool HienNutBatDau => TrangThai == "ChuaNhan";
    public bool HienNutHoanThanh => TrangThai == "DangChay";
    public bool CoGhiChu => !string.IsNullOrWhiteSpace(GhiChu);

    public string NhanTrangThai => TrangThai switch
    {
        "ChuaNhan" => "Chờ nhận",
        "DangChay" => "Đang chạy",
        _ => "Hoàn thành"
    };

    public Color MauTrangThai => TrangThai switch
    {
        "ChuaNhan" => Color.FromArgb("#E65100"),
        "DangChay" => Color.FromArgb("#1565C0"),
        _ => Color.FromArgb("#2E7D32")
    };

}
