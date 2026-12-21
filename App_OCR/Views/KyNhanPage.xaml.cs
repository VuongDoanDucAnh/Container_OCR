using Microsoft.Maui.Graphics.Skia;

namespace App_OCR;

public class ChuKyDrawable : IDrawable
{
    public List<List<PointF>> NetVes { get; } = new();

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.StrokeColor = Colors.Black;
        canvas.StrokeSize = 3;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeLineJoin = LineJoin.Round;

        foreach (var net in NetVes)
        {
            if (net.Count < 2) continue;
            for (int i = 0; i < net.Count - 1; i++)
            {
                canvas.DrawLine(net[i], net[i + 1]);
            }
        }
    }
}

public partial class KyNhanPage : ContentPage
{
    private readonly int _phanCongId;
    private readonly AppShell.PhienTaiXe _phien;
    private readonly ChuKyDrawable _drawable = new();
    private List<PointF>? _netHienTai;
    private byte[]? _anhBienBanBytes;

    internal KyNhanPage(int phanCongId, string maDon, string khachHang, AppShell.PhienTaiXe phien)
    {
        InitializeComponent();
        _phanCongId = phanCongId;
        _phien = phien;
        LblMaDon.Text = $"Đơn hàng: {maDon}";
        LblKhachHang.Text = $"Khách hàng: {khachHang}";
        GvChuKy.Drawable = _drawable;
    }

    private void GvChuKy_StartInteraction(object sender, TouchEventArgs e)
    {
        _netHienTai = new List<PointF> { e.Touches[0] };
        _drawable.NetVes.Add(_netHienTai);
        GvChuKy.Invalidate();
    }

    private void GvChuKy_DragInteraction(object sender, TouchEventArgs e)
    {
        if (_netHienTai != null)
        {
            _netHienTai.Add(e.Touches[0]);
            GvChuKy.Invalidate();
        }
    }

    private void BtnXoaChuKy_Clicked(object sender, EventArgs e)
    {
        _drawable.NetVes.Clear();
        _netHienTai = null;
        GvChuKy.Invalidate();
    }

    private async void BtnChupBienBan_Clicked(object sender, EventArgs e)
    {
        if (Shell.Current is not AppShell shell || !shell.LaPhienHienTai(_phien)) return;
        try
        {
            var photo = await MediaPicker.Default.CapturePhotoAsync();
            if (photo != null && shell.LaPhienHienTai(_phien))
            {
                using var stream = await photo.OpenReadAsync();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, _phien.Huy);
                if (!shell.LaPhienHienTai(_phien)) return;
                _anhBienBanBytes = ms.ToArray();

                ImgBienBan.Source = ImageSource.FromStream(() => new MemoryStream(_anhBienBanBytes));
                ImgBienBan.IsVisible = true;
                BtnChupBienBan.Text = "📷 Chụp lại ảnh biên bản";
            }
        }
        catch (Exception)
        {
            if (shell.LaPhienHienTai(_phien))
                await DisplayAlertAsync("Lỗi", "Không thể chụp ảnh biên bản. Vui lòng thử lại.", "OK");
        }
    }

    private async void BtnXacNhanHoanThanh_Clicked(object sender, EventArgs e)
    {
        if (Shell.Current is not AppShell shell || !shell.LaPhienHienTai(_phien) || !BtnXacNhanHoanThanh.IsEnabled) return;

        BtnXacNhanHoanThanh.IsEnabled = false;
        LoadingPod.IsVisible = true;
        LoadingPod.IsRunning = true;
        try
        {
            var ketQua = await OdoHelper.ChupVaGuiAsync(this, _phien, _phanCongId, OdoHelper.MocKetThuc, TaoKyNhanAsync);
            if (!shell.LaPhienHienTai(_phien)) return;

            if (ketQua.HetPhien)
            {
                await shell.DongPhienAsync(_phien, this, biTuChoi: true);
            }
            else if (ketQua.ThanhCong)
            {
                await DisplayAlertAsync("Thành công", "Đã cập nhật hoàn thành chuyến kèm biên bản e-POD!", "OK");
                if (shell.LaPhienHienTai(_phien) && Navigation.NavigationStack.LastOrDefault() == this)
                    await Navigation.PopAsync();
            }
            else if (ketQua.Loi is not null)
            {
                await DisplayAlertAsync("Chưa ghi nhận ODO", ketQua.Loi, "OK");
            }
        }
        finally
        {
            LoadingPod.IsVisible = false;
            LoadingPod.IsRunning = false;
            BtnXacNhanHoanThanh.IsEnabled = true;
        }
    }

    private async Task<DuLieuKyNhanOdo?> TaoKyNhanAsync()
    {
        string nguoiKy = TxtNguoiKyTen.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(nguoiKy))
        {
            await DisplayAlertAsync("Thiếu thông tin", "Vui lòng nhập họ tên người ký nhận.", "OK");
            return null;
        }

        if (_drawable.NetVes.Count == 0)
        {
            bool tiepTuc = await DisplayAlertAsync("Chưa có chữ ký", "Khách hàng chưa ký xác nhận. Bạn có chắc chắn muốn kết thúc chuyến?", "Tiếp tục", "Quay lại");
            if (!tiepTuc) return null;
        }

        _phien.Huy.ThrowIfCancellationRequested();

        byte[]? anhChuKy = null;
        if (_drawable.NetVes.Count > 0)
        {
            int rongAnh = (int)GvChuKy.Width;
            int caoAnh = (int)GvChuKy.Height;
            if (rongAnh > 0 && caoAnh > 0)
            {
                var boiCanh = new SkiaBitmapExportContext(rongAnh, caoAnh, 1f);
                var canvas = boiCanh.Canvas;
                canvas.FillColor = Colors.White;
                canvas.FillRectangle(0, 0, rongAnh, caoAnh);
                _drawable.Draw(canvas, new RectF(0, 0, rongAnh, caoAnh));

                using var boNhoAnh = new MemoryStream();
                boiCanh.WriteToStream(boNhoAnh);
                anhChuKy = boNhoAnh.ToArray();
            }
        }

        return new DuLieuKyNhanOdo(nguoiKy, anhChuKy, _anhBienBanBytes);
    }
}
