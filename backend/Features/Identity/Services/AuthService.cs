using MC.Erp.Common.Security;
using MC.Erp.Features.Identity.Repositories;

namespace MC.Erp.Features.Identity.Services;

public sealed class AuthService(
    IUserRepository userRepo,
    IRoleRepository roleRepo,
    IPasswordHasher hasher,
    IJwtTokenGenerator tokenGenerator,
    ILogger<AuthService> logger)
{
    /// <summary>
    /// 用戶不存在時用來「空轉」一次的合法 Argon2 雜湊（密碼是隨便一串，永遠對不上）。
    /// 不存在的帳號直接 return 會讓登入明顯變快，變成可以枚舉用戶名的時間差側信道；
    /// 跑一次真雜湊讓兩種情況的耗時一致。
    /// </summary>
    private const string DummyHash =
        "$argon2i$v=19$m=65536,t=3,p=4$2E/h02MXEusLn15q0MmO1A$yRoR3rxOBXyfej8Gg4UGD05zrjKhuhDJlxCb+5N84kk";

    public async Task<string?> LoginAsync(string username, string password, CancellationToken ct = default)
    {
        var user = await userRepo.GetByUsernameAsync(username, ct);
        if (user is null)
        {
            // 無論帳號存不存在都驗一次，耗時才不會洩漏帳號是否存在
            hasher.Verify(password, DummyHash);
            logger.LogWarning("登入失敗：帳號不存在（{Username}）", username);
            return null;
        }

        if (!user.IsActive)
        {
            // 停用帳號一樣跑一次雜湊，不讓「存在但停用」比「不存在」快
            hasher.Verify(password, DummyHash);
            logger.LogWarning("登入失敗：帳號已停用（{Username}）", username);
            return null;
        }

        if (!hasher.Verify(password, user.PasswordHash))
        {
            logger.LogWarning("登入失敗：密碼錯誤（{Username}）", username);
            return null;
        }

        var roles = await roleRepo.GetRoleNamesAsync(user.Id, ct);
        var permissions = await userRepo.GetPermissionsAsync(user.Id, ct);

        logger.LogInformation("登入成功（{Username}）", username);
        return tokenGenerator.Generate(user.Id, user.Username, roles, permissions, user.SecurityStamp, user.DisplayName);
    }
}
