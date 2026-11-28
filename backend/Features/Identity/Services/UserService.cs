using System.Security.Cryptography;
using MC.Erp.Common.Security;
using MC.Erp.Features.Identity.Entities;
using MC.Erp.Features.Identity.Repositories;

namespace MC.Erp.Features.Identity.Services;

public sealed class UserService(IUserRepository userRepo, IPasswordHasher hasher)
{
    public async Task<User> CreateAsync(string username, string password, string? email, string? displayName, CancellationToken ct = default)
    {
        var existing = await userRepo.GetByUsernameAsync(username, ct);
        if (existing is not null)
            throw new InvalidOperationException("用戶名已存在");

        var user = new User
        {
            Username = username,
            PasswordHash = hasher.Hash(password),
            Email = email,
            DisplayName = displayName,
            SecurityStamp = NewSecurityStamp()
        };

        await userRepo.AddAsync(user, ct);
        return user;
    }

    public async Task<User?> UpdateAsync(Guid id, string? email, string? displayName, bool? isActive, CancellationToken ct = default)
    {
        var user = await userRepo.GetByIdAsync(id, ct);
        if (user is null)
            return null;

        // 受保護的主管理員不能停用，否則沒人能再登入系統
        if (isActive == false && user.IsProtected)
            throw new InvalidOperationException("主管理員帳號不可停用");

        if (email is not null) user.Email = email;
        if (displayName is not null) user.DisplayName = displayName;
        if (isActive is not null && isActive.Value != user.IsActive)
        {
            user.IsActive = isActive.Value;
            // 停用／啟用都要換 stamp：停用時踢掉在線會話，啟用後也不讓停用期間的舊 token 復活
            user.SecurityStamp = NewSecurityStamp();
        }

        await userRepo.UpdateAsync(user, ct);
        return user;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var user = await userRepo.GetByIdAsync(id, ct);
        if (user is null)
            return false;

        // 主管理員不能刪（軟刪也不行：刪掉後沒人能登入，重啟還會撞唯一索引）
        if (user.IsProtected)
            throw new InvalidOperationException("主管理員帳號不可刪除");

        user.SecurityStamp = NewSecurityStamp();
        await userRepo.DeleteAsync(user, ct);
        return true;
    }

    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => userRepo.GetByIdAsync(id, ct);

    public Task<(List<User> Items, int Total)> ListAsync(int page, int pageSize, CancellationToken ct = default)
        => userRepo.ListAsync(page, pageSize, ct);

    public async Task<bool> ResetPasswordAsync(Guid id, string newPassword, CancellationToken ct = default)
    {
        var user = await userRepo.GetByIdAsync(id, ct);
        if (user is null)
            return false;

        user.PasswordHash = hasher.Hash(newPassword);
        user.SecurityStamp = NewSecurityStamp();
        await userRepo.UpdateAsync(user, ct);
        return true;
    }

    /// <summary>換一個新的憑據版本，令所有已簽發的 token 失效。</summary>
    private static string NewSecurityStamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
}
