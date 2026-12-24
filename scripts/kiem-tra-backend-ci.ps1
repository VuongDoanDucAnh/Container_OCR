[CmdletBinding(DefaultParameterSetName = 'Smoke')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Smoke')]
    [string] $ThuMucBuild,

    [Parameter(Mandatory, ParameterSetName = 'Goi')]
    [string] $ThuMucPublish,

    [Parameter(Mandatory, ParameterSetName = 'Goi')]
    [string] $TepZip
)

$ErrorActionPreference = 'Stop'

function KiemTraHttp {
    param([string] $ThuMuc)

    $app = (Resolve-Path -LiteralPath (Join-Path $ThuMuc 'DoAnOlympics.Api.dll')).Path
    $thuMucRieng = [IO.Directory]::CreateTempSubdirectory('aoda-backend-ci-').FullName
    $giuCong = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $giuCong.Start()
    $cong = $giuCong.LocalEndpoint.Port
    $giuCong.Stop()
    $diaChi = "http://127.0.0.1:$cong"

    $khoiDong = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application | Select-Object -First 1).Source)
    $khoiDong.UseShellExecute = $false
    $khoiDong.WorkingDirectory = $thuMucRieng
    $khoiDong.ArgumentList.Add($app)
    $khoiDong.RedirectStandardOutput = $true
    $khoiDong.RedirectStandardError = $true
    $khoiDong.Environment.Clear()
    foreach ($ten in @('SystemRoot', 'WINDIR', 'PATH', 'DOTNET_ROOT', 'DOTNET_ROOT_X64')) {
        $giaTri = [Environment]::GetEnvironmentVariable($ten)
        if ($giaTri) { $khoiDong.Environment[$ten] = $giaTri }
    }
    foreach ($ten in @('APPDATA', 'LOCALAPPDATA', 'USERPROFILE', 'TEMP', 'TMP')) {
        $khoiDong.Environment[$ten] = $thuMucRieng
    }
    $khoiDong.Environment['DOTNET_ENVIRONMENT'] = 'CI'
    $khoiDong.Environment['ASPNETCORE_ENVIRONMENT'] = 'CI'
    $khoiDong.Environment['ASPNETCORE_URLS'] = $diaChi
    $khoiDong.Environment['Jwt__SigningKey'] = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $khoiDong.Environment['ConnectionStrings__DefaultConnection'] = 'Server=127.0.0.1,1;Database=AoDA_CI;Integrated Security=true;Connect Timeout=1;ConnectRetryCount=0'

    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseProxy = $false
    $http = [Net.Http.HttpClient]::new($handler)
    $http.Timeout = [TimeSpan]::FromSeconds(5)
    $tienTrinh = $null
    try {
        $tienTrinh = [Diagnostics.Process]::Start($khoiDong)
        [void] $tienTrinh.StandardOutput.ReadToEndAsync()
        [void] $tienTrinh.StandardError.ReadToEndAsync()
        $dongHo = [Diagnostics.Stopwatch]::StartNew()
        $trangThai = $null
        while ($dongHo.Elapsed.TotalSeconds -lt 40 -and -not $tienTrinh.HasExited) {
            try {
                $phanHoi = $http.GetAsync("$diaChi/trang-thai/hoat-dong").GetAwaiter().GetResult()
                try { $trangThai = [int] $phanHoi.StatusCode }
                finally { $phanHoi.Dispose() }
                break
            }
            catch [Net.Http.HttpRequestException], [OperationCanceledException] {
                Start-Sleep -Milliseconds 400
            }
        }
        if ($trangThai -ne 200) {
            $maThoat = if ($tienTrinh.HasExited) { $tienTrinh.ExitCode } else { 'đang chạy' }
            throw "Kiểm tra trạng thái CI không trả HTTP 200. HTTP=$trangThai Process=$maThoat"
        }
        Write-Host 'PASS GET /trang-thai/hoat-dong -> 200'

        $phanHoi = $http.GetAsync("$diaChi/api/auth/me").GetAwaiter().GetResult()
        try {
            if ([int] $phanHoi.StatusCode -ne 401) {
                throw "API xác thực trả HTTP $([int] $phanHoi.StatusCode) khi thiếu JWT."
            }
        }
        finally { $phanHoi.Dispose() }
        Write-Host 'PASS GET /api/auth/me không có JWT -> 401'
    }
    finally {
        $http.Dispose()
        if ($null -ne $tienTrinh) {
            if (-not $tienTrinh.HasExited) { $tienTrinh.Kill($true) }
            $tienTrinh.Dispose()
        }
    }
}

