using System.Text;
using MC.Erp.Common;
using MC.Erp.Common.Errors;
using MC.Erp.Common.Http;
using MC.Erp.Common.Security;
using MC.Erp.Common.Infrastructure.ExchangeRates;
using MC.Erp.Common.Infrastructure.Holidays;
using MC.Erp.Common.Infrastructure.Ocr;
using MC.Erp.Features.Accounting.Endpoints;
using MC.Erp.Features.Accounting.Repositories;
using MC.Erp.Features.Accounting.Services;
using MC.Erp.Data;
using MC.Erp.Features.Attendance.Endpoints;
using MC.Erp.Features.Attendance.Repositories;
using MC.Erp.Features.Attendance.Services;
using MC.Erp.Features.Identity.Endpoints;
using MC.Erp.Features.Identity.Repositories;
using MC.Erp.Features.Identity.Services;
using MC.Erp.Features.Storage.Endpoints;
using MC.Erp.Features.Storage.Services;
using MC.Erp.Features.System.Endpoints;
using MC.Erp.Features.System.Repositories;
using MC.Erp.Features.System.Services;
using MC.Erp.Features.VariationOrder.Endpoints;
using MC.Erp.Features.VariationOrder.Repositories;
using MC.Erp.Features.VariationOrder.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// 臨時目錄：上傳緩衝（超過 64KB 落盤）和票據打包都走 Path.GetTempPath()。
// 本地 Windows 的 %TEMP% 可能寫不進去，用 Storage:TempPath 覆蓋；未配置則用系統默認（生產容器是 /tmp）
var storageSettings = builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
if (!string.IsNullOrWhiteSpace(storageSettings.TempPath))
{
    var tempPath = storageSettings.TempPath;
    try
    {
        Directory.CreateDirectory(tempPath);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        // 啟動時就報清楚，免得等到上傳才出現莫名其妙的 500
        throw new InvalidOperationException($"臨時目錄不可用：{tempPath}（檢查 Storage:TempPath）", ex);
    }
    Environment.SetEnvironmentVariable("TMP", tempPath);
    Environment.SetEnvironmentVariable("TEMP", tempPath);
}

// 日誌
builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .WriteTo.Console()
    .WriteTo.File("logs/mc-erp-.log", rollingInterval: RollingInterval.Day));

// DbContext
builder.Services.AddDbContext<ErpDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("Default")));

// 認證 & 授權
// 簽名金鑰是安全根：啟動時就驗，避免本地靜默用 appsettings 裡公開的 CHANGE_ME 預設值跑起來
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.SectionName))
    .ValidateJwtOptions()
    .ValidateOnStart();
var jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()!;

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(opt =>
    {
        opt.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SecretKey)),
            NameClaimType = System.Security.Claims.ClaimTypes.Name,
            RoleClaimType = System.Security.Claims.ClaimTypes.Role,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true
        };
    });

builder.Services.AddAuthorization(opt =>
{
    opt.AddPolicy("admin", p => p.RequireRole("Admin"));
});

// token 撤銷：JWT 簽出去就收不回來，所以每個已認證請求都回資料庫比對一次憑據版本。
// 改密碼、停用、刪除用戶會換 stamp，舊 token 立刻 401（見 Common/Security/SecurityStampValidator.cs）
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IServiceScopeFactory>((options, scopeFactory) =>
    {
        var authenticate = options.Events.OnTokenValidated;
        options.Events.OnTokenValidated = async context =>
        {
            if (authenticate is not null)
                await authenticate(context);

            await using var scope = scopeFactory.CreateAsyncScope();
            var userRepo = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var reason = await SecurityStampValidator.ValidateAsync(
                context.Principal, userRepo, context.HttpContext.RequestAborted);
            if (reason is not null)
                context.Fail(reason);
        };
    });

// 登錄限流：Argon2id 校驗很貴，不限流時十幾個併發就能打滿 CPU（見 Common/Security/LoginRateLimit.cs）
builder.Services.AddLoginRateLimit();

