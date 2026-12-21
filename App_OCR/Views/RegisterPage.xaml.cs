using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace App_OCR;

public partial class RegisterPage : ContentPage
{
    private readonly HttpClient _httpClient = new();
    private const string ApiBaseUrl = ApiCauHinh.DiaChiApi;
#if ANDROID
    private Android.Views.Window? _cuaSoAndroid;
    private Android.Views.SoftInput _cheDoBanPhimCu;
#endif

    public RegisterPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        if (_cuaSoAndroid is null && Platform.CurrentActivity?.Window is { } cuaSo
            && cuaSo.Attributes is { } thuocTinh)
        {
            _cuaSoAndroid = cuaSo;
            _cheDoBanPhimCu = thuocTinh.SoftInputMode;
            cuaSo.SetSoftInputMode((_cheDoBanPhimCu & ~Android.Views.SoftInput.MaskAdjust)
                | Android.Views.SoftInput.AdjustResize);
        }
#endif
    }

    protected override void OnDisappearing()
    {
#if ANDROID
        _cuaSoAndroid?.SetSoftInputMode(_cheDoBanPhimCu);
        _cuaSoAndroid = null;
#endif
        base.OnDisappearing();
    }

    private async void BtnVeDangNhap_Clicked(object sender, EventArgs e)
    {
        await Navigation.PopModalAsync();
    }

    private async void BtnDangKy_Clicked(object sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EntryMaTaiXe.Text) ||
            string.IsNullOrWhiteSpace(EntryHoTen.Text) ||
            string.IsNullOrWhiteSpace(EntryUsername.Text) ||
            string.IsNullOrWhiteSpace(EntryPassword.Text))
        {
            LblKetQua.Text = "Vui lòng điền đầy đủ thông tin";
            return;
        }

        BtnDangKy.IsEnabled = false;
        LoadingDangKy.IsVisible = true;
        LoadingDangKy.IsRunning = true;
        LblKetQua.Text = "";

        var dangKyData = new
        {
            MaTaiXe = EntryMaTaiXe.Text,
            HoTen = EntryHoTen.Text,
            Username = EntryUsername.Text,
            Password = EntryPassword.Text
        };

        try
        {
            using var response = await _httpClient.PostAsJsonAsync($"{ApiBaseUrl}/api/auth/register", dangKyData);

            if (response.IsSuccessStatusCode)
            {
                await DisplayAlertAsync("Đăng ký thành công", "Bạn có thể đăng nhập bằng tài khoản vừa tạo.", "Về đăng nhập");
                await Navigation.PopModalAsync();
            }
            else
            {
                LblKetQua.Text = await DocLoiDangKyAsync(response);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            LblKetQua.Text = "Chưa kết nối được máy chủ AoDA. Vui lòng thử lại.";
        }
        catch (Exception)
        {
            LblKetQua.Text = "Chưa thể hoàn tất đăng ký. Vui lòng thử lại.";
        }
        finally
        {
            BtnDangKy.IsEnabled = true;
            LoadingDangKy.IsVisible = false;
            LoadingDangKy.IsRunning = false;
        }
    }

    private static async Task<string> DocLoiDangKyAsync(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.BadRequest)
            return "Chưa thể đăng ký lúc này. Vui lòng thử lại sau.";

        try
        {
            var noiDung = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (noiDung.ValueKind == JsonValueKind.Object && noiDung.TryGetProperty("loi", out var loi)
                && loi.ValueKind == JsonValueKind.String)
            {
                return loi.GetString() switch
                {
                    "Username đã tồn tại" => "Tên đăng nhập đã được sử dụng.",
                    "Mã tài xế đã tồn tại" => "Mã tài xế đã được đăng ký.",
                    _ => "Vui lòng kiểm tra lại thông tin đã nhập."
                };
            }
        }
        catch (JsonException)
        {
        }

        return "Vui lòng kiểm tra lại thông tin đã nhập.";
    }
}
