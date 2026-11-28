using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using MC.Erp.Common;
using MC.Erp.Common.Security;
using MC.Erp.Features.Identity.Entities;
using MC.Erp.Features.Identity.Repositories;
using MC.Erp.Features.Identity.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

var generator = new JwtTokenGenerator(Options.Create(new JwtOptions
{
    SecretKey = new string('x', 64),
    Issuer = "identity-checks",
    Audience = "identity-checks",
    ExpiryMinutes = 5
}));
var userId = Guid.NewGuid();
var handler = new JwtSecurityTokenHandler();
var checks = 0;

void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}

var token = handler.ReadJwtToken(generator.Generate(
    userId, "admin", ["Admin"], ["identity.view"], "stamp-1", "\u9673\u5927\u6587"));
Check(token.Subject == userId.ToString(), "Subject must remain the user ID");
Check(token.Claims.Single(c => c.Type == ClaimTypes.Name).Value == "admin",
    "Name claim must remain the login username");
Check(token.Claims.Single(c => c.Type == "display_name").Value == "\u9673\u5927\u6587",
    "Display name must be preserved as UTF-8");
Check(token.Claims.Single(c => c.Type == ClaimTypes.Role).Value == "Admin",
    "Role claims must be unchanged");
Check(token.Claims.Single(c => c.Type == "permission").Value == "identity.view",
    "Permission claims must be unchanged");
Check(token.Claims.Single(c => c.Type == SecurityStampValidator.ClaimType).Value == "stamp-1",
    "憑據版本必須寫進 token");

// 舊 token 撤銷：不存在的帳號 / 停用 / 密碼已改（stamp 不同）都要拒絕，只有版本一致才放行
static ClaimsPrincipal PrincipalFor(Guid userId, string? stamp)
{
    var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId.ToString()) };
    if (stamp is not null) claims.Add(new Claim(SecurityStampValidator.ClaimType, stamp));
    return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
}

static User ActiveUser(Guid id, string stamp) => new()
{
    Id = id, Username = "bob", IsActive = true, SecurityStamp = stamp
};

var stampUser = ActiveUser(userId, "stamp-1");
var stampRepo = new StubUserRepository(stampUser);
Check(await SecurityStampValidator.ValidateAsync(PrincipalFor(userId, "stamp-1"), stampRepo) is null,
    "憑據版本一致時應放行");
Check(await SecurityStampValidator.ValidateAsync(PrincipalFor(userId, "old-stamp"), stampRepo) is not null,
    "改密碼後舊 token 應被拒絕");
Check(await SecurityStampValidator.ValidateAsync(PrincipalFor(userId, null), stampRepo) is not null,
    "沒有版本資訊的舊 token 應被拒絕");
Check(await SecurityStampValidator.ValidateAsync(PrincipalFor(Guid.NewGuid(), "stamp-1"), stampRepo) is not null,
    "帳號不存在時應被拒絕");
Check(await SecurityStampValidator.ValidateAsync(null, stampRepo) is not null,
    "未登錄一律拒絕");

stampUser.IsActive = false;
Check(await SecurityStampValidator.ValidateAsync(PrincipalFor(userId, "stamp-1"), stampRepo) is not null,
    "帳號停用後 token 應被拒絕");
stampUser.IsActive = true;

// 改密碼 / 停用 / 刪除都要換新 stamp，否則 token 撤銷形同虛設
var userService = new UserService(stampRepo, new PasswordHasher());
var stampBefore = stampUser.SecurityStamp;
stampUser.PasswordHash = "x";
Check(await userService.ResetPasswordAsync(userId, "NewPass@123"), "重設密碼應成功");
Check(stampUser.SecurityStamp != stampBefore, "重設密碼必須換 stamp");

stampBefore = stampUser.SecurityStamp;
await userService.UpdateAsync(userId, null, null, false);
Check(stampUser.SecurityStamp != stampBefore, "停用帳號必須換 stamp");

