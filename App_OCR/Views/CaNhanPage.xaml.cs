using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace App_OCR;

public partial class CaNhanPage : ContentPage
{
    private readonly HttpClient _httpClient = new();
    private AppShell.PhienTaiXe? _phienHienThi;
    private const string ApiBaseUrl = ApiCauHinh.DiaChiApi;

    public CaNhanPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await TaiThongTinAsync();
    }

    private async Task TaiThongTinAsync()
    {
        if (Shell.Current is not AppShell shell) return;

        AppShell.PhienTaiXe? phien = null;
        if (!shell.LaPhienHienTai(_phienHienThi))
            XoaThongTin();

        LoadingCaNhan.IsVisible = true;
        LoadingCaNhan.IsRunning = true;

        try
        {
            phien = await shell.LayPhienAsync();
            if (phien is null || !shell.LaPhienHienTai(phien))
            {
                XoaThongTin();
                return;
            }

            using var yeuCau = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/api/auth/me");
            using var phanHoi = await GuiTheoPhienAsync(yeuCau, shell, phien);
            if (phanHoi is null || !shell.LaPhienHienTai(phien)) return;

            if (phanHoi.IsSuccessStatusCode)
            {
                var thongTin = await phanHoi.Content.ReadFromJsonAsync<ThongTinTaiXe>(phien.Huy);
                if (!shell.LaPhienHienTai(phien)) return;

                _phienHienThi = phien;
                LblMaTaiXe.Text = $"Mã tài xế: {thongTin?.MaTaiXe}";
                LblTenHienThi.Text = string.IsNullOrWhiteSpace(thongTin?.HoTen) ? "Tài xế" : thongTin.HoTen;
                LblChuCaiDau.Text = string.IsNullOrWhiteSpace(thongTin?.HoTen)
                    ? "TX"
                    : thongTin.HoTen.Trim()[..1].ToUpperInvariant();
                EntryHoTen.Text = thongTin?.HoTen;
                EntrySoDienThoai.Text = thongTin?.SoDienThoai;
            }
            else
            {
                LblKetQuaThongTin.TextColor = Colors.Red;
                LblKetQuaThongTin.Text = $"Không tải được thông tin: {phanHoi.StatusCode}";
            }
        }
        catch (Exception)
        {
            if (phien is null || shell.LaPhienHienTai(phien))
            {
                LblKetQuaThongTin.TextColor = Colors.Red;
                LblKetQuaThongTin.Text = "Chưa tải được thông tin. Vui lòng kiểm tra kết nối rồi thử lại.";
            }
        }
        finally
        {
            if (phien is null || shell.LaPhienHienTai(phien))
            {
                LoadingCaNhan.IsVisible = false;
                LoadingCaNhan.IsRunning = false;
            }
        }
    }

    private async void BtnLuuThongTin_Clicked(object sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EntryHoTen.Text))
        {
            LblKetQuaThongTin.TextColor = Colors.Red;
            LblKetQuaThongTin.Text = "Họ tên không được để trống";
            return;
        }

        var phien = _phienHienThi;
        if (Shell.Current is not AppShell shell || phien is null || !shell.LaPhienHienTai(phien)) return;

        BtnLuuThongTin.IsEnabled = false;
        LblKetQuaThongTin.Text = "";

        try
        {
            var capNhatData = new
            {
                HoTen = EntryHoTen.Text,
                SoDienThoai = EntrySoDienThoai.Text
            };

            using var yeuCau = new HttpRequestMessage(HttpMethod.Put, $"{ApiBaseUrl}/api/auth/thong-tin")
            {
                Content = JsonContent.Create(capNhatData)
            };
            using var phanHoi = await GuiTheoPhienAsync(yeuCau, shell, phien);
            if (phanHoi is null || !shell.LaPhienHienTai(phien)) return;

            if (phanHoi.IsSuccessStatusCode)
            {
                LblKetQuaThongTin.TextColor = Colors.Green;
                LblKetQuaThongTin.Text = "Cập nhật thành công";
            }
            else
            {
                LblKetQuaThongTin.TextColor = Colors.Red;
                LblKetQuaThongTin.Text = $"Cập nhật thất bại: {phanHoi.StatusCode}";
            }
        }
        catch (Exception)
        {
            if (shell.LaPhienHienTai(phien))
            {
                LblKetQuaThongTin.TextColor = Colors.Red;
                LblKetQuaThongTin.Text = "Chưa thực hiện được. Vui lòng kiểm tra kết nối rồi thử lại.";
            }
        }
        finally
        {
            if (shell.LaPhienHienTai(phien)) BtnLuuThongTin.IsEnabled = true;
        }
    }

    private async void BtnDoiMatKhau_Clicked(object sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EntryMatKhauCu.Text) || string.IsNullOrWhiteSpace(EntryMatKhauMoi.Text))
        {
            LblKetQuaMatKhau.TextColor = Colors.Red;
            LblKetQuaMatKhau.Text = "Vui lòng nhập đầy đủ mật khẩu cũ và mới";
            return;
        }

        var phien = _phienHienThi;
        if (Shell.Current is not AppShell shell || phien is null || !shell.LaPhienHienTai(phien)) return;

        BtnDoiMatKhau.IsEnabled = false;
        LblKetQuaMatKhau.Text = "";

        try
        {
            var doiMatKhauData = new
            {
                MatKhauCu = EntryMatKhauCu.Text,
                MatKhauMoi = EntryMatKhauMoi.Text
            };

            using var yeuCau = new HttpRequestMessage(HttpMethod.Put, $"{ApiBaseUrl}/api/auth/doi-mat-khau")
            {
                Content = JsonContent.Create(doiMatKhauData)
            };
            using var phanHoi = await GuiTheoPhienAsync(yeuCau, shell, phien);
            if (phanHoi is null || !shell.LaPhienHienTai(phien)) return;

            if (phanHoi.IsSuccessStatusCode)
            {
                LblKetQuaMatKhau.TextColor = Colors.Green;
                LblKetQuaMatKhau.Text = "Đổi mật khẩu thành công";
                EntryMatKhauCu.Text = "";
                EntryMatKhauMoi.Text = "";
            }
            else
            {
                var loiJson = await phanHoi.Content.ReadFromJsonAsync<LoiDoiMatKhau>(phien.Huy);
                if (!shell.LaPhienHienTai(phien)) return;

                LblKetQuaMatKhau.TextColor = Colors.Red;
                LblKetQuaMatKhau.Text = loiJson?.Loi ?? $"Đổi mật khẩu thất bại: {phanHoi.StatusCode}";
            }
        }
        catch (Exception)
        {
            if (shell.LaPhienHienTai(phien))
            {
                LblKetQuaMatKhau.TextColor = Colors.Red;
                LblKetQuaMatKhau.Text = "Chưa thực hiện được. Vui lòng kiểm tra kết nối rồi thử lại.";
            }
        }
        finally
        {
            if (shell.LaPhienHienTai(phien)) BtnDoiMatKhau.IsEnabled = true;
        }
    }

    private async void BtnDangXuat_Clicked(object sender, EventArgs e)
    {
        if (Shell.Current is not AppShell shell) return;

        try
        {
            var phien = await shell.LayPhienAsync();
            if (phien is null || !shell.LaPhienHienTai(phien))
            {
                XoaThongTin();
                return;
            }

            bool xacNhan = await DisplayAlertAsync("Đăng xuất", "Bạn có chắc muốn đăng xuất không?", "Có", "Không");
            if (!xacNhan || !shell.LaPhienHienTai(phien)) return;

            XoaThongTin();
            await shell.DongPhienAsync(phien, this, biTuChoi: false);
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Chưa hoàn tất đăng xuất", "Vui lòng thử lại hoặc mở lại ứng dụng.", "OK");
        }
    }

    private async Task<HttpResponseMessage?> GuiTheoPhienAsync(HttpRequestMessage yeuCau, AppShell shell,
        AppShell.PhienTaiXe phien)
    {
        yeuCau.Headers.Authorization = new AuthenticationHeaderValue("Bearer", phien.Jwt);
        var phanHoi = await _httpClient.SendAsync(yeuCau, phien.Huy);
        if (shell.LaPhienHienTai(phien) && phanHoi.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.NotFound))
            return phanHoi;

        phanHoi.Dispose();
        if (shell.LaPhienHienTai(phien))
        {
            XoaThongTin();
            await shell.DongPhienAsync(phien, this, biTuChoi: true);
        }

        return null;
    }

    private void XoaThongTin()
    {
        _phienHienThi = null;
        LblMaTaiXe.Text = "";
        LblTenHienThi.Text = "Tài xế";
        LblChuCaiDau.Text = "TX";
        EntryHoTen.Text = "";
        EntrySoDienThoai.Text = "";
        EntryMatKhauCu.Text = "";
        EntryMatKhauMoi.Text = "";
        LblKetQuaThongTin.Text = "";
        LblKetQuaMatKhau.Text = "";
        LoadingCaNhan.IsVisible = false;
        LoadingCaNhan.IsRunning = false;
        BtnLuuThongTin.IsEnabled = true;
        BtnDoiMatKhau.IsEnabled = true;
    }
}

public class ThongTinTaiXe
{
    public string? MaTaiXe { get; set; }
    public string? HoTen { get; set; }
    public string? Username { get; set; }
    public string? SoDienThoai { get; set; }
}

public class LoiDoiMatKhau
{
    public string? Loi { get; set; }
}