namespace App_OCR;

public static class ApiCauHinh
{
#if DEBUG
    public const string DiaChiApi = "http://localhost:5232";
#else
    public const string DiaChiApi = "";

    internal static void KiemTraDiaChiPhatHanh(string diaChi)
    {
        if (diaChi.Length == 0) return;

        if (!diaChi.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || diaChi.AsSpan().Trim().Length != diaChi.Length
            || !Uri.TryCreate(diaChi, UriKind.Absolute, out var uri)
            || !uri.IsWellFormedOriginalString()
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.HostNameType != UriHostNameType.Dns
            || uri.IsLoopback
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || uri.AbsolutePath != "/" || diaChi.AsSpan("https://".Length).Contains('/')
            || !TenMienHopLe(uri.IdnHost))
        {
            throw new InvalidOperationException("Bản phát hành AoDA cần địa chỉ HTTPS của máy chủ chính thức.");
        }
    }

    private static bool TenMienHopLe(string tenMien)
    {
        if (tenMien.EndsWith('.')) tenMien = tenMien[..^1];
        return tenMien.Length <= 253
            && tenMien.Contains('.')
            && !tenMien.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            && tenMien.Split('.').All(nhan => nhan.Length is >= 1 and <= 63
                && char.IsAsciiLetterOrDigit(nhan[0]) && char.IsAsciiLetterOrDigit(nhan[^1])
                && nhan.All(kyTu => char.IsAsciiLetterOrDigit(kyTu) || kyTu == '-'));
    }
#endif
}