stampBefore = stampUser.SecurityStamp;
await userService.UpdateAsync(userId, null, null, true);
Check(stampUser.SecurityStamp != stampBefore, "啟用帳號必須換 stamp");

stampBefore = stampUser.SecurityStamp;
await userService.UpdateAsync(userId, "bob@example.com", null, true);
Check(stampUser.SecurityStamp == stampBefore, "只改資料不應換 stamp");

await userService.DeleteAsync(userId);
Check(stampUser.SecurityStamp != stampBefore, "刪除帳號必須換 stamp");

var created = await userService.CreateAsync("carol", "Passw0rd!", null, null);
Check(created.SecurityStamp.Length == 32, "新帳號必須自帶 stamp");

foreach (var displayName in new string?[] { null, "", " " })
{
    var withoutName = handler.ReadJwtToken(generator.Generate(userId, "admin", [], [], "stamp-1", displayName));
    Check(!withoutName.Claims.Any(c => c.Type == "display_name"),
        "Missing display names must not produce an empty claim");
}

// 登錄限流：同一個 IP 一分鐘 20 次，第 21 次拒絕；不同 IP 各有各的桶
// （不分桶的話一個人打錯 20 次，全公司都登不進來）
var services = new ServiceCollection();
services.AddOptions();
services.AddLoginRateLimit();
using var provider = services.BuildServiceProvider();
var rateLimiterOptions = provider.GetRequiredService<IOptions<RateLimiterOptions>>().Value;
Check(rateLimiterOptions.RejectionStatusCode == StatusCodes.Status429TooManyRequests,
    "限流拒絕時狀態碼應為 429");
Check(rateLimiterOptions.OnRejected is not null, "拒絕時應回 ProblemDetails");

using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(LoginRateLimit.Partition);

static HttpContext FromIp(string ip)
{
    var context = new DefaultHttpContext();
    context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
    return context;
}

var client = FromIp("203.0.113.7");
var accepted = new List<RateLimitLease>();
for (var i = 0; i < LoginRateLimit.PermitLimit; i++)
{
    var lease = await limiter.AcquireAsync(client);
    Check(lease.IsAcquired, $"第 {i + 1} 次登錄應放行");
    accepted.Add(lease);
}

using (var blocked = await limiter.AcquireAsync(client))
{
    Check(!blocked.IsAcquired, "超過 PermitLimit 後應拒絕");
    Check(blocked.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) && retryAfter > TimeSpan.Zero,
        "拒絕時應帶 Retry-After");
}

using (var otherClient = await limiter.AcquireAsync(FromIp("198.51.100.9")))
{
    Check(otherClient.IsAcquired, "不同 IP 不應共用同一個桶");
}

foreach (var lease in accepted) lease.Dispose();

// 分頁歸一化：越界的 page / pageSize 夾住，不把負數 Skip 或巨量 Take 丟給資料庫
Check(Pagination.Normalize(0, 0) == (1, 1), "page=0、pageSize=0 應夾到最小值 1 / 1");
Check(Pagination.Normalize(-3, 100000) == (1, 100), "負頁碼應夾成 1，pageSize 上限 100");
Check(Pagination.Normalize(null, null) == (1, 20), "未提供分頁時用 1 / 20");
Check(Pagination.Normalize(3, 50) == (3, 50), "合法分頁應原樣返回");

// JWT 啟動校驗：短金鑰、公開的 CHANGE_ME 佔位值、空 Issuer/Audience 都必須在啟動時被拒絕
static void CheckJwtRejected(Action<JwtOptions> mutate, string because)
{
    var services = new ServiceCollection();
    services.AddOptions<JwtOptions>()
        .Configure(options =>
        {
            options.SecretKey = new string('x', 32);
            options.Issuer = "mc-erp";
            options.Audience = "mc-erp-client";
            mutate(options);
        })
        .ValidateJwtOptions();
    using var provider = services.BuildServiceProvider();
    try
    {
        _ = provider.GetRequiredService<IOptions<JwtOptions>>().Value;
    }
    catch (OptionsValidationException)
    {
        return;
    }
    throw new InvalidOperationException($"應拒絕 JWT 配置：{because}");
}

