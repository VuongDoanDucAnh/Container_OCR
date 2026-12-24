namespace App_OCR;

internal static class VienONhap
{
    internal static void AnGachChan(params View[] cacONhap)
    {
#if ANDROID
        foreach (var oNhap in cacONhap)
        {
            oNhap.HandlerChanged += CapNhatNen;
            CapNhatNen(oNhap, EventArgs.Empty);
        }
#endif
    }

#if ANDROID
    private static void CapNhatNen(object? sender, EventArgs e)
    {
        if (sender is View oNhap && oNhap.Handler?.PlatformView is Android.Views.View dieuKhien)
            dieuKhien.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
    }
#endif
}