// 基礎設施
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IPasswordHasher, PasswordHasher>();
builder.Services.AddSingleton<IJwtTokenGenerator, JwtTokenGenerator>();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
// 識別憑據只從環境變數讀（生產 / CI 注入），本機用 dotnet user-secrets 存同名鍵，
// 代碼和 appsettings 都不出現真實密鑰。
builder.Services.Configure<OcrOptions>(options =>
{
    options.Endpoint = builder.Configuration["AZURE_DOC_ENDPOINT"] ?? "";
    options.Key = builder.Configuration["AZURE_DOC_KEY"] ?? "";
});
builder.Services.AddSingleton<DocumentIntelligenceClientProvider>();
builder.Services.AddSingleton<IOcrService, AzureDocumentOcrService>();
builder.Services.AddSingleton<IAttendanceCardOcrService, AzureAttendanceCardOcrService>();
builder.Services.AddScoped<ReceiptRepository>();
builder.Services.AddScoped<ReceiptService>();
builder.Services.AddScoped<AccountingFileProtectionService>();
builder.Services.AddScoped<VariationOrderRepository>();
builder.Services.AddScoped<VariationOrderService>();

// Identity 模塊
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IRoleRepository, RoleRepository>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<RoleService>();

// Attendance 模塊
builder.Services.AddScoped<IAttendanceRepository, AttendanceRepository>();
builder.Services.AddScoped<AttendanceServices>();
builder.Services.AddScoped<AttendanceTableService>();
builder.Services.AddScoped<AttendanceCardService>();

// Storage 模塊
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.AddSingleton<IFileStorage, LocalFileStorage>();
builder.Services.AddScoped<FileService>();

// System 模塊
builder.Services.AddScoped<ISysDictRepository, SysDictRepository>();
builder.Services.AddScoped<ISysDictGroupRepository, SysDictGroupRepository>();
builder.Services.AddScoped<SysDictService>();
builder.Services.AddScoped<SysDictGroupService>();
builder.Services.AddScoped<HolidayCalendarService>();
builder.Services.AddScoped<SystemSettingService>();

// 匯率：票據保存時折算、匯率頁同步與回填
builder.Services.AddScoped<ExchangeRateRepository>();
builder.Services.AddScoped<ExchangeRateService>();

// 假期日曆：1823 公眾假期 ical，只在管理員手動同步時調用
builder.Services.AddHttpClient<PublicHolidayClient>(client =>
{
    client.BaseAddress = new Uri("https://www.1823.gov.hk/common/");
    client.Timeout = TimeSpan.FromSeconds(15);
});

// 匯率：Frankfurter（ECB）免費公開源沒有 SLA，10 秒就當失敗，不能拖住票據保存
builder.Services.AddHttpClient<FrankfurterClient>(client =>
{
    client.BaseAddress = new Uri(FrankfurterClient.BaseAddress);
    client.Timeout = TimeSpan.FromSeconds(10);
});

// 健康檢查
builder.Services.AddHealthChecks()
    .AddNpgSql(builder.Configuration.GetConnectionString("Default")!);

// OpenAPI
builder.Services.AddOpenApi();

// 統一異常處理（ProblemDetails, RFC 9457）
builder.Services.AddProblemDetails();

// 輸入驗證：DataAnnotations 對所有 endpoint 自動生效，失敗回 400 ValidationProblem
builder.Services.AddValidation();

// 查詢字串的空值/格式錯誤在端點執行前就由 Minimal API 的參數綁定拋出，
// ExceptionProblemFilter 攔不到（它包在端點外面），所以在全域把 BadHttpRequestException 轉成 400。
builder.Services.AddExceptionHandler<BadRequestExceptionHandler>();

var app = builder.Build();

// 真實客戶端 IP（登錄限流按 IP 分桶靠它），必須在任何讀取 RemoteIpAddress 的元件之前
app.UseForwardedClientIp();

// 異常處理
app.UseExceptionHandler();// 無 body 的 4xx/5xx 也轉成 ProblemDetails
app.UseStatusCodePages();

// 限流（在認證之前：早點拒絕，省掉後續工作）
app.UseRateLimiter();

// 認證 & 授權
app.UseAuthentication();
app.UseAuthorization();

// 健康檢查
app.MapHealthChecks("/health");

// API 文檔
// 禁止这操作，必须要在所有环境下都启用
// if (app.Environment.IsDevelopment())
// {
    app.MapOpenApi();
    app.MapScalarApiReference();
// }

// 端點
app.MapIdentityEndpoints();
app.MapAttendanceEndpoints();
app.MapSystemEndpoints();
app.MapStorageEndpoints();
app.MapAccountingEndpoints();
app.MapVariationOrderEndpoints();

// 初始化種子數據
await app.Services.InitializeSeedDataAsync();

app.Run();