CheckJwtRejected(options => options.SecretKey = new string('x', 31), "金鑰少於 32 字元");
CheckJwtRejected(options => options.SecretKey = "CHANGE_ME_" + new string('x', 40), "金鑰仍是 CHANGE_ME 佔位值");
CheckJwtRejected(options => options.Issuer = " ", "Issuer 為空白");
CheckJwtRejected(options => options.Audience = "", "Audience 為空");

var validJwtServices = new ServiceCollection();
validJwtServices.AddOptions<JwtOptions>()
    .Configure(options =>
    {
        options.SecretKey = new string('x', 32);
        options.Issuer = "mc-erp";
        options.Audience = "mc-erp-client";
    })
    .ValidateJwtOptions();
using (var validJwtProvider = validJwtServices.BuildServiceProvider())
{
    Check(validJwtProvider.GetRequiredService<IOptions<JwtOptions>>().Value.SecretKey.Length == 32,
        "合法的 JWT 配置應通過校驗");
}

// Admin 角色保護：不能改名、不能被別人搶名、不能刪除（與 User.IsProtected 對稱）
static async Task CheckThrowsAsync(Func<Task> action, string because)
{
    try
    {
        await action();
    }
    catch (InvalidOperationException)
    {
        return;
    }
    throw new InvalidOperationException($"應拒絕：{because}");
}

var adminRole = new Role { Id = Guid.NewGuid(), Name = "Admin" };
var editorRole = new Role { Id = Guid.NewGuid(), Name = "Editor" };
var duplicateRole = new Role { Id = Guid.NewGuid(), Name = "Editor2" };
var roleRepo = new FakeRoleRepository(adminRole, editorRole, duplicateRole);
var roleService = new RoleService(roleRepo, new FakeUserRepository());

Check((await roleService.UpdateAsync(editorRole.Id, "Worker", null))?.Name == "Worker",
    "普通角色可以改名");
Check((await roleService.UpdateAsync(editorRole.Id, null, "工地主任"))?.Description == "工地主任",
    "普通角色可以改描述");
await CheckThrowsAsync(() => roleService.UpdateAsync(adminRole.Id, "Root", null), "系統管理員角色不可改名");
await CheckThrowsAsync(() => roleService.UpdateAsync(editorRole.Id, "Admin", null), "不可把其他角色改名成 Admin");
await CheckThrowsAsync(() => roleService.UpdateAsync(editorRole.Id, "Editor2", null), "角色名不可重複");
await CheckThrowsAsync(() => roleService.DeleteAsync(adminRole.Id), "系統管理員角色不可刪除");
Check(await roleService.DeleteAsync(editorRole.Id), "普通角色可以刪除");

// 指派角色先查存在、已指派就 no-op：不查會留孤兒列或撞 (UserId, RoleId) 唯一索引變 500
var assignUser = new User { Id = Guid.NewGuid(), Username = "bob", SecurityStamp = "s" };
var assignRole = new Role { Id = Guid.NewGuid(), Name = "Accountant" };
var assignRepo = new FakeRoleRepository(assignRole);
var assignService = new RoleService(assignRepo, new StubUserRepository(assignUser));

await assignService.AssignToUserAsync(assignUser.Id, assignRole.Id);
Check(assignRepo.AssignCalls == 1, "首次指派應真正寫入");
await assignService.AssignToUserAsync(assignUser.Id, assignRole.Id);
Check(assignRepo.AssignCalls == 1, "重複指派應 no-op，不再寫第二次");
await CheckThrowsAsync(() => assignService.AssignToUserAsync(Guid.NewGuid(), assignRole.Id), "用戶不存在時不可指派");
await CheckThrowsAsync(() => assignService.AssignToUserAsync(assignUser.Id, Guid.NewGuid()), "角色不存在時不可指派");

