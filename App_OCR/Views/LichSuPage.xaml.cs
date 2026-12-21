using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace App_OCR;

public partial class LichSuPage : ContentPage
{
    private readonly HttpClient _httpClient = new();
    private const string ApiBaseUrl = ApiCauHinh.DiaChiApi;
    private AppShell.PhienTaiXe? _phienHienThi;

    public LichSuPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await TaiDuLieuAsync(hienSpinnerToanTrang: true);
    }

    private async void RvLichSu_Refreshing(object sender, EventArgs e)
    {
        await TaiDuLieuAsync(hienSpinnerToanTrang: false);
        RvLichSu.IsRefreshing = false;
    }

    private async Task TaiDuLieuAsync(bool hienSpinnerToanTrang)
    {
        if (Shell.Current is not AppShell shell) return;
        if (!shell.LaPhienHienTai(_phienHienThi))
        {
            CvLichSu.ItemsSource = null;
            LblTrangThai.IsVisible = false;
            _phienHienThi = null;
        }
        AppShell.PhienTaiXe? phien = null;
        if (hienSpinnerToanTrang)
        {
            LoadingLichSu.IsVisible = true;
            LoadingLichSu.IsRunning = true;
        }

        try
        {
            phien = await shell.LayPhienAsync();
            if (phien is null || !shell.LaPhienHienTai(phien)) return;
            if (phien != _phienHienThi) CvLichSu.ItemsSource = null;
            _phienHienThi = phien;

            using var yeuCau = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/api/container/lich-su");
            yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", phien.Jwt);

            using var phanHoi = await _httpClient.SendAsync(yeuCau, phien.Huy);
            if (!shell.LaPhienHienTai(phien)) return;

            if (phanHoi.IsSuccessStatusCode)
            {
                var danhSach = await phanHoi.Content.ReadFromJsonAsync<List<LichSuItem>>(phien.Huy);
                if (!shell.LaPhienHienTai(phien)) return;
                CvLichSu.ItemsSource = danhSach;
                LblTrangThai.Text = "Chưa có lượt quét";
                LblTrangThai.IsVisible = danhSach is not { Count: > 0 };
            }
            else
            {
                LblTrangThai.Text = phanHoi.StatusCode == System.Net.HttpStatusCode.Unauthorized
                    ? "Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại."
                    : "Chưa cập nhật được lịch sử. Kéo xuống để thử lại.";
                LblTrangThai.IsVisible = true;
            }
        }
        catch (Exception)
        {
            if (phien is not null && !shell.LaPhienHienTai(phien)) return;
            LblTrangThai.Text = "Chưa cập nhật được lịch sử. Kiểm tra kết nối rồi kéo xuống để thử lại.";
            LblTrangThai.IsVisible = true;
        }
        finally
        {
            LoadingLichSu.IsVisible = false;
            LoadingLichSu.IsRunning = false;
        }
    }
}

public class LichSuItem
{
    public string? MaContainer { get; set; }
    public bool ChecksumHopLe { get; set; }
    public DateTime? ThoiGianQuet { get; set; }
    public DateTimeOffset? GioQuetVietNam => ThoiGianQuet is DateTime gio
        ? new DateTimeOffset(gio.Kind == DateTimeKind.Local ? gio.ToUniversalTime() : DateTime.SpecifyKind(gio, DateTimeKind.Utc))
            .ToOffset(TimeSpan.FromHours(7))
        : null;
}
