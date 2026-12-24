using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Logging;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using DoAnOlympics.Api.Data;
using DoAnOlympics.Api.Repositories;
using DoAnOlympics.Api.Services;

var builder = WebApplication.CreateBuilder(args);

var kiemTraOcrOnly = builder.Environment.IsEnvironment("QA") || builder.Environment.IsEnvironment("DemoOcrOnly");
if (kiemTraOcrOnly)
{
    string[] cacKhoa = ["OcrContainer:CheDo", "OcrOdo:CheDo", "OcrNhienLieu:CheDo"];
    var cheDo = cacKhoa.ToDictionary(khoa => khoa, khoa => builder.Configuration[khoa]?.Trim());
    var khoaSai = cheDo.Where(muc => !string.Equals(muc.Value, "OcrOnly", StringComparison.OrdinalIgnoreCase))
        .Select(muc => muc.Key).ToArray();
    if (khoaSai.Length > 0)
    {
        throw new InvalidOperationException($"Không thể khởi động demo OcrOnly. Cần đặt {string.Join(", ", khoaSai)} thành OcrOnly.");
    }
    builder.Configuration.AddInMemoryCollection(cheDo);
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddHealthChecks()
    .AddCheck<KiemTraKetNoiSql>("sql", tags: ["san-sang"], timeout: TimeSpan.FromSeconds(5));

if (builder.Environment.IsProduction())
{
    builder.Services.AddHttpsRedirection(options =>
        options.HttpsPort = builder.Configuration.GetValue<int?>("HttpsRedirection:HttpsPort") ?? 443);
}

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("XacThuc", context =>
    {
        var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        var ip = context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "khong-ro";
        return RateLimitPartition.GetFixedWindowLimiter(
            $"{action?.ControllerName}:{action?.ActionName}:{ip}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });
    options.OnRejected = (context, _) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var thoiGian))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                Math.Max(1, (int)Math.Ceiling(thoiGian.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        return ValueTask.CompletedTask;
    };
});

builder.Services.AddMemoryCache();

builder.Services.AddScoped<IDriverRepository, DriverRepository>();
builder.Services.AddScoped<IContainerRecordRepository, ContainerRecordRepository>();

TaoLogGemini(builder.Services.AddHttpClient<IGeminiOcrClient, GeminiOcrClient>());
TaoLogGemini(builder.Services.AddHttpClient<IBaoCaoAiService, BaoCaoAiService>());
TaoLogGemini(builder.Services.AddHttpClient<IGeminiHoaDonClient, GeminiHoaDonClient>());
TaoLogGemini(builder.Services.AddHttpClient<IGeminiOdoClient, GeminiOdoClient>());
builder.Services.AddHttpClient(OcrShadowService.TenHttpClient, client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
    client.MaxResponseContentBufferSize = 64 * 1024;
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false,
    UseCookies = false
})
.RemoveAllLoggers();
builder.Services.AddSingleton<OcrShadowService>();
builder.Services.AddHostedService(services => services.GetRequiredService<OcrShadowService>());
builder.Services.AddSingleton<IAnhLuuTruService, CloudinaryAnhService>();
builder.Services.AddScoped<IGoogleSheetsService, GoogleSheetsService>();
builder.Services.AddScoped<IJwtService, JwtService>();

string jwtSigningKey = builder.Configuration["Jwt:SigningKey"]
    ?? throw new InvalidOperationException("Chưa cấu hình Jwt:SigningKey");

var xacThuc = builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "DoAnOlympics",
            ValidateAudience = true,
            ValidAudience = "DoAnOlympics",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSigningKey)),
            ValidateLifetime = true
        };
    })
    .AddCookie(QuanLyAuth.Scheme, options =>
    {
        options.Cookie.Name = "quanly.auth";
        options.Cookie.SecurePolicy = builder.Environment.IsProduction()
            ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.LoginPath = "/quanly/dangnhap";
        options.AccessDeniedPath = "/quanly/dangnhap";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });

string googleClientId = builder.Configuration["Google:ClientId"] ?? string.Empty;
string googleClientSecret = builder.Configuration["Google:ClientSecret"] ?? string.Empty;

if (googleClientId.Length > 0 && googleClientSecret.Length > 0)
{
    xacThuc
        .AddCookie("GoogleNgoai", options =>
        {
            options.Cookie.Name = "google.ngoai";
            options.Cookie.SecurePolicy = builder.Environment.IsProduction()
                ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
        })
        .AddGoogle("Google", options =>
        {
            options.SignInScheme = "GoogleNgoai";
            options.ClientId = googleClientId;
            options.ClientSecret = googleClientSecret;
            options.CallbackPath = "/signin-google";
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = builder.Environment.IsProduction()
                ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            options.ClaimActions.MapJsonKey("email_verified", "email_verified");
        });
}

builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Dán vào theo dạng: Bearer {token}"
    });

    options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

if (kiemTraOcrOnly)
{
    var ocr = app.Services.GetRequiredService<OcrShadowService>();
    if (ocr.LayCheDoContainer() != OcrShadowService.CheDoContainer.OcrOnly
        || ocr.LayCheDoOdo() != OcrShadowService.CheDoOdo.OcrOnly
        || ocr.LayCheDoNhienLieu() != OcrShadowService.CheDoNhienLieu.OcrOnly)
    {
        throw new InvalidOperationException("Dịch vụ chưa sử dụng OcrOnly cho đủ ba nghiệp vụ.");
    }
    app.Logger.LogInformation("Đã xác minh OcrOnly cho Container, ODO và nhiên liệu.");
}

if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await DuLieuMau.KhoiTaoAsync(db, app.Configuration, logger);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Không tạo được dữ liệu mẫu cho web quản lý.");
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (app.Environment.IsProduction())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers().Add(endpoint =>
{
    var action = endpoint.Metadata.OfType<ControllerActionDescriptor>().FirstOrDefault();
    if ((action?.ControllerName == "Auth"
        && action.ActionName is "Login" or "Register" or "GoogleBatDau" or "GoogleDoiMa")
        || (action?.ControllerName == "QuanLyAuth" && action.ActionName == "DangNhap"
            && endpoint.Metadata.OfType<HttpMethodMetadata>().Any(method => method.HttpMethods.Contains(HttpMethods.Post))))
    {
        endpoint.Metadata.Add(new EnableRateLimitingAttribute("XacThuc"));
    }
});

app.MapHealthChecks("/trang-thai/hoat-dong", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/trang-thai/san-sang", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("san-sang")
});

app.Run();

static void TaoLogGemini(IHttpClientBuilder client) => client
    .RemoveAllLoggers()
    .AddLogger(services => new LogHttpGemini(services.GetRequiredService<ILogger<LogHttpGemini>>(), client.Name),
        wrapHandlersPipeline: true);

internal sealed class LogHttpGemini(ILogger<LogHttpGemini> logger, string tenClient) : IHttpClientLogger
{
    public object LogRequestStart(HttpRequestMessage request) =>
        Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

    public void LogRequestStop(object? context, HttpRequestMessage request, HttpResponseMessage response, TimeSpan elapsed) =>
        GhiLog(context, (int)response.StatusCode, response.IsSuccessStatusCode ? "THANH_CONG" : "LOI_HTTP", elapsed);

    public void LogRequestFailed(object? context, HttpRequestMessage request, HttpResponseMessage? response,
        Exception exception, TimeSpan elapsed)
    {
        var maHttp = response?.StatusCode ?? (exception as HttpRequestException)?.StatusCode;
        var loaiLoi = exception switch
        {
            OperationCanceledException => "BI_HUY_HOAC_HET_HAN",
            HttpRequestException => "LOI_KET_NOI",
            _ => "LOI_KY_THUAT"
        };
        GhiLog(context, (int?)maHttp, loaiLoi, elapsed);
    }

    private void GhiLog(object? context, int? maHttp, string loaiLoi, TimeSpan elapsed) =>
        logger.Log(loaiLoi == "THANH_CONG" ? LogLevel.Information : LogLevel.Warning,
            "Gemini {TenClient} MaHttp={MaHttp} LoaiLoi={LoaiLoi} MaTruyVet={MaTruyVet} DoTreMs={DoTreMs}",
            tenClient, maHttp, loaiLoi, context, (long)elapsed.TotalMilliseconds);
}

internal sealed class KiemTraKetNoiSql(IConfiguration cauHinh) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        var chuoiKetNoi = cauHinh.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(chuoiKetNoi)) return HealthCheckResult.Unhealthy();

        try
        {
            var tuyChon = new SqlConnectionStringBuilder(chuoiKetNoi)
            {
                ConnectTimeout = 3,
                ConnectRetryCount = 0
            };
            await using var ketNoi = new SqlConnection(tuyChon.ConnectionString);
            await ketNoi.OpenAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (SqlException)
        {
            return HealthCheckResult.Unhealthy();
        }
        catch (ArgumentException)
        {
            return HealthCheckResult.Unhealthy();
        }
    }
}