Console.WriteLine($"PASS: {checks} identity checks");

/// <summary>Identity.Checks 用的記憶體角色倉庫；只實現 RoleService 用得到的幾個方法。</summary>
internal sealed class FakeRoleRepository(params Role[] roles) : IRoleRepository
{
    private readonly List<Role> _roles = [.. roles];
    private readonly List<(Guid UserId, Guid RoleId)> _assignments = [];

    /// <summary>真正寫入的次數，用來確認重複指派是 no-op。</summary>
    public int AssignCalls { get; private set; }

    public Task<Role?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_roles.FirstOrDefault(role => role.Id == id));

    public Task<Role?> GetByNameAsync(string name, CancellationToken ct = default)
        => Task.FromResult(_roles.FirstOrDefault(role => role.Name == name));

    public Task<(List<Role> Items, int Total)> ListAsync(int page, int pageSize, CancellationToken ct = default)
        => Task.FromResult((_roles.Skip((page - 1) * pageSize).Take(pageSize).ToList(), _roles.Count));

    public Task AddAsync(Role role, CancellationToken ct = default)
    {
        _roles.Add(role);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Role role, CancellationToken ct = default) => Task.CompletedTask;

    public Task DeleteAsync(Role role, CancellationToken ct = default)
    {
        _roles.Remove(role);
        return Task.CompletedTask;
    }

    public Task AssignToUserAsync(Guid userId, Guid roleId, CancellationToken ct = default)
    {
        AssignCalls++;
        _assignments.Add((userId, roleId));
        return Task.CompletedTask;
    }

    public Task<bool> HasUserRoleAsync(Guid userId, Guid roleId, CancellationToken ct = default)
        => Task.FromResult(_assignments.Contains((userId, roleId)));

    public Task RemoveFromUserAsync(Guid userId, Guid roleId, CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<List<string>> GetRoleNamesAsync(Guid userId, CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<bool> HasRoleAsync(Guid userId, string roleName, CancellationToken ct = default)
        => throw new NotSupportedException();
}

/// <summary>RoleService 只在移除角色時查用戶，這裡不需要真的用戶。</summary>
internal sealed class FakeUserRepository : IUserRepository
{
    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<User?>(null);
    public Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<(List<User> Items, int Total)> ListAsync(int page, int pageSize, CancellationToken ct = default)
        => throw new NotSupportedException();
    public Task AddAsync(User user, CancellationToken ct = default) => throw new NotSupportedException();
    public Task UpdateAsync(User user, CancellationToken ct = default) => throw new NotSupportedException();
    public Task DeleteAsync(User user, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<List<string>> GetPermissionsAsync(Guid userId, CancellationToken ct = default)
        => throw new NotSupportedException();
}

/// <summary>SecurityStampValidator / UserService 用的記憶體用戶倉庫，只實作被調到的方法。</summary>
internal sealed class StubUserRepository(params User[] users) : IUserRepository
{
    private readonly List<User> _users = [.. users];

    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(_users.FirstOrDefault(user => user.Id == id));

    public Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default)
        => Task.FromResult(_users.FirstOrDefault(user => user.Username == username));

    public Task<(List<User> Items, int Total)> ListAsync(int page, int pageSize, CancellationToken ct = default)
        => Task.FromResult((_users.Skip((page - 1) * pageSize).Take(pageSize).ToList(), _users.Count));

    public Task AddAsync(User user, CancellationToken ct = default)
    {
        _users.Add(user);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(User user, CancellationToken ct = default) => Task.CompletedTask;

    public Task DeleteAsync(User user, CancellationToken ct = default)
    {
        user.IsDeleted = true;
        return Task.CompletedTask;
    }

    public Task<List<string>> GetPermissionsAsync(Guid userId, CancellationToken ct = default)
        => throw new NotSupportedException();
}
