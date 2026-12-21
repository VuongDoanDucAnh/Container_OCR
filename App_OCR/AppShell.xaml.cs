using System.Text.Json;

namespace App_OCR;

public partial class AppShell : Shell
{
    private readonly SemaphoreSlim _khoaPhien = new(1, 1);
    private PhienTaiXe? _phien;
    private Page? _manDangNhap;

    public AppShell()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        try
        {
            await LayPhienAsync();
        }
        catch (Exception)
        {
            await DisplayAlertAsync("Không mở được phiên đăng nhập", "Vui lòng mở lại ứng dụng và thử lại.", "OK");
        }
    }

    internal bool LaPhienHienTai(PhienTaiXe? phien) => phien is not null && ReferenceEquals(_phien, phien);

    internal async Task<PhienTaiXe?> LayPhienAsync()
    {
        await _khoaPhien.WaitAsync();
        try
        {
            if (_manDangNhap is not null && Navigation.ModalStack.Contains(_manDangNhap))
                return null;

            if (_phien is { } phien && phien.HetHan > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                return phien;

            var token = await SecureStorage.Default.GetAsync("jwt_token");
            var maTaiXe = await SecureStorage.Default.GetAsync("ma_tai_xe");
            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(maTaiXe)
                && LayHanJwt(token) is long hetHan && hetHan > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                _phien = new PhienTaiXe(token, hetHan);
                _manDangNhap = null;
                return _phien;
            }

            XoaPhien();
            await MoDangNhapAsync();
            return null;
        }
        finally
        {
            _khoaPhien.Release();
        }
    }

    internal async Task DongPhienAsync(PhienTaiXe phien, Page trang, bool biTuChoi)
    {
        await _khoaPhien.WaitAsync();
        try
        {
            if (!LaPhienHienTai(phien)) return;

            XoaPhien();
            if (biTuChoi)
            {
                await trang.DisplayAlertAsync("Phiên đăng nhập không còn hợp lệ",
                    "Vui lòng đăng nhập lại. Nếu vẫn gặp lỗi, hãy liên hệ quản lý để kiểm tra tài khoản.", "OK");
            }

            await GoToAsync("//trangchu");
            await MoDangNhapAsync();
        }
        finally
        {
            _khoaPhien.Release();
        }
    }

    private void XoaPhien()
    {
        var phienCu = _phien;
        _phien = null;
        phienCu?.HuyYeuCau();
        SecureStorage.Default.Remove("jwt_token");
        SecureStorage.Default.Remove("ma_tai_xe");
    }

    private async Task MoDangNhapAsync()
    {
        if (_manDangNhap is not null && Navigation.ModalStack.Contains(_manDangNhap)) return;

        _manDangNhap = new NavigationPage(new MainPage());
        await Navigation.PushModalAsync(_manDangNhap);
    }

    private static long? LayHanJwt(string token)
    {
        var phan = token.Split('.');
        if (phan.Length != 3 || phan.Any(string.IsNullOrWhiteSpace)) return null;

        try
        {
            var noiDung = phan[1].Replace('-', '+').Replace('_', '/');
            noiDung = noiDung.PadRight((noiDung.Length + 3) / 4 * 4, '=');
            using var json = JsonDocument.Parse(Convert.FromBase64String(noiDung));
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("exp", out var exp)
                && exp.ValueKind == JsonValueKind.Number && exp.TryGetInt64(out long hetHan))
            {
                return hetHan;
            }
        }
        catch (FormatException) { }
        catch (JsonException) { }

        return null;
    }

    internal sealed class PhienTaiXe(string jwt, long hetHan)
    {
        private readonly CancellationTokenSource _huy = new();
        internal string Jwt { get; } = jwt;
        internal long HetHan { get; } = hetHan;
        internal CancellationToken Huy => _huy.Token;

        internal void HuyYeuCau() => _huy.Cancel();
    }
}