function TaoGoiBackend {
    param([string] $ThuMuc, [string] $Goi)

    $goc = (Resolve-Path -LiteralPath $ThuMuc).Path
    $tepBatBuoc = @('DoAnOlympics.Api.dll', 'DoAnOlympics.Api.deps.json', 'DoAnOlympics.Api.runtimeconfig.json', 'web.config')
    foreach ($ten in $tepBatBuoc) {
        if (-not (Test-Path -LiteralPath (Join-Path $goc $ten) -PathType Leaf)) {
            throw "Thiếu tệp publish bắt buộc: $ten"
        }
    }

    $mauBiMat = '-----BEGIN [A-Z ]*PRIVATE KEY-----|AIza[0-9A-Za-z_-]{35}|gh[pousr]_[0-9A-Za-z]{30,}|github_pat_[0-9A-Za-z_]{30,}|eyJ[0-9A-Za-z_-]{8,}\.eyJ[0-9A-Za-z_-]{8,}\.[0-9A-Za-z_-]{16,}|"(private_key|client_secret|password|api_key)"\s*:\s*"[^"]+"'
    $tepDongGoi = foreach ($tep in Get-ChildItem -LiteralPath $goc -File -Recurse -Force) {
        $ten = [IO.Path]::GetRelativePath($goc, $tep.FullName).Replace('\', '/')
        if ($ten -match '^appsettings(?:\.[^/]+)?\.json$') { continue }
        if ($tep.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            $ten -match '(?i)(^|/)(keys?|credentials?|secrets?|datasets?|models?|uploads?|\.env)(/|[_.-]|$)' -or
            ($tep.Extension -ne '.dll' -and $ten -notin $tepBatBuoc -and $ten -ne 'DoAnOlympics.Api.staticwebassets.endpoints.json')) {
            throw 'Publish chứa tệp ngoài danh sách cho phép. Đã chặn tạo artifact.'
        }

        if ($ten -eq 'web.config') {
            [xml] $iis = Get-Content -LiteralPath $tep.FullName -Raw
            if ($iis.SelectSingleNode('//environmentVariables|//connectionStrings|//appSettings|//*[@configSource or @file]')) {
                throw 'web.config chứa cấu hình ngoài phạm vi gói CI.'
            }
        }
        if ($tep.Extension -ne '.dll' -or $ten -eq 'DoAnOlympics.Api.dll') {
            $noiDung = [IO.File]::ReadAllBytes($tep.FullName)
            if ([Text.Encoding]::UTF8.GetString($noiDung) -cmatch $mauBiMat -or
                [Text.Encoding]::Unicode.GetString($noiDung) -cmatch $mauBiMat -or
                ($noiDung.Length -gt 1 -and [Text.Encoding]::Unicode.GetString($noiDung, 1, $noiDung.Length - 1) -cmatch $mauBiMat)) {
                throw 'Phát hiện mẫu credential trong publish. Đã chặn tạo artifact.'
            }
        }
        [pscustomobject]@{ Tep = $tep.FullName; Ten = $ten }
    }

    $zip = [IO.Compression.ZipFile]::Open([IO.Path]::GetFullPath($Goi), [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($tep in $tepDongGoi) {
            [void] [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $tep.Tep, $tep.Ten, [IO.Compression.CompressionLevel]::Optimal)
        }
    }
    finally { $zip.Dispose() }
    Write-Host "PASS gói Backend/Web đã kiểm tra và đóng gói $($tepDongGoi.Count) tệp."
}

if ($PSCmdlet.ParameterSetName -eq 'Smoke') {
    KiemTraHttp -ThuMuc $ThuMucBuild
}
else {
    TaoGoiBackend -ThuMuc $ThuMucPublish -Goi $TepZip
}
